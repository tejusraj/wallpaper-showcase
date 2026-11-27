using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WallpaperShowcase.Core;

public sealed record PasswordSnapshot(string Hash, string Salt, int Iterations);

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

    // Appearance & transitions (new clock keys default to the exact existing v1.2.0 look)
    public string FadeSpeed { get; set; } = "Smooth"; // Instant | Smooth | Cinematic
    public bool ShowAmbientClock { get; set; } = false;
    public string ClockCorner { get; set; } = "BottomLeft"; // TopLeft | TopRight | BottomLeft | BottomRight
    public bool ClockUse24Hour { get; set; } = false;
    public string ClockSize { get; set; } = "Medium"; // Small | Medium | Large
    public int ClockOpacity { get; set; } = 92; // 30..100
    public bool ClockShowSeconds { get; set; } = false;
    public string ClockFont { get; set; } = "Segoe UI Variable Display";

    // General & onboarding
    public bool CloseToTrayOnClose { get; set; } = true;
    public bool ChecklistDismissed { get; set; } = false;
    public bool UnlockTested { get; set; } = false;

    public int MaxAttempts { get; set; } = 5;

    public static Hotkey DefaultShowcaseHotkey => new(ctrl: true, alt: true, shift: false, key: 0x57); // Ctrl+Alt+W
    public static Hotkey DefaultHelloHotkey => new(ctrl: true, alt: false, shift: true, key: 0x7B);    // Ctrl+Shift+F12

    public Hotkey HelloHotkey { get; set; } = DefaultHelloHotkey;
    public Hotkey ShowcaseHotkey { get; set; } = DefaultShowcaseHotkey;

    public bool HasPassword => !string.IsNullOrEmpty(PasswordHash) && !string.IsNullOrEmpty(PasswordSalt);

    // ---- Password ----------------------------------------------------------

    public void SetPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        PasswordSalt = Convert.ToBase64String(salt);
        PasswordHash = Convert.ToBase64String(Derive(password, salt, PasswordIterations));
    }

    public PasswordSnapshot? CapturePasswordSnapshot()
        => HasPassword ? new PasswordSnapshot(PasswordHash!, PasswordSalt!, PasswordIterations) : null;

    public void ClearPassword()
    {
        PasswordHash = null;
        PasswordSalt = null;
    }

    public void RestorePasswordSnapshot(PasswordSnapshot snapshot)
    {
        PasswordHash = snapshot.Hash;
        PasswordSalt = snapshot.Salt;
        PasswordIterations = Math.Max(10_000, snapshot.Iterations);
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
                    bool migrated = s.Normalize();
                    if (migrated)
                    {
                        try { s.Save(); } catch { }
                    }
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

    /// <summary>
    /// Normalizes bounds and migrates exact legacy default shortcuts (Ctrl+Space / Alt+Space)
    /// to Ctrl+Alt+W (showcase) and Ctrl+Shift+F12 (Hello unlock), leaving custom shortcuts untouched.
    /// Returns true if a migration changed saved values.
    /// </summary>
    public bool Normalize()
    {
        bool migrated = false;
        IdleMinutes = Math.Clamp(IdleMinutes, 1, 240);
        MaxAttempts = Math.Clamp(MaxAttempts, 1, 50);
        BatteryGuardPercent = Math.Clamp(BatteryGuardPercent, 5, 80);
        ClockOpacity = Math.Clamp(ClockOpacity, 30, 100);
        if (FadeSpeed is not ("Instant" or "Smooth" or "Cinematic")) FadeSpeed = "Smooth";
        if (ClockCorner is not ("TopLeft" or "TopRight" or "BottomLeft" or "BottomRight")) ClockCorner = "BottomLeft";
        if (ClockSize is not ("Small" or "Medium" or "Large")) ClockSize = "Medium";
        if (ClockFont is not ("Segoe UI Variable Display" or "Segoe UI Light" or "Cascadia Mono" or "Georgia"))
            ClockFont = "Segoe UI Variable Display";

        HelloHotkey ??= DefaultHelloHotkey;
        ShowcaseHotkey ??= DefaultShowcaseHotkey;

        if (IsLegacyDefaultShortcut(ShowcaseHotkey))
        {
            ShowcaseHotkey = DefaultShowcaseHotkey;
            migrated = true;
        }
        if (IsLegacyDefaultShortcut(HelloHotkey))
        {
            HelloHotkey = DefaultHelloHotkey;
            migrated = true;
        }

        if (PasswordIterations < 10_000) PasswordIterations = 210_000;
        return migrated;
    }

    private static bool IsLegacyDefaultShortcut(Hotkey hk) =>
        hk.Matches(ShortcutValidator.VK_SPACE, ctrl: true, alt: false, shift: false, win: false) ||
        hk.Matches(ShortcutValidator.VK_SPACE, ctrl: false, alt: true, shift: false, win: false);
}
