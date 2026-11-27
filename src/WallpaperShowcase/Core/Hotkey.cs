using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace WallpaperShowcase.Core;

/// <summary>
/// A keyboard shortcut: fixed-order modifiers (Ctrl, Alt, Shift, Win) + one virtual key.
/// Zero WPF/WinForms dependency so core logic and unit tests share one source of truth.
/// </summary>
public sealed class Hotkey
{
    private const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8, MOD_NOREPEAT = 0x4000;
    private const uint MAPVK_VK_TO_CHAR = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint idThread);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyEx(uint uCode, uint uMapType, IntPtr dwhkl);

    public bool Ctrl { get; set; }
    public bool Alt { get; set; }
    public bool Shift { get; set; }
    public bool Win { get; set; }
    public int Key { get; set; }

    public Hotkey() { }

    public Hotkey(bool ctrl, bool alt, bool shift, int key, bool win = false)
    {
        Ctrl = ctrl;
        Alt = alt;
        Shift = shift;
        Win = win;
        Key = key;
    }

    public bool HasAnyModifier => Ctrl || Alt || Shift || Win;

    public bool IsValid => Key != 0 && HasAnyModifier;

    public bool Matches(int vk, bool ctrl, bool alt, bool shift, bool win = false)
        => vk == Key && ctrl == Ctrl && alt == Alt && shift == Shift && win == Win;

    public bool Matches(Hotkey? other)
        => other != null && Matches(other.Key, other.Ctrl, other.Alt, other.Shift, other.Win);

    public Hotkey Clone() => new(Ctrl, Alt, Shift, Key, Win);

    public uint NativeModifiers =>
        (Ctrl ? MOD_CONTROL : 0) |
        (Alt ? MOD_ALT : 0) |
        (Shift ? MOD_SHIFT : 0) |
        (Win ? MOD_WIN : 0) |
        MOD_NOREPEAT;

    /// <summary>Returns display keycap parts in fixed order: Ctrl, Alt, Shift, Win, then the key.</summary>
    public List<string> ToKeyParts()
    {
        var parts = new List<string>(5);
        if (Key == 0)
        {
            parts.Add("None");
            return parts;
        }
        if (Ctrl) parts.Add("Ctrl");
        if (Alt) parts.Add("Alt");
        if (Shift) parts.Add("Shift");
        if (Win) parts.Add("Win");
        parts.Add(KeyName(Key));
        return parts;
    }

    public static string KeyName(int vk)
    {
        string? fixedName = vk switch
        {
            >= 0x30 and <= 0x39 => ((char)vk).ToString(),
            >= 0x41 and <= 0x5A => ((char)vk).ToString(),
            >= 0x60 and <= 0x69 => "Num " + (vk - 0x60),
            >= 0x70 and <= 0x87 => "F" + (vk - 0x6F),
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => "Enter",
            0x13 => "Pause",
            0x1B => "Esc",
            0x20 => "Space",
            0x21 => "Page Up",
            0x22 => "Page Down",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "←",
            0x26 => "↑",
            0x27 => "→",
            0x28 => "↓",
            0x2C => "Print Screen",
            0x2D => "Insert",
            0x2E => "Delete",
            0x6A => "Num *",
            0x6B => "Num +",
            0x6D => "Num -",
            0x6E => "Num .",
            0x6F => "Num /",
            _ => null,
        };
        if (fixedName != null) return fixedName;

        // Layout-aware printable key label for OEM / international keyboard layouts
        if (OperatingSystem.IsWindows())
        {
            try
            {
                var hkl = GetKeyboardLayout(0);
                uint mapped = MapVirtualKeyEx((uint)vk, MAPVK_VK_TO_CHAR, hkl);
                char ch = (char)(mapped & 0xFFFF);
                if (ch != '\0' && !char.IsControl(ch) && !char.IsWhiteSpace(ch))
                    return char.ToUpperInvariant(ch).ToString();
            }
            catch { }
        }

        return vk switch
        {
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "`",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            _ => $"Key 0x{vk:X2}",
        };
    }

    public override string ToString()
        => Key == 0 ? "None" : string.Join(" + ", ToKeyParts());
}
