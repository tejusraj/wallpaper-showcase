# Wallpaper Showcase

A small, lightweight Windows app that lets you keep your animated **Wallpaper Engine** desktop playing on screen when you step away from your laptop — without worrying about anyone messing with your computer.

When you go idle (or hit your shortcut), it hides your open windows, desktop icons, taskbar, cursor, and notifications, locks the mouse and keyboard, and leaves just your live wallpaper running until you unlock it.

---

## Download & Install

1. Head to the [**Releases page**](https://github.com/tejusraj/wallpaper-showcase/releases/latest) and download **`WallpaperShowcase-Setup-1.2.1.exe`**.
2. Run the installer *(if Windows SmartScreen shows "Windows protected your PC" because the app is open-source and unsigned, click **More info → Run anyway**)*.
3. Pick any drive or folder you want, choose Desktop/Startup shortcuts, and click **Install**.
4. Open **Wallpaper Showcase**, set your unlock password, and click **Close to tray**.

---

## What It Does

- **Pure animated wallpaper** — minimizes your apps, hides desktop icons and taskbars across all monitors, and hides the cursor while Wallpaper Engine keeps animating at full speed.
- **Blind password unlock with Caps Lock & attempts feedback** — nothing pops up while locked. Just type your password (Numpad works too) and hit `Enter` to unlock, with live physical Caps Lock LED sync and subtle frosted-glass feedback if Caps Lock is on or an attempt is wrong.
- **Fast fingerprint & PIN unlock (Windows Hello)** — press your **Unlock PC** shortcut (`Ctrl + Shift + F12` by default, fully customizable including `Ctrl + Space` / `Alt + Space`) to pull up Windows Hello. Press `Esc` or `Win` anytime to close it cleanly back to your wallpaper.
- **Built-in updates** — quietly checks GitHub Releases for new versions and lets you upgrade in one click while keeping your settings and password intact.
- **Always-working `Win + L` backup & `Ctrl + Alt + Del` safety** — `Win + L` always locks Windows immediately as a backup. Too many wrong passwords or `Ctrl + Alt + Del` also drops straight to the normal Windows lock screen.
- **Knows when you're actually watching something** — pauses auto-lock automatically if a video or call is playing (even in a regular browser tab), if another app is playing audio (ignoring Wallpaper Engine's own music), or if the app in front of you is busy working. Also shows a quiet 10-second corner countdown before locking so a quick mouse nudge cancels it.
- **Privacy & laptop battery care** — hides Windows toast notifications while locked so messages don't pop up over your wallpaper, and automatically locks Windows (`Win + L`) if your unplugged laptop drops below your chosen battery limit (20% by default).
- **Optional minimal clock & fade styles** — pure wallpaper by default, or turn on a clean transparent corner clock and pick between *Instant*, *Smooth*, or *Cinematic* fade transitions.
- **Tiny RAM usage (~3–6 MB in the tray)** — the background tray app doesn't load WPF or GPU drivers at all; the Settings window only runs while you have it open and frees all its memory the moment you close it.

---

## Default Shortcuts

| Keys | What it does |
|---|---|
| `Ctrl + Alt + W` | Lock and start showcasing right now |
| Type password + `Enter` | Unlock from the locked screen |
| `Ctrl + Shift + F12` | Open Windows Hello (fingerprint / PIN) while locked |
| `Esc` | Clear typed keys, or dismiss Windows Hello back to wallpaper |
| `Win + L` | Lock Windows immediately (emergency backup) |

---

## Tip for Wallpaper Engine Users

In **Wallpaper Engine › Settings › Performance**, set **Other application focused** and **Other application maximized** to **Keep running** so your wallpaper never pauses while showcasing.

---

## Building It Yourself

You'll need the **.NET 10 SDK** (and **Inno Setup 6** if you also want the setup installer):

```powershell
powershell -ExecutionPolicy Bypass -File tools\build-release.ps1 -Version 1.2.1
```

Your setup installer and portable `.exe` will end up in the `release\` folder.

## License

[MIT](LICENSE)
