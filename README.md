# LG UltraFine Input Switch (Windows + Intel IGCL)

Switch the input source on an LG UltraFine (and similar recent LG monitors) from
Windows, on machines with an **Intel GPU**, when the standard DDC/CI stack
(ControlMyMonitor, Twinkle Tray, ClickMonitorDDC, etc.) silently fails to do it.

## Why the standard tools don't work

Recent LG monitors implement input switching as a **manufacturer-private VCP
feature (`0xF4`)** sent over a **separate I2C source address (`0x50`)**, instead
of the standard VCP `0x60` "Input Source" feature most monitors use. Windows'
built-in DDC/CI stack (and every GUI tool built on top of it) hardcodes the
standard host source address `0x51` and has no way to override it, so the
command never reaches the monitor.

This is the same root cause documented by the `ddcutil` project for Linux:
[Switching input source on LG monitors](https://github.com/rockowitz/ddcutil/wiki/Switching-input-source-on-LG-monitors).
This repo is the Windows/Intel equivalent of `ddcutil --i2c-source-addr=x50`,
built on **Intel's IGCL** (`ctlI2CAccess`), which — unlike the Win32 DDC/CI
API — lets a caller specify the I2C source address directly.

Other GPU vendors already have a solution:
[lg-input-switch](https://github.com/meer-cha/lg-input-switch) (NVIDIA NvAPI),
[LGInputSwitch](https://github.com/phillip9933/LGInputSwitch) (AMD ADL).
This repo fills the same gap for **Intel** integrated/discrete graphics.

## Requirements

- Windows 10/11, Intel GPU with a driver that ships the IGCL runtime
  (`C:\Windows\System32\ControlLib.dll` — this comes with any reasonably
  recent Intel graphics driver, no separate install needed).
- Administrator rights (writing over `ctlI2CAccess` requires elevation).
- No Visual Studio required — everything here builds with the C# compiler
  that ships with the .NET Framework (`csc.exe`), via `build.bat`.

## Building

```
build.bat
```

Produces `switch.exe` (CLI) and `LgTrayApp.exe` (tray app) in the repo root.

## CLI usage

```
switch.exe hdmi1     # confirmed 0x90 on an LG UltraFine (307NTRL7N334)
switch.exe hdmi2     # confirmed 0x91
switch.exe dp        # 0xD0, confirmed on the same unit
switch.exe usbc      # 0xD2, unverified -- values vary by model, test before relying on it
switch.exe --list    # list attached external displays (no admin needed)
switch.exe 0xNN      # send a raw VCP 0xF4 value
```

The first admin-only run will prompt UAC.

## Tray app

`LgTrayApp.exe` runs in the system tray with a right-click menu and configurable
global hotkeys (default `Ctrl+Alt+F1`..`F4`). It generates
`lg-switch-config.ini` next to the exe on first run:

```ini
hdmi1=0x90,Ctrl+Alt+F1
hdmi2=0x91,Ctrl+Alt+F2
dp=0xD0,Ctrl+Alt+F3
usbc=0xD2,Ctrl+Alt+F4
```

### Multiple monitors

Each binding key can be prefixed with a display index (`N.name`) to target a
specific external monitor when more than one is connected. Use the tray
menu's "List displays" (or `switch.exe --list`) to see which index is which,
then give each monitor's inputs their own hotkeys:

```ini
0.hdmi1=0x90,Ctrl+Alt+F1
0.hdmi2=0x91,Ctrl+Alt+F2
1.hdmi1=0x90,Ctrl+Alt+F5
1.hdmi2=0x91,Ctrl+Alt+F6
```

Keys without a `N.` prefix default to display index `0`, so existing
single-monitor configs keep working unchanged.

Edit it (tray menu -> "Edit config file...") and click "Reload config" to
apply changes without restarting.

### Running at logon without a UAC prompt every boot

Since every switch requires admin rights, the tray app needs to run elevated.
Rather than a Startup-folder shortcut (which would re-prompt UAC on every
login), register it as a Scheduled Task that runs elevated silently:

```bat
schtasks /Create /TN "LG Input Switch" /TR "\"C:\Program Files\lg-input-switch\LgTrayApp.exe\"" /SC ONLOGON /RL HIGHEST /F
```

## Verifying values for your specific monitor

VCP `0xF4` value-to-input mapping varies by LG model/firmware. Values above
were confirmed by physically watching the screen switch while testing on an
LG UltraFine (serial `307NTRL7N334`) with an Intel Core i7-1255U (Iris Xe).
The `0x50` sidechannel is **write-only** — it does not report back whether a
switch succeeded (same caveat `ddcutil` documents, hence its `--noverify`
flag) — so there is no way to confirm a guessed value except watching the
screen. Use `tools/Diagnose.cs` to sanity-check I2C connectivity (VCP `0x10`
brightness read) before assuming a switch attempt failed for protocol reasons.

## How it works

Intel's IGCL exposes `ctlI2CAccess(hDisplayOutput, ctl_i2c_access_args_t*)`.
Its `Address` field is the raw I2C bus address (`0x6E`, the standard DDC/CI
monitor address `0x37<<1`), and its `Offset` field turns out to be the DDC/CI
**source address** byte embedded in the packet's checksum -- the one field
the standard Windows DDC/CI API never lets you touch. Setting `Offset = 0x50`
and building a normal VCP `Set`/`Get` packet around it is enough to reach
the LG sidechannel:

```
[dest=0x6E] [src=0x50] [len=0x84] [op=0x03 SetVCP] [vcp=0xF4] [hi=0x00] [lo=value] [xor checksum]
```

See [`src/Program.cs`](src/Program.cs) for the full implementation, and
[`tools/Diagnose.cs`](tools/Diagnose.cs) for a read-only probe that compares
source `0x51` vs `0x50` behavior.

## Support

If this saved you the afternoon it cost me to reverse-engineer, a tip is appreciated: <https://paypal.me/jason7536>

## License

MIT
