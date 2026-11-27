using System;

namespace WallpaperShowcase.Core;

public enum ValidationState
{
    None,
    Hint,
    Success,
    Error,
}

public enum PasswordStrength
{
    None,
    Weak,
    Okay,
    Strong,
}

public sealed record PasswordValidationResult(
    string NewMessage,
    ValidationState NewState,
    string ConfirmMessage,
    ValidationState ConfirmState,
    bool HasEdgeSpaces,
    PasswordStrength Strength,
    bool CanSave,
    string DisabledReason);

/// <summary>
/// Pure, stateless password validator used for live keystroke feedback and unit testing.
/// Never trims input: spaces are valid characters, with a non-blocking warning on leading/trailing spaces.
/// </summary>
public static class PasswordValidator
{
    public const int MinLength = 4;
    public const int MaxLength = 64;

    /// <summary>Simple overload: treats non-empty fields as touched.</summary>
    public static PasswordValidationResult Validate(string newPw, string confirmPw)
        => Validate(newPw, confirmPw, newTouched: newPw.Length > 0, confirmTouched: confirmPw.Length > 0, sameAsSaved: false);

    /// <summary>Full live validation with untouched/cleared tracking and unchanged-password flag.</summary>
    public static PasswordValidationResult Validate(
        string newPw,
        string confirmPw,
        bool newTouched,
        bool confirmTouched,
        bool sameAsSaved = false,
        bool checkingSaved = false)
    {
        newPw ??= "";
        confirmPw ??= "";

        // 1. Validate "New password"
        string newMsg = "";
        ValidationState newState = ValidationState.None;
        bool newValid = false;

        if (newPw.Length == 0)
        {
            if (newTouched)
            {
                newMsg = Strings.PasswordEmpty;
                newState = ValidationState.Error;
            }
        }
        else if (newPw.Length < MinLength)
        {
            newMsg = Strings.PasswordTooShort(MinLength, MinLength - newPw.Length);
            newState = ValidationState.Error;
        }
        else if (newPw.Length > MaxLength)
        {
            newMsg = Strings.PasswordTooLong(MaxLength);
            newState = ValidationState.Error;
        }
        else if (sameAsSaved)
        {
            newMsg = Strings.PasswordSameAsCurrent;
            newState = ValidationState.Error;
        }
        else
        {
            newMsg = Strings.PasswordLengthOk;
            newState = ValidationState.Success;
            newValid = true;
        }

        // 2. Leading/trailing spaces hint (never trims, never blocks saving)
        bool hasEdgeSpaces = newPw.Length > 0 && (char.IsWhiteSpace(newPw[0]) || char.IsWhiteSpace(newPw[^1]));

        // 3. Optional strength hint (never blocks saving once MinLength is met)
        var strength = ComputeStrength(newPw);

        // 4. Validate "Confirm password"
        string confirmMsg = "";
        ValidationState confirmState = ValidationState.None;
        bool confirmMatches = false;

        if (confirmPw.Length == 0)
        {
            if (confirmTouched && newPw.Length > 0)
            {
                confirmMsg = Strings.ConfirmEmpty;
                confirmState = ValidationState.Hint;
            }
        }
        else
        {
            if (newPw.Length == 0 || !newPw.StartsWith(confirmPw, StringComparison.Ordinal))
            {
                confirmMsg = Strings.ConfirmMismatch;
                confirmState = ValidationState.Error;
            }
            else if (confirmPw.Length < newPw.Length)
            {
                confirmMsg = Strings.ConfirmKeepTyping;
                confirmState = ValidationState.Hint;
            }
            else
            {
                confirmMsg = Strings.ConfirmMatch;
                confirmState = ValidationState.Success;
                confirmMatches = true;
            }
        }

        // 5. Save eligibility & disabled tooltip explanation
        bool canSave = newValid && confirmMatches && !sameAsSaved && !checkingSaved;
        string disabledReason = "";
        if (!canSave)
        {
            if (newPw.Length == 0) disabledReason = Strings.SaveTooltipEnterNew(MinLength);
            else if (newPw.Length < MinLength) disabledReason = Strings.PasswordTooShort(MinLength, MinLength - newPw.Length);
            else if (newPw.Length > MaxLength) disabledReason = Strings.PasswordTooLong(MaxLength);
            else if (sameAsSaved) disabledReason = Strings.SaveTooltipUnchanged;
            else if (confirmPw.Length == 0) disabledReason = Strings.SaveTooltipConfirm;
            else if (!confirmMatches) disabledReason = Strings.SaveTooltipMismatch;
            else if (checkingSaved) disabledReason = Strings.SaveTooltipChecking;
        }

        return new PasswordValidationResult(
            newMsg,
            newState,
            confirmMsg,
            confirmState,
            hasEdgeSpaces,
            strength,
            canSave,
            disabledReason);
    }

    public static PasswordStrength ComputeStrength(string pw)
    {
        if (string.IsNullOrEmpty(pw)) return PasswordStrength.None;

        bool hasLower = false, hasUpper = false, hasDigit = false, hasSymbol = false;
        foreach (char c in pw)
        {
            if (char.IsLower(c)) hasLower = true;
            else if (char.IsUpper(c)) hasUpper = true;
            else if (char.IsDigit(c)) hasDigit = true;
            else hasSymbol = true;
        }

        int classes = (hasLower ? 1 : 0) + (hasUpper ? 1 : 0) + (hasDigit ? 1 : 0) + (hasSymbol ? 1 : 0);
        if (pw.Length < 6 || (pw.Length < 8 && classes <= 1)) return PasswordStrength.Weak;
        if (pw.Length >= 10 && classes >= 3) return PasswordStrength.Strong;
        if (pw.Length >= 12 && classes >= 2) return PasswordStrength.Strong;
        return PasswordStrength.Okay;
    }
}
