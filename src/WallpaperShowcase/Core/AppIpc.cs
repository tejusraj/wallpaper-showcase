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

    public static string ReadLiveStatus()
    {
        try
        {
            using var mmf = MemoryMappedFile.OpenExisting(StatusMapName, MemoryMappedFileRights.Read);
            using var acc = mmf.CreateViewAccessor(0, StatusMapBytes, MemoryMappedFileAccess.Read);
            int len = acc.ReadInt32(0);
            if (len <= 0 || len > StatusMapBytes - 4) return "";
            var buf = new byte[len];
            acc.ReadArray(4, buf, 0, len);
            return Encoding.UTF8.GetString(buf);
        }
        catch
        {
            return "";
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
