using System;
using System.Collections.Generic;
using WallpaperShowcase.Core;

internal static class Program
{
    private static int _passed;
    private static readonly List<string> Failures = new();

    private static int Main()
    {
        var defaultShowcase = AppSettings.DefaultShowcaseHotkey; // Ctrl + Alt + W
        var defaultHello = AppSettings.DefaultHelloHotkey;       // Ctrl + Shift + F12

        Run("Only a modifier held returns neutral hint", () =>
        {
            var r = ShortcutValidator.ValidateShortcut(
                new ShortcutKeys(Ctrl: true, Alt: true, Shift: false, Win: false, VirtualKey: 0),
                defaultHello, Strings.ShortcutRowHelloUnlock);
            AssertEq(false, r.Ok);
            AssertEq(ShortcutValidationKind.ModifierOnlyHint, r.Kind);
            AssertEq(Strings.ShortcutOnlyModifierHint, r.Message);
        });

        Run("Bare letter without modifier returns Add Ctrl/Alt/Shift error", () =>
        {
            var r = ShortcutValidator.ValidateShortcut(
                new ShortcutKeys(false, false, false, false, 'A'),
                defaultHello, Strings.ShortcutRowHelloUnlock);
            AssertEq(false, r.Ok);
            AssertEq(ShortcutValidationKind.Error, r.Kind);
            AssertEq(Strings.ShortcutNeedModifier, r.Message);
        });

        Run("Bare F-key (F1-F12) without modifier is also rejected", () =>
        {
            var r = ShortcutValidator.ValidateShortcut(
                new ShortcutKeys(false, false, false, false, 0x70), // F1
                defaultHello, Strings.ShortcutRowHelloUnlock);
            AssertEq(false, r.Ok);
            AssertEq(Strings.ShortcutNeedModifier, r.Message);

            var r12 = ShortcutValidator.ValidateShortcut(
                new ShortcutKeys(false, false, false, false, 0x7B), // F12
                defaultHello, Strings.ShortcutRowHelloUnlock);
            AssertEq(false, r12.Ok);
            AssertEq(Strings.ShortcutNeedModifier, r12.Message);
        });

        Run("Critical Windows system combos still return Windows error", () =>
        {
            ShortcutKeys[] blocked =
            [
                new(false, true,  false, false, ShortcutValidator.VK_TAB),    // Alt+Tab
                new(false, true,  true,  false, ShortcutValidator.VK_TAB),    // Alt+Shift+Tab
                new(false, true,  false, false, ShortcutValidator.VK_F4),     // Alt+F4
                new(true,  true,  false, false, ShortcutValidator.VK_DELETE), // Ctrl+Alt+Del
                new(false, false, false, true,  'L'),                         // Win+L
                new(true,  false, true,  false, ShortcutValidator.VK_ESCAPE), // Ctrl+Shift+Esc
                new(true,  false, false, false, ShortcutValidator.VK_ESCAPE), // Ctrl+Esc
            ];
            foreach (var combo in blocked)
            {
                var r = ShortcutValidator.ValidateShortcut(combo, defaultHello, Strings.ShortcutRowHelloUnlock);
                AssertEq(false, r.Ok);
                AssertEq(Strings.ShortcutBlockedSystem, r.Message);
            }
        });

        Run("Ctrl+Space and Alt+Space are allowed cleanly", () =>
        {
            var ctrlSpace = new ShortcutKeys(true, false, false, false, ShortcutValidator.VK_SPACE);
            var altSpace = new ShortcutKeys(false, true, false, false, ShortcutValidator.VK_SPACE);

            var rShowcase = ShortcutValidator.ValidateShortcut(ctrlSpace, altSpace.ToHotkey(), Strings.ShortcutRowHelloUnlock);
            AssertEq(true, rShowcase.Ok);
            AssertEq("", rShowcase.Message);

            var rHello = ShortcutValidator.ValidateShortcut(altSpace, ctrlSpace.ToHotkey(), Strings.ShortcutRowStartShowcase);
            AssertEq(true, rHello.Ok);
            AssertEq("", rHello.Message);

            // Still rejects setting the same shortcut on both rows
            var rDup = ShortcutValidator.ValidateShortcut(ctrlSpace, ctrlSpace.ToHotkey(), Strings.ShortcutRowStartShowcase);
            AssertEq(false, rDup.Ok);
            AssertEq("Already used by Show Wallpaper.", rDup.Message);
        });

        Run("Shift + single letter or digit alone is rejected", () =>
        {
            var rLetter = ShortcutValidator.ValidateShortcut(
                new ShortcutKeys(false, false, true, false, 'K'),
                defaultHello, Strings.ShortcutRowHelloUnlock);
            AssertEq(false, rLetter.Ok);
            AssertEq(Strings.ShortcutShiftPrintableOnly, rLetter.Message);

            var rDigit = ShortcutValidator.ValidateShortcut(
                new ShortcutKeys(false, false, true, false, '5'),
                defaultHello, Strings.ShortcutRowHelloUnlock);
            AssertEq(false, rDigit.Ok);
            AssertEq(Strings.ShortcutShiftPrintableOnly, rDigit.Message);
        });

        Run("Shift + F-key is allowed when not duplicating other row", () =>
        {
            var r = ShortcutValidator.ValidateShortcut(
                new ShortcutKeys(false, false, true, false, 0x78), // Shift+F9
                defaultHello, Strings.ShortcutRowHelloUnlock);
            AssertEq(true, r.Ok);
            AssertEq("", r.Message);
        });

        Run("Duplicate of the other row names that row accurately", () =>
        {
            var r1 = ShortcutValidator.ValidateShortcut(
                new ShortcutKeys(true, false, true, false, 0x7B), // Ctrl+Shift+F12
                defaultHello, Strings.ShortcutRowHelloUnlock);
            AssertEq(false, r1.Ok);
            AssertEq("Already used by Unlock PC.", r1.Message);

            var r2 = ShortcutValidator.ValidateShortcut(
                new ShortcutKeys(true, true, false, false, 'W'), // Ctrl+Alt+W
                defaultShowcase, Strings.ShortcutRowStartShowcase);
            AssertEq(false, r2.Ok);
            AssertEq("Already used by Show Wallpaper.", r2.Message);
        });

        Run("Valid combos pass cleanly", () =>
        {
            var r1 = ShortcutValidator.ValidateShortcut(
                new ShortcutKeys(true, true, false, false, 'W'),
                defaultHello, Strings.ShortcutRowHelloUnlock);
            AssertEq(true, r1.Ok);

            var r2 = ShortcutValidator.ValidateShortcut(
                new ShortcutKeys(true, false, true, false, 0x7B),
                defaultShowcase, Strings.ShortcutRowStartShowcase);
            AssertEq(true, r2.Ok);

            var r3 = ShortcutValidator.ValidateShortcut(
                new ShortcutKeys(true, true, true, false, 'L'),
                defaultShowcase, Strings.ShortcutRowStartShowcase);
            AssertEq(true, r3.Ok);
        });

        Run("Modifier order is always Ctrl, Alt, Shift, Win, then friendly key name", () =>
        {
            var hk = new Hotkey(ctrl: true, alt: true, shift: true, key: ShortcutValidator.VK_UP, win: true);
            AssertEq("Ctrl + Alt + Shift + Win + ↑", hk.ToString());
            AssertEq("↑", Hotkey.KeyName(ShortcutValidator.VK_UP));
            AssertEq("↓", Hotkey.KeyName(ShortcutValidator.VK_DOWN));
            AssertEq("←", Hotkey.KeyName(ShortcutValidator.VK_LEFT));
            AssertEq("→", Hotkey.KeyName(ShortcutValidator.VK_RIGHT));
            AssertEq("Esc", Hotkey.KeyName(ShortcutValidator.VK_ESCAPE));
            AssertEq("Space", Hotkey.KeyName(ShortcutValidator.VK_SPACE));
            AssertEq("Enter", Hotkey.KeyName(ShortcutValidator.VK_RETURN));
            AssertEq("Tab", Hotkey.KeyName(ShortcutValidator.VK_TAB));
            AssertEq("F12", Hotkey.KeyName(0x7B));
            AssertEq("W", Hotkey.KeyName('W'));
        });

        Run("AppSettings.Normalize preserves saved Ctrl+Space, Alt+Space, and custom shortcuts", () =>
        {
            var spaceCombos = new AppSettings
            {
                ShowcaseHotkey = new Hotkey(ctrl: true, alt: false, shift: false, key: ShortcutValidator.VK_SPACE),
                HelloHotkey = new Hotkey(ctrl: false, alt: true, shift: false, key: ShortcutValidator.VK_SPACE),
            };
            spaceCombos.Normalize();
            AssertEq("Ctrl + Space", spaceCombos.ShowcaseHotkey.ToString());
            AssertEq("Alt + Space", spaceCombos.HelloHotkey.ToString());

            var custom = new AppSettings
            {
                ShowcaseHotkey = new Hotkey(ctrl: true, alt: true, shift: false, key: 'K'),
                HelloHotkey = new Hotkey(ctrl: true, alt: true, shift: false, key: 'H'),
            };
            custom.Normalize();
            AssertEq("Ctrl + Alt + K", custom.ShowcaseHotkey.ToString());
            AssertEq("Ctrl + Alt + H", custom.HelloHotkey.ToString());
        });

        Console.WriteLine($"ShortcutValidatorTests: {_passed} passed, {Failures.Count} failed.");
        foreach (var f in Failures) Console.Error.WriteLine("  FAIL: " + f);
        return Failures.Count == 0 ? 0 : 1;
    }

    private static void Run(string name, Action body)
    {
        try { body(); _passed++; }
        catch (Exception ex) { Failures.Add($"{name} -> {ex.Message}"); }
    }

    private static void AssertEq<T>(T expected, T actual)
    {
        if (!Equals(expected, actual))
            throw new Exception($"Expected '{expected}', got '{actual}'");
    }
}
