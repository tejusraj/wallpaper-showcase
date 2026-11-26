using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WallpaperShowcase.Core;

public sealed class AppSettings
{
    public string? PasswordHash { get; set; }
    public string? PasswordSalt { get; set; }
    public int PasswordIterations { get; set; } = 210_000;

    public bool AutoLockEnabled { get; set; } = true;
    public int IdleMinutes { get; set; } = 5;
    public bool SkipWhenFullscreen { get; set; } = true;
    public bool SkipWhenVideoOrBusy { get; set; } = true;
    public bool SkipWhenAudioPlaying { get; set; } = true;
    public bool ShowPreLockCountdown { get; set; } = true;

    // Privacy: hide private toast notifications while showcasing
    public bool HideNotificationsWhileLocked { get; set; } = true;

    // Battery guard for laptops
    public bool BatteryGuardEnabled { get; set; } = true;
    public int BatteryGuardPercent { get; set; } = 20;
    public bool KeepAwakeOnlyWhenPluggedIn { get; set; } = false;

    // Appearance & transitions
    public string FadeSpeed { get; set; } = "Smooth"; // Instant | Smooth | Cinematic
    public bool ShowAmbientClock { get; set; } = false;
    public string ClockCorner { get; set; } = "BottomLeft"; // TopLeft | TopRight | BottomLeft | BottomRight
    public bool ClockUse24Hour { get; set; } = false;

    public int MaxAttempts { get; set; } = 5;

    public Hotkey HelloHotkey { get; set; } = new(ctrl: true, alt: false, shift: true, key: 0x7B); // Ctrl+Shift+F12
    public Hotkey ShowcaseHotkey { get; set; } = new(ctrl: true, alt: true, shift: false, key: 0x57); // Ctrl+Alt+W

    public bool HasPassword => !string.IsNullOrEmpty(PasswordHash) && !string.IsNullOrEmpty(PasswordSalt);

    // ---- Password ----------------------------------------------------------

    public void SetPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        PasswordSalt = Convert.ToBase64String(salt);
        PasswordHash = Convert.ToBase64String(Derive(password, salt, PasswordIterations));
    }

    public bool VerifyPassword(string password)
    {
        if (!HasPassword) return false;
        try
        {
            var salt = Convert.FromBase64String(PasswordSalt!);
            var expected = Convert.FromBase64String(PasswordHash!);
            var actual = Derive(password, salt, PasswordIterations);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch
        {
            return false;
        }
    }

    private static byte[] Derive(string password, byte[] salt, int iterations)
        => Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);

    // ---- Persistence -------------------------------------------------------

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WallpaperShowcase");

    private static string FilePath => Path.Combine(Folder, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions);
                if (s != null)
                {
                    s.Normalize();
                    return s;
                }
            }
        }
        catch { /* fall back to defaults */ }
        return new AppSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
        File.Move(tmp, FilePath, overwrite: true);
    }

    private void Normalize()
    {
        IdleMinutes = Math.Clamp(IdleMinutes, 1, 240);
        MaxAttempts = Math.Clamp(MaxAttempts, 1, 50);
        BatteryGuardPercent = Math.Clamp(BatteryGuardPercent, 5, 80);
        if (FadeSpeed is not ("Instant" or "Smooth" or "Cinematic")) FadeSpeed = "Smooth";
        if (ClockCorner is not ("TopLeft" or "TopRight" or "BottomLeft" or "BottomRight")) ClockCorner = "BottomLeft";
        HelloHotkey ??= new(true, false, true, 0x7B);
        ShowcaseHotkey ??= new(true, true, false, 0x57);
        if (PasswordIterations < 10_000) PasswordIterations = 210_000;
    }
}
