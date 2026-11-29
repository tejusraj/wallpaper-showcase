using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using WallpaperShowcase.Interop;

namespace WallpaperShowcase.Core;

/// <summary>A key press captured while the input lock is active.</summary>
public readonly record struct CapturedKey(int VirtualKey, bool Ctrl, bool Alt, bool Shift, bool Win, bool CapsLock, char? Character);

/// <summary>
/// Low-level keyboard and mouse hooks on a dedicated high-priority thread with its own message loop,
/// so hooks, Esc-cancel for Windows Hello, and the emergency Win+L backup stay responsive at all times.
/// </summary>
public sealed class InputBlocker : IDisposable
{
    private const int VK_BACK = 0x08, VK_RETURN = 0x0D;
    private const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_CAPITAL = 0x14;
    private const int VK_SPACE = 0x20, VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28, VK_DELETE = 0x2E;
    private const int VK_NUMLOCK = 0x90;
    private const uint LLKHF_INJECTED = 0x10;
    internal static readonly IntPtr SelfForegroundTag = (IntPtr)0x57534845; // "WSHE"
    private const int VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1, VK_LCONTROL = 0xA2, VK_RCONTROL = 0xA3, VK_LMENU = 0xA4, VK_RMENU = 0xA5;
    private const int VK_LWIN = 0x5B, VK_RWIN = 0x5C;
    private const int VK_ESCAPE = 0x1B, VK_L = 0x4C;
    private const uint WM_RESET_MODIFIERS = 0x8001;
    private const uint RehookIntervalMs = 10_000;
    private const long StaleModifierMs = 4_000;

    private readonly Action<CapturedKey> _onKey;
    private readonly Action _onEmergencyLock;
    private readonly Action _onHelloEscape;
    private readonly Native.LowLevelProc _kbProc;
    private readonly Native.LowLevelProc _mouseProc;

    private Thread? _thread;
    private uint _threadId;
    private IntPtr _kbHook, _mouseHook;
    private volatile bool _helloMode;
    private volatile bool _allowHelloMouse;
    private volatile int _helloLeft, _helloTop, _helloRight, _helloBottom;
    private readonly ManualResetEventSlim _started = new(false);

    // State touched only on the hook thread.
    private bool _lShift, _rShift, _lCtrl, _rCtrl, _lAlt, _rAlt, _lWin, _rWin;
    private bool _capsDown;
    private long _lastEventTick;
    private readonly HashSet<int> _passKeyUpOnce = new();
    private IntPtr _layout;
    private readonly byte[] _keyState = new byte[256];
    private readonly StringBuilder _charBuf = new(8);

    public InputBlocker(Action<CapturedKey> onKey, Action onEmergencyLock, Action onHelloEscape)
    {
        _onKey = onKey;
        _onEmergencyLock = onEmergencyLock;
        _onHelloEscape = onHelloEscape;
        _kbProc = KeyboardProc;
        _mouseProc = MouseProc;
    }

    /// <summary>True from the moment Windows Hello is requested until it closes.</summary>
    public bool HelloMode
    {
        get => _helloMode;
        set
        {
            _helloMode = value;
            if (!value) _allowHelloMouse = false;
            ResetModifiers();
        }
    }

    /// <summary>
    /// Allows mouse input strictly inside the verified Windows Hello dialog rectangle.
    /// Enforced directly in WH_MOUSE_LL as defense-in-depth alongside ClipCursor.
    /// </summary>
    internal void SetHelloMouseBounds(bool allowed, Native.RECT rect)
    {
        if (allowed)
        {
            _helloLeft = rect.Left;
            _helloTop = rect.Top;
            _helloRight = rect.Right;
            _helloBottom = rect.Bottom;
            _allowHelloMouse = true;
        }
        else
        {
            _allowHelloMouse = false;
        }
    }

    public void ResetModifiers()
    {
        if (_thread != null && _threadId != 0)
            Native.PostThreadMessage(_threadId, WM_RESET_MODIFIERS, IntPtr.Zero, IntPtr.Zero);
    }

    public void Start()
    {
        if (_thread != null) return;

        _passKeyUpOnce.Clear();
        for (int vk = 1; vk < 255; vk++)
            if ((Native.GetAsyncKeyState(vk) & 0x8000) != 0) _passKeyUpOnce.Add(vk);

        ClearModifierFlags();
        _capsDown = false;
        _lastEventTick = Environment.TickCount64;

        var fg = Native.GetForegroundWindow();
        uint tid = fg != IntPtr.Zero ? Native.GetWindowThreadProcessId(fg, out _) : 0;
        _layout = Native.GetKeyboardLayout(tid);

        _helloMode = false;
        _allowHelloMouse = false;
        _started.Reset();
        _thread = new Thread(HookThread) { IsBackground = true, Name = "InputBlocker", Priority = ThreadPriority.Highest };
        _thread.Start();
        _started.Wait(3000);
    }

