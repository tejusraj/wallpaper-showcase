using System;
using System.Collections.Generic;
using WallpaperShowcase.Core;

internal static class Program
{
    private static int _passed;
    private static readonly List<string> Failures = new();

    private static int Main()
    {
        Run("Empty & untouched stays neutral and blocks save", () =>
        {
            var r = PasswordValidator.Validate("", "", newTouched: false, confirmTouched: false);
            AssertEq(ValidationState.None, r.NewState);
            AssertEq("", r.NewMessage);
            AssertEq(ValidationState.None, r.ConfirmState);
            AssertEq("", r.ConfirmMessage);
            AssertEq(false, r.CanSave);
            AssertTrue(r.DisabledReason.Length > 0);
        });

        Run("Cleared after typing shows empty error", () =>
        {
            var r = PasswordValidator.Validate("", "", newTouched: true, confirmTouched: false);
            AssertEq(ValidationState.Error, r.NewState);
            AssertEq(Strings.PasswordEmpty, r.NewMessage);
            AssertEq(false, r.CanSave);
        });

        Run("Length 1..3 shows live remaining countdown", () =>
        {
            var r1 = PasswordValidator.Validate("a", "", newTouched: true, confirmTouched: false);
            AssertEq(ValidationState.Error, r1.NewState);
            AssertEq("Use at least 4 characters (3 more to go)", r1.NewMessage);
            AssertEq(false, r1.CanSave);

            var r3 = PasswordValidator.Validate("abc", "", newTouched: true, confirmTouched: false);
            AssertEq(ValidationState.Error, r3.NewState);
            AssertEq("Use at least 4 characters (1 more to go)", r3.NewMessage);
            AssertEq(false, r3.CanSave);
        });

        Run("Length 4 clears error immediately with green check", () =>
        {
            var r = PasswordValidator.Validate("abcd", "", newTouched: true, confirmTouched: false);
            AssertEq(ValidationState.Success, r.NewState);
            AssertEq(ValidationState.None, r.ConfirmState); // untouched confirm has no mismatch error
            AssertEq(false, r.CanSave); // confirm still missing
        });

        Run("Confirm prefix shows neutral 'Keep typing…' (not red)", () =>
        {
            var r = PasswordValidator.Validate("abcd", "ab", newTouched: true, confirmTouched: true);
            AssertEq(ValidationState.Hint, r.ConfirmState);
            AssertEq(Strings.ConfirmKeepTyping, r.ConfirmMessage);
            AssertEq(false, r.CanSave);
        });

        Run("Confirm non-prefix shows mismatch immediately", () =>
        {
            var r = PasswordValidator.Validate("abcd", "ax", newTouched: true, confirmTouched: true);
            AssertEq(ValidationState.Error, r.ConfirmState);
            AssertEq(Strings.ConfirmMismatch, r.ConfirmMessage);
            AssertEq(false, r.CanSave);
        });

        Run("Exact match enables Save with green checks", () =>
        {
            var r = PasswordValidator.Validate("abcd", "abcd", newTouched: true, confirmTouched: true);
            AssertEq(ValidationState.Success, r.NewState);
            AssertEq(ValidationState.Success, r.ConfirmState);
            AssertEq(Strings.ConfirmMatch, r.ConfirmMessage);
            AssertEq(true, r.CanSave);
            AssertEq("", r.DisabledReason);
        });

        Run("Editing New password after Confirm filled re-validates Confirm instantly", () =>
        {
            var r = PasswordValidator.Validate("abcde", "abcd", newTouched: true, confirmTouched: true);
            AssertEq(ValidationState.Hint, r.ConfirmState);
            AssertEq(Strings.ConfirmKeepTyping, r.ConfirmMessage);
            AssertEq(false, r.CanSave);

            var r2 = PasswordValidator.Validate("abxd", "abcd", newTouched: true, confirmTouched: true);
            AssertEq(ValidationState.Error, r2.ConfirmState);
            AssertEq(Strings.ConfirmMismatch, r2.ConfirmMessage);
            AssertEq(false, r2.CanSave);
        });

        Run("Same as saved password disables Save with clear error", () =>
        {
            var r = PasswordValidator.Validate("abcd", "abcd", newTouched: true, confirmTouched: true, sameAsSaved: true);
            AssertEq(ValidationState.Error, r.NewState);
            AssertEq(Strings.PasswordSameAsCurrent, r.NewMessage);
            AssertEq(false, r.CanSave);
            AssertEq(Strings.SaveTooltipUnchanged, r.DisabledReason);
        });

        Run("Spaces are never trimmed, edge spaces warn without blocking Save", () =>
        {
            var r = PasswordValidator.Validate(" abcd ", " abcd ", newTouched: true, confirmTouched: true);
            AssertEq(true, r.HasEdgeSpaces);
            AssertEq(true, r.CanSave);

            var rMismatch = PasswordValidator.Validate(" abcd", "abcd", newTouched: true, confirmTouched: true);
            AssertEq(false, rMismatch.CanSave);
            AssertEq(ValidationState.Error, rMismatch.ConfirmState);
        });

        Run("MaxLength (64) enforced", () =>
        {
            var ok64 = new string('x', 64);
            AssertEq(true, PasswordValidator.Validate(ok64, ok64).CanSave);

            var tooLong = new string('x', 65);
            var r = PasswordValidator.Validate(tooLong, tooLong);
            AssertEq(ValidationState.Error, r.NewState);
            AssertEq(false, r.CanSave);
        });

        Run("Strength meter classifies Weak, Okay, Strong without blocking Save", () =>
        {
            var w = PasswordValidator.Validate("1234", "1234");
            AssertEq(PasswordStrength.Weak, w.Strength);
            AssertEq(true, w.CanSave);

            var ok = PasswordValidator.Validate("hello12", "hello12");
            AssertEq(PasswordStrength.Okay, ok.Strength);
            AssertEq(true, ok.CanSave);

            var strong = PasswordValidator.Validate("MyPass!2026", "MyPass!2026");
            AssertEq(PasswordStrength.Strong, strong.Strength);
            AssertEq(true, strong.CanSave);
        });

        Console.WriteLine($"PasswordValidatorTests: {_passed} passed, {Failures.Count} failed.");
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

    private static void AssertTrue(bool cond)
    {
        if (!cond) throw new Exception("Expected true");
    }
}
