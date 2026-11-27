using System;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Threading;

namespace WallpaperShowcase.Core;

/// <summary>
/// Lightweight IPC between the background tray daemon and the on-demand WPF Settings window:
/// named EventWaitHandles for commands + a 512-byte MemoryMappedFile for live status text.
/// </summary>
public static class AppIpc
{
    public const string DaemonMutexName = @"Local\WallpaperShowcase.Daemon.v2";
    public const string SettingsMutexName = @"Local\WallpaperShowcase.SettingsUI.v2";
    public const string OpenSettingsEvent = @"Local\WallpaperShowcase.OpenSettings.v2";
    public const string ActivateSettingsEvent = @"Local\WallpaperShowcase.ActivateSettings.v2";
    public const string CloseSettingsEvent = @"Local\WallpaperShowcase.CloseSettings.v2";
    public const string ReloadSettingsEvent = @"Local\WallpaperShowcase.ReloadSettings.v2";
    public const string SuspendHotkeysEvent = @"Local\WallpaperShowcase.SuspendHotkeys.v2";
    public const string HotkeysSuspendedAckEvent = @"Local\WallpaperShowcase.HotkeysSuspendedAck.v2";
    public const string ResumeHotkeysEvent = @"Local\WallpaperShowcase.ResumeHotkeys.v2";
    public const string StartNowEvent = @"Local\WallpaperShowcase.StartNow.v2";
    public const string QuitDaemonEvent = @"Local\WallpaperShowcase.QuitDaemon.v2";
    public const string StatusMapName = @"Local\WallpaperShowcase.LiveStatus.v2";
    public const int StatusMapBytes = 512;

    public static void Signal(string eventName)
    {
        try
        {
            using var ev = EventWaitHandle.OpenExisting(eventName);
            ev.Set();
        }
        catch { }
    }

    /// <summary>
    /// Asks the background tray daemon to unregister its global showcase hotkey and waits
    /// briefly for acknowledgement so pressing the current combo while recording never triggers showcase
    /// and probing OS hotkey availability never self-collides.
    /// </summary>
    public static void SuspendDaemonHotkeysAndWait(int timeoutMs = 200)
    {
        try
        {
            using var ack = EventWaitHandle.OpenExisting(HotkeysSuspendedAckEvent);
            ack.Reset();
            using var req = EventWaitHandle.OpenExisting(SuspendHotkeysEvent);
            req.Set();
            ack.WaitOne(timeoutMs);
        }
        catch { }
    }

    public static bool IsSettingsWindowOpen()
    {
        try
        {
            using var m = Mutex.OpenExisting(SettingsMutexName);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public sealed class StatusReader : IDisposable
    {
        private MemoryMappedFile? _mmf;
        private MemoryMappedViewAccessor? _acc;
        private readonly byte[] _buf = new byte[StatusMapBytes - 4];

        public string Read()
        {
            try
            {
                if (_acc == null)
                {
                    _mmf = MemoryMappedFile.OpenExisting(StatusMapName, MemoryMappedFileRights.Read);
                    _acc = _mmf.CreateViewAccessor(0, StatusMapBytes, MemoryMappedFileAccess.Read);
                }
                int len = _acc.ReadInt32(0);
                if (len <= 0 || len > _buf.Length) return "";
                _acc.ReadArray(4, _buf, 0, len);
                return Encoding.UTF8.GetString(_buf, 0, len);
            }
            catch
            {
                Dispose();
                return "";
            }
        }

        public void Dispose()
        {
            try { _acc?.Dispose(); } catch { }
            try { _mmf?.Dispose(); } catch { }
            _acc = null;
            _mmf = null;
        }
    }

    public sealed class StatusPublisher : IDisposable
    {
        private readonly MemoryMappedFile _mmf;
        private readonly MemoryMappedViewAccessor _acc;
        private readonly byte[] _buf = new byte[StatusMapBytes - 4];

        public StatusPublisher()
        {
            _mmf = MemoryMappedFile.CreateOrOpen(StatusMapName, StatusMapBytes);
            _acc = _mmf.CreateViewAccessor(0, StatusMapBytes);
        }

        public void Publish(string text)
        {
            try
            {
                int len = string.IsNullOrEmpty(text)
                    ? 0
                    : Encoding.UTF8.GetBytes(text, 0, Math.Min(text.Length, 160), _buf, 0);
                len = Math.Min(len, _buf.Length);
                _acc.Write(0, len);
                if (len > 0) _acc.WriteArray(4, _buf, 0, len);
            }
            catch { }
        }

        public void Dispose()
        {
            try { _acc.Dispose(); } catch { }
            try { _mmf.Dispose(); } catch { }
        }
    }
}
