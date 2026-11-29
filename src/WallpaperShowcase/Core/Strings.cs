namespace WallpaperShowcase.Core;

/// <summary>
/// Centralized UI copy and validation strings for easy editing and consistency.
/// </summary>
public static class Strings
{
    // Password validation
    public const string PasswordEmpty = "Password can't be empty.";
    public static string PasswordTooShort(int min, int remaining) => $"Use at least {min} characters ({remaining} more to go)";
    public static string PasswordTooLong(int max) => $"Use at most {max} characters.";
    public const string PasswordLengthOk = "Looks good";
    public const string PasswordSameAsCurrent = "New password must be different from your current password.";
    public const string PasswordEdgeSpaces = "Starts or ends with a space — spaces count as part of your password.";
    public const string PasswordCapsLock = "Caps Lock is on.";

    public const string ConfirmMismatch = "Passwords don't match";
    public const string ConfirmKeepTyping = "Keep typing…";
    public const string ConfirmMatch = "Passwords match";
    public const string ConfirmEmpty = "Re-enter your password to confirm.";

    public const string StrengthWeak = "Weak";
    public const string StrengthOkay = "Okay";
    public const string StrengthStrong = "Strong";

    // Disabled Save button tooltips
    public static string SaveTooltipEnterNew(int min) => $"Enter a password of at least {min} characters";
    public const string SaveTooltipConfirm = "Re-enter the password in Confirm password";
    public const string SaveTooltipMismatch = "Both password fields must match before saving";
    public const string SaveTooltipUnchanged = "Enter a different password from your current one";
    public const string SaveTooltipChecking = "Checking password…";

    // Password status & toasts
    public const string PasswordProtectionOn = "PC protected · password set";
    public const string PasswordProtectionOff = "Not protected · no password set";
    public const string ToastPasswordSaved = "Password saved";
    public const string ToastPasswordRemoved = "Password removed";
    public const string ToastPasswordRestored = "Password restored";

    // Remove password dialog
    public const string RemoveDialogTitle = "Remove unlock password?";
    public const string RemoveDialogBodyBase =
        "PC protection and Lock when away will turn off until you set a new password.";
    public const string RemoveDialogHelloWarning =
        "Windows Hello isn't set up on this PC, so your PC won't be protected until you create a new password.";
    public const string RemoveDialogWrongPassword = "Current password is incorrect.";
    public const string RemoveDialogEnterCurrent = "Enter your current password to confirm removal.";
    public const string RemoveDialogHelloVerified = "Identity verified with Windows Hello.";

    // Test unlock dialog
    public const string TestUnlockTitle = "Test unlock password";
    public const string TestUnlockSubtitle = "Enter your saved password to verify it without locking your PC.";
    public const string TestUnlockMatched = "Password verified. This will unlock your PC.";
    public const string TestUnlockWrong = "Incorrect password. Try again.";

    // Shortcut editor & validation
    public const string ShortcutRowStartShowcase = "Show Wallpaper";
    public const string ShortcutRowHelloUnlock = "Unlock PC";
    public const string ShortcutRecordingPlaceholder = "Press your new shortcut";
    public const string ShortcutRecordingHelper = "Hold Ctrl, Alt or Shift, then press a key. Esc to cancel.";
    public const string ShortcutRecordingAccessibleName = "Recording shortcut. Press the new key combination.";
    public const string ShortcutOnlyModifierHint = "Now press a letter, number or F-key.";
    public const string ShortcutNeedModifier = "Add Ctrl, Alt or Shift so it doesn't trigger while typing.";
    public const string ShortcutBlockedSystem = "Windows already uses this combo.";
    public static string ShortcutDuplicateApp(string otherRowName) => $"Already used by {otherRowName}.";
    public const string ShortcutShiftPrintableOnly = "Pick a combo with Ctrl or Alt too.";
    public const string ShortcutInUseExternal = "Windows or another app is already using this shortcut. Try a different one.";
    public const string ShortcutSaved = "Shortcut saved";
    public const string ShortcutResetToast = "Shortcut reset";
    public static string ShortcutDefaultHint(string shortcutLabel) => $"Default: {shortcutLabel}";

    // Footer & Tray
    public const string CloseToTrayTooltip = "Hides Settings while Wallpaper Showcase stays running quietly in the system tray.";
}
