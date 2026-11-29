using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WallpaperShowcase.Core;

public sealed record UpdateInfo(Version Version, string Tag, string SetupDownloadUrl, string ReleasePageUrl);

/// <summary>
/// Lightweight GitHub Releases updater. Allocates HttpClient only during a check/download
/// and disposes immediately so it adds 0 KB persistent RAM to the background tray daemon.
/// </summary>
public static class UpdateChecker
{
    private const string LatestReleaseApi = "https://api.github.com/repos/tejusraj/wallpaper-showcase/releases/latest";

    public static Version CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v != null ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(1, 2, 1);
        }
    }

    public static string CurrentVersionDisplay => $"v{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}";

    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"WallpaperShowcase/{CurrentVersionDisplay}");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

            using var resp = await http.GetAsync(LatestReleaseApi, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = doc.RootElement;

            string tag = root.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? "") : "";
            string cleanVer = tag.TrimStart('v', 'V');
            if (!Version.TryParse(cleanVer, out var latest)) return null;
            latest = new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build));

            if (latest <= CurrentVersion) return null;

            string pageUrl = root.TryGetProperty("html_url", out var hu)
                ? (hu.GetString() ?? "https://github.com/tejusraj/wallpaper-showcase/releases/latest")
                : "https://github.com/tejusraj/wallpaper-showcase/releases/latest";

            string setupUrl = "";
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    string name = a.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                    if (name.StartsWith("WallpaperShowcase-Setup-", StringComparison.OrdinalIgnoreCase)
                        && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        setupUrl = a.TryGetProperty("browser_download_url", out var u) ? (u.GetString() ?? "") : "";
                        break;
                    }
                }
            }

            return new UpdateInfo(latest, tag, setupUrl, pageUrl);
        }
        catch (Exception ex)
        {
            Logger.Write("Update check skipped: " + ex.Message);
            return null;
        }
    }

    private static bool IsTrustedGitHubUrl(string url, bool allowAssetHosts)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        string host = uri.Host;
        if (string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase)) return true;
        if (allowAssetHosts && (string.Equals(host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
            return true;
        return false;
    }

    /// <summary>Downloads the Setup installer to %TEMP% with progress reporting and launches a silent upgrade.</summary>
    public static async Task<bool> DownloadAndInstallAsync(UpdateInfo info, Action<int> onPercent, CancellationToken ct = default)
    {
        if (!IsTrustedGitHubUrl(info.SetupDownloadUrl, allowAssetHosts: true))
        {
            if (IsTrustedGitHubUrl(info.ReleasePageUrl, allowAssetHosts: false))
            {
                try { Process.Start(new ProcessStartInfo(info.ReleasePageUrl) { UseShellExecute = true }); } catch { }
            }
            return false;
        }

        string tempPath = Path.Combine(Path.GetTempPath(), $"WallpaperShowcase-Setup-{info.Tag}.exe");
        string partPath = tempPath + ".part";

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"WallpaperShowcase/{CurrentVersionDisplay}");

            using var resp = await http.GetAsync(info.SetupDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            long total = resp.Content.Headers.ContentLength ?? -1;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = File.Create(partPath))
            {
                var buf = new byte[64 * 1024];
                long read = 0;
                int lastPct = -1;
                int n;
                while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    read += n;
                    if (total > 0)
                    {
                        int pct = (int)Math.Clamp(read * 100L / total, 0, 100);
                        if (pct != lastPct) { lastPct = pct; onPercent(pct); }
                    }
                }
            }

            File.Move(partPath, tempPath, overwrite: true);
            onPercent(100);

            // Launch Inno Setup silently: it gracefully calls --quit, overwrites the exe, preserves settings, and relaunches.
            Process.Start(new ProcessStartInfo(tempPath, "/SILENT /CLOSEAPPLICATIONS") { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Logger.Write("Update download failed: " + ex.Message);
            try { File.Delete(partPath); } catch { }
            return false;
        }
    }
}
