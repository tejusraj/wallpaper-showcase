using System;
using System.Threading;
using System.Windows.Forms;
using WallpaperShowcase.Interop;

namespace WallpaperShowcase.UI;

/// <summary>
/// Zero-WPF DWM VSync frame pacer. Synchronizes short-lived overlay animations (fades, spring shakes,
/// countdown ring) directly to the display's exact vertical blank (60 / 120 / 144 / 240 Hz) via DwmFlush,
/// eliminating Win32 WM_TIMER 10-15 ms quantization jitter. Exits immediately when idle (0 background threads).
/// </summary>
internal sealed class VSyncPacer : IDisposable
{
    private readonly Control _target;
    private readonly Action _onFrame;
    private volatile bool _running;
    private int _pending;
    private Thread? _thread;

    public VSyncPacer(Control target, Action onFrame)
    {
        _target = target;
        _onFrame = onFrame;
    }

    public bool IsRunning => _running;

    public void Start()
    {
        if (_running) return;
        _running = true;
        Interlocked.Exchange(ref _pending, 0);
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "VSyncPacer",
            Priority = ThreadPriority.AboveNormal,
        };
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
    }

    private void Loop()
    {
        while (_running)
        {
            if (Native.DwmFlush() != 0)
                Thread.Sleep(8);

            if (!_running) break;

            // Coalesce if UI thread hasn't consumed the previous VSync tick yet (zero message-queue buildup).
            if (Interlocked.CompareExchange(ref _pending, 1, 0) != 0)
                continue;

            try
            {
                if (_target.IsDisposed || !_target.IsHandleCreated)
                {
                    _running = false;
                    break;
                }
                _target.BeginInvoke(Dispatch);
            }
            catch
            {
                _running = false;
                break;
            }
        }
    }

    private void Dispatch()
    {
        Interlocked.Exchange(ref _pending, 0);
        if (!_running || _target.IsDisposed) return;
        _onFrame();
    }

    public void Dispose()
    {
        _running = false;
    }
}