    public void Stop()
    {
        var t = _thread;
        if (t == null) return;
        Native.PostThreadMessage(_threadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        t.Join(3000);
        _thread = null;
        _threadId = 0;
    }

    public void Dispose()
    {
        Stop();
        _started.Dispose();
    }

    private void ClearModifierFlags()
    {
        _lShift = _rShift = _lCtrl = _rCtrl = _lAlt = _rAlt = _lWin = _rWin = false;
    }

    private static bool IsOsToggleOn(int vk) => (Native.GetKeyState(vk) & 1) != 0;

    private void HookThread()
    {
        _threadId = Native.GetCurrentThreadId();
        Native.PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
        InstallHooks();
        var timer = Native.SetTimer(IntPtr.Zero, UIntPtr.Zero, RehookIntervalMs, IntPtr.Zero);
        _started.Set();

        while (Native.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.message == WM_RESET_MODIFIERS)
            {
                ClearModifierFlags();
                _capsDown = false;
                continue;
            }
            if (msg.message == Native.WM_TIMER && msg.hwnd == IntPtr.Zero)
            {
                InstallHooks();
                continue;
            }
            Native.TranslateMessage(ref msg);
            Native.DispatchMessage(ref msg);
        }

        Native.KillTimer(IntPtr.Zero, timer);
        if (_kbHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_kbHook);
        if (_mouseHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_mouseHook);
        _kbHook = _mouseHook = IntPtr.Zero;
    }

