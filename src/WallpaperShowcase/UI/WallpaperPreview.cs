using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace WallpaperShowcase.UI;

/// <summary>
/// Loads a lightweight scaled-down copy of the current Windows desktop wallpaper for live 16:9 previews.
/// Never locks the file on disk and returns null cleanly if no image wallpaper is accessible.
/// </summary>
public static class WallpaperPreview
{
    public static ImageSource? TryLoadCurrentWallpaper()
    {
        string? path = FindWallpaperPath();
        if (string.IsNullOrEmpty(path)) return null;

        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0) return null;

            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 640;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static string? FindWallpaperPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            var regPath = key?.GetValue("WallPaper") as string;
            if (!string.IsNullOrWhiteSpace(regPath) && File.Exists(regPath))
                return regPath;
        }
        catch { }

        try
        {
            var transcoded = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
            if (File.Exists(transcoded))
                return transcoded;
        }
        catch { }

        return null;
    }
}
