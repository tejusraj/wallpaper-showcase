using System.Collections.Generic;

namespace WallpaperShowcase.Core;

public enum ShortcutValidationKind
{
    Ok,
    ModifierOnlyHint,
    Error,
}

public readonly record struct ShortcutKeys(bool Ctrl, bool Alt, bool Shift, bool Win, int VirtualKey)
{
    public bool HasAnyModifier => Ctrl || Alt || Shift || Win;
    public bool HasKey => VirtualKey != 0;

    public Hotkey ToHotkey() => new(Ctrl, Alt, Shift, VirtualKey, Win);
}

public readonly record struct BlockedShortcut(bool Ctrl, bool Alt, bool Shift, bool Win, int VirtualKey)
{
    public bool Matches(ShortcutKeys k)
        => k.Ctrl == Ctrl && k.Alt == Alt && k.Shift == Shift && k.Win == Win && k.VirtualKey == VirtualKey;
}

public readonly record struct ShortcutValidationResult(
    bool Ok,
    ShortcutValidationKind Kind,
    string Message)
{
    public static ShortcutValidationResult Valid() => new(true, ShortcutValidationKind.Ok, "");
    public static ShortcutValidationResult Hint(string message) => new(false, ShortcutValidationKind.ModifierOnlyHint, message);
    public static ShortcutValidationResult Fail(string message) => new(false, ShortcutValidationKind.Error, message);
}

/// <summary>
/// Editable OS-reserved shortcut blocklist and pure shortcut validation logic.
/// </summary>
public static class ShortcutValidator
{
    // Virtual-key constants for readability
    public const int VK_TAB = 0x09;
    public const int VK_RETURN = 0x0D;
    public const int VK_PAUSE = 0x13;
    public const int VK_ESCAPE = 0x1B;
    public const int VK_SPACE = 0x20;
    public const int VK_LEFT = 0x25;
    public const int VK_UP = 0x26;
    public const int VK_RIGHT = 0x27;
    public const int VK_DOWN = 0x28;
    public const int VK_SNAPSHOT = 0x2C;
    public const int VK_DELETE = 0x2E;
    public const int VK_F4 = 0x73;

    /// <summary>
    /// Explicit system shortcuts reserved by Windows (editable in one place).
    /// </summary>
    public static readonly IReadOnlyList<BlockedShortcut> DefaultBlocklist =
    [
        // Alt+Space, Ctrl+Space, Alt+Tab, Alt+F4, Alt+Esc, Ctrl+Alt+Del, Ctrl+Shift+Esc, Ctrl+Esc
        new(Ctrl: false, Alt: true,  Shift: false, Win: false, VirtualKey: VK_SPACE),
        new(Ctrl: true,  Alt: false, Shift: false, Win: false, VirtualKey: VK_SPACE),
        new(Ctrl: false, Alt: true,  Shift: false, Win: false, VirtualKey: VK_TAB),
        new(Ctrl: false, Alt: true,  Shift: true,  Win: false, VirtualKey: VK_TAB),
        new(Ctrl: false, Alt: true,  Shift: false, Win: false, VirtualKey: VK_F4),
        new(Ctrl: false, Alt: true,  Shift: false, Win: false, VirtualKey: VK_ESCAPE),
        new(Ctrl: true,  Alt: true,  Shift: false, Win: false, VirtualKey: VK_DELETE),
        new(Ctrl: true,  Alt: false, Shift: true,  Win: false, VirtualKey: VK_ESCAPE),
        new(Ctrl: true,  Alt: false, Shift: false, Win: false, VirtualKey: VK_ESCAPE),
        // Common Win combos reserved by Windows
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'L'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'D'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'E'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'R'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'I'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'S'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'A'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'C'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'G'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'H'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'K'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'M'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'N'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'P'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'Q'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'T'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'U'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'V'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'W'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'X'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: 'Z'),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: VK_TAB),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: VK_SPACE),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: VK_PAUSE),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: VK_SNAPSHOT),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: VK_LEFT),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: VK_RIGHT),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: VK_UP),
        new(Ctrl: false, Alt: false, Shift: false, Win: true,  VirtualKey: VK_DOWN),
        new(Ctrl: false, Alt: false, Shift: true,  Win: true,  VirtualKey: 'S'),
        new(Ctrl: true,  Alt: false, Shift: false, Win: true,  VirtualKey: 'D'),
        new(Ctrl: true,  Alt: false, Shift: false, Win: true,  VirtualKey: VK_F4),
        new(Ctrl: true,  Alt: false, Shift: false, Win: true,  VirtualKey: VK_LEFT),
        new(Ctrl: true,  Alt: false, Shift: false, Win: true,  VirtualKey: VK_RIGHT),
        new(Ctrl: true,  Alt: false, Shift: true,  Win: true,  VirtualKey: 'B'),
    ];

    /// <summary>
    /// Pure shortcut validation function run on every key change and commit.
    /// </summary>
    public static ShortcutValidationResult ValidateShortcut(
        ShortcutKeys keys,
        Hotkey? otherShortcut,
        string otherActionName,
        IReadOnlyList<BlockedShortcut>? blocklist = null)
    {
        // 1. Only modifiers held (no non-modifier key yet)
        if (!keys.HasKey)
        {
            return keys.HasAnyModifier
                ? ShortcutValidationResult.Hint(Strings.ShortcutOnlyModifierHint)
                : ShortcutValidationResult.Hint("");
        }

        // 2. Non-modifier key alone (no modifier at all, including F1-F12)
        if (!keys.HasAnyModifier)
            return ShortcutValidationResult.Fail(Strings.ShortcutNeedModifier);

        // 3. Blocked system combos (explicit list + OS-reserved Win+key shortcuts)
        var list = blocklist ?? DefaultBlocklist;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Matches(keys))
                return ShortcutValidationResult.Fail(Strings.ShortcutBlockedSystem);
        }

        // Windows reserves bare Win + digits/punctuation/OEM keys (taskbar switching, Magnifier +/-, etc.)
        if (keys.Win && !keys.Ctrl && !keys.Alt && IsOsReservedWinKey(keys.VirtualKey))
            return ShortcutValidationResult.Fail(Strings.ShortcutBlockedSystem);

        // 4. Shift-only + single letter/digit (or printable typing key) -> types a capital/symbol
        if (keys.Shift && !keys.Ctrl && !keys.Alt && !keys.Win && IsPrintableTypingKey(keys.VirtualKey))
            return ShortcutValidationResult.Fail(Strings.ShortcutShiftPrintableOnly);

        // 5. Same as the other app shortcut
        if (otherShortcut != null && otherShortcut.Matches(keys.VirtualKey, keys.Ctrl, keys.Alt, keys.Shift, keys.Win))
            return ShortcutValidationResult.Fail(Strings.ShortcutDuplicateApp(otherActionName));

        return ShortcutValidationResult.Valid();
    }

    private static bool IsPrintableTypingKey(int vk) =>
        (vk >= 0x30 && vk <= 0x39) || // 0-9
        (vk >= 0x41 && vk <= 0x5A) || // A-Z
        vk == VK_SPACE ||
        (vk >= 0xBA && vk <= 0xC0) || // ; = , - . / `
        (vk >= 0xDB && vk <= 0xDF) || // [ \ ] '
        vk == 0xE2;                   // ISO extra backslash key

    private static bool IsOsReservedWinKey(int vk) =>
        (vk >= 0x30 && vk <= 0x39) || // Win+1..0 taskbar slots
        vk is 0xBB or 0xBD or 0xBE or 0xBA or 0xBC or 0xBF or 0xC0 or VK_RETURN or VK_ESCAPE;
}
