using System;
using System.Collections.Generic;
using WallpaperShowcase.Interop;

namespace WallpaperShowcase.Core;

/// <summary>A keyboard shortcut: modifiers + one virtual key (zero WPF dependency).</summary>
public sealed class Hotkey
{
    public bool Ctrl { get; set; }
    public bool Alt { get; set; }
    public bool Shift { get; set; }
    public int Key { get; set; }

    public Hotkey() { }

    public Hotkey(bool ctrl, bool alt, bool shift, int key)
    {
        Ctrl = ctrl; Alt = alt; Shift = shift; Key = key;
    }

    public bool IsValid => Key != 0 && (Ctrl || Alt);

    public bool Matches(int vk, bool ctrl, bool alt, bool shift)
        => vk == Key && ctrl == Ctrl && alt == Alt && shift == Shift;

    public uint NativeModifiers =>
        (Ctrl ? Native.MOD_CONTROL : 0) | (Alt ? Native.MOD_ALT : 0) | (Shift ? Native.MOD_SHIFT : 0) | Native.MOD_NOREPEAT;

    public static string KeyName(int vk) => vk switch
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
        0x25 => "Left",
        0x26 => "Up",
        0x27 => "Right",
        0x28 => "Down",
        0x2D => "Insert",
        0x2E => "Delete",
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
        _ => ((System.Windows.Forms.Keys)vk).ToString(),
    };

    public override string ToString()
    {
        if (Key == 0) return "None";
        var parts = new List<string>(4);
        if (Ctrl) parts.Add("Ctrl");
        if (Alt) parts.Add("Alt");
        if (Shift) parts.Add("Shift");
        parts.Add(KeyName(Key));
        return string.Join(" + ", parts);
    }

    public Hotkey Clone() => new(Ctrl, Alt, Shift, Key);
}