    private void InstallHooks()
    {
        var hMod = Native.GetModuleHandle(null);
        var kb = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _kbProc, hMod, 0);
        var ms = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, hMod, 0);
        if (kb != IntPtr.Zero)
        {
            if (_kbHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_kbHook);
            _kbHook = kb;
        }
        if (ms != IntPtr.Zero)
        {
            if (_mouseHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = ms;
        }
    }

    private unsafe IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0) return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        if (_allowHelloMouse)
        {
            var pt = (*(Native.MSLLHOOKSTRUCT*)lParam).pt;
            if (pt.X >= _helloLeft && pt.X <= _helloRight && pt.Y >= _helloTop && pt.Y <= _helloBottom)
                return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }
        return (IntPtr)1;
    }

    private unsafe IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0) return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);

        var info = *(Native.KBDLLHOOKSTRUCT*)lParam;
        int vk = (int)info.vkCode;
        int msg = (int)wParam;
        bool down = msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN;

        // Allow our own harmless vk=0 foreground-activation keyup through so SetForegroundWindow
        // succeeds for Windows Hello even after hours of idle lock.
        if (vk == 0 && !down && (info.flags & LLKHF_INJECTED) != 0 && info.dwExtraInfo == SelfForegroundTag)
            return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);

        long now = Environment.TickCount64;
        if (down && now - _lastEventTick > StaleModifierMs)
            ClearModifierFlags();
        _lastEventTick = now;

        TrackModifier(vk, down);

        if (!down && _passKeyUpOnce.Remove(vk))
            return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);

        bool osWin = (Native.GetAsyncKeyState(VK_LWIN) & 0x8000) != 0
                  || (Native.GetAsyncKeyState(VK_RWIN) & 0x8000) != 0;
        bool ctrl = _lCtrl || _rCtrl;
        bool alt = _lAlt || _rAlt;
        bool shift = _lShift || _rShift;
        bool win = _lWin || _rWin || osWin;

        // Emergency backup: Win + L ALWAYS locks Windows immediately right from the hook thread.
        if (down && vk == VK_L && win)
        {
            ClearModifierFlags();
            Native.LockWorkStation();
            try { _onEmergencyLock(); } catch { }
            return (IntPtr)1;
        }

        // Always pass Caps Lock and Num Lock through to Windows so the keyboard's physical LED
        // stays 100% in sync while locked, and notify the controller immediately on initial Caps Lock press.
        if (vk is VK_CAPITAL or VK_NUMLOCK)
        {
            if (vk == VK_CAPITAL)
            {
                if (down && !_capsDown)
                {
                    _capsDown = true;
                    // Windows toggles the LED as it processes this keydown, so the new state is !current.
                    bool nextCaps = !IsOsToggleOn(VK_CAPITAL);
                    if (!_helloMode)
                        try { _onKey(new CapturedKey(VK_CAPITAL, ctrl, alt, shift, win, nextCaps, null)); } catch { }
                }
                else if (!down)
                {
                    _capsDown = false;
                }
            }
            return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }

        // Swallow key-repeat keydowns from the shortcut still held while entering showcase
        // (e.g. holding Ctrl+Space slightly long won't type a stray space into the password buffer).
        if (down && _passKeyUpOnce.Contains(vk))
            return (IntPtr)1;

        if (_helloMode)
        {
            // Esc ALWAYS cancels a stuck or active Windows Hello popup and returns to blind password mode.
            // Only forward Esc to Windows when Hello itself has verified foreground focus.
            if (vk == VK_ESCAPE && !ctrl && !alt && !win)
            {
                ClearModifierFlags();
                if (down)
                {
                    try { _onHelloEscape(); } catch { }
                }
                return _allowHelloMouse ? Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam) : (IntPtr)1;
            }

            // Security hardening: only pass PIN typing keys through while the real Windows Hello dialog
            // holds verified foreground focus (_allowHelloMouse == true). Supports complex alphanumeric/symbol PINs
            // while still blocking Tab, Win, Alt+Tab, Ctrl shortcuts, F-keys, etc.
            bool safePinKey = _allowHelloMouse && !win && !alt && !ctrl &&
                ((vk >= 0x30 && vk <= 0x39)   // 0-9
              || (vk >= 0x60 && vk <= 0x69)   // Numpad 0-9
              || (vk >= 0x41 && vk <= 0x5A)   // A-Z (complex PIN)
              || (vk >= 0xBA && vk <= 0xC0)   // OEM symbols ; = , - . / `
              || (vk >= 0xDB && vk <= 0xDF)   // OEM symbols [ \ ] '
              || vk == 0xE2                   // ISO symbol key
              || vk is VK_SPACE or VK_BACK or VK_DELETE or VK_LEFT or VK_UP or VK_RIGHT or VK_DOWN
                    or VK_RETURN or VK_SHIFT or VK_LSHIFT or VK_RSHIFT);

            if (safePinKey) return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
            return (IntPtr)1;
        }

        if (down)
        {
            if (vk == VK_ESCAPE) ClearModifierFlags();

            var fg = Native.GetForegroundWindow();
            uint tid = fg != IntPtr.Zero ? Native.GetWindowThreadProcessId(fg, out _) : 0;
            var hkl = Native.GetKeyboardLayout(tid);
            if (hkl != IntPtr.Zero) _layout = hkl;

            bool capsOn = IsOsToggleOn(VK_CAPITAL);
            bool numOn = IsOsToggleOn(VK_NUMLOCK);

            char? ch = null;
            if (!ctrl || alt) ch = Translate(vk, info.scanCode, ctrl, alt, shift, capsOn, numOn);
            try { _onKey(new CapturedKey(vk, ctrl, alt, shift, win, capsOn, ch)); } catch { }
        }
        return (IntPtr)1;
    }

    private void TrackModifier(int vk, bool down)
    {
        switch (vk)
        {
            case VK_LSHIFT: _lShift = down; break;
            case VK_RSHIFT: _rShift = down; break;
            case VK_SHIFT: _lShift = down; break;
            case VK_LCONTROL: _lCtrl = down; break;
            case VK_RCONTROL: _rCtrl = down; break;
            case VK_CONTROL: _lCtrl = down; break;
            case VK_LMENU: _lAlt = down; break;
            case VK_RMENU: _rAlt = down; break;
            case VK_MENU: _lAlt = down; break;
            case VK_LWIN: _lWin = down; break;
            case VK_RWIN: _rWin = down; break;
        }
    }

    private char? Translate(int vk, uint scan, bool ctrl, bool alt, bool shift, bool capsOn, bool numOn)
    {
        // Always translate Numpad 0-9 reliably even if NumLock state was ambiguous.
        if (!ctrl && !alt && vk >= 0x60 && vk <= 0x69)
            return (char)('0' + (vk - 0x60));

        Array.Clear(_keyState);
        if (shift) { _keyState[VK_SHIFT] = 0x80; _keyState[VK_LSHIFT] = 0x80; }
        if (ctrl) { _keyState[VK_CONTROL] = 0x80; _keyState[VK_LCONTROL] = 0x80; }
        if (alt) { _keyState[VK_MENU] = 0x80; _keyState[VK_RMENU] = 0x80; }
        if (capsOn) _keyState[VK_CAPITAL] = 0x01;
        if (numOn) _keyState[VK_NUMLOCK] = 0x01;
        _charBuf.Clear();
        int n = Native.ToUnicodeEx((uint)vk, scan, _keyState, _charBuf, 8, 0x4, _layout);
        if (n == 1)
        {
            char c = _charBuf[0];
            if (!char.IsControl(c)) return c;
        }
        return null;
    }
}
