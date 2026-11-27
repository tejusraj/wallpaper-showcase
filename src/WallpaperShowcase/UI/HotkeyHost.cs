using System;
using System.Windows.Forms;
using WallpaperShowcase.Core;
using WallpaperShowcase.Interop;

namespace WallpaperShowcase.UI;

/// <summary>
/// Lightweight Win32 message-only window that owns the global "start showcase" hotkey
/// without initializing WPF's rendering subsystem while sitting in the tray.
/// </summary>
public sealed class HotkeyHost : NativeWindow, IDisposable
{
    private const int HotkeyId = 0x5753;
    private bool _registered;

    public event Action? Pressed;

    public HotkeyHost()
    {
        CreateHandle(new CreateParams
        {
            Caption = "WallpaperShowcaseHotkeys",
            Parent = new IntPtr(-3), // HWND_MESSAGE
        });
    }

    public bool Register(Hotkey hotkey)
    {
        Unregister();
        _registered = hotkey.IsValid && Native.RegisterHotKey(Handle, HotkeyId, hotkey.NativeModifiers, (uint)hotkey.Key);
        return _registered;
    }

    public void Unregister()
    {
        if (_registered && Handle != IntPtr.Zero) Native.UnregisterHotKey(Handle, HotkeyId);
        _registered = false;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_HOTKEY && m.WParam.ToInt32() == HotkeyId)
        {
            Pressed?.Invoke();
            return;
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (_registered && Handle != IntPtr.Zero) Native.UnregisterHotKey(Handle, HotkeyId);
        _registered = false;
        if (Handle != IntPtr.Zero) DestroyHandle();
    }
}
