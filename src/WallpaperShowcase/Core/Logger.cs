using System;
using System.IO;

namespace WallpaperShowcase.Core;

/// <summary>Tiny rolling log in %APPDATA%\WallpaperShowcase\app.log (never contains passwords).</summary>
public static class Logger
{
    private static readonly object Gate = new();
    private static string PathName => Path.Combine(AppSettings.Folder, "app.log");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppSettings.Folder);
                var fi = new FileInfo(PathName);
                if (fi.Exists && fi.Length > 256 * 1024) fi.Delete();
                File.AppendAllText(PathName, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
