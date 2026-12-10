# FanPilot

A Windows system-tray app that keeps your PC cool or quiet, your way, and lights it up:

- **Fans:** monitors every CPU and GPU (temperature, clock, load) and automatically optimizes fan speeds toward your **Silence ↔ Performance** preference. You can also draw your own fan curves.
- **Local AI:** a self-learning thermal model figures out how your PC heats up and goes straight to the quietest fan speed that holds your target. An optional local language model turns descriptions like *"slow ocean waves that turn red when the GPU is hot"* into lighting effects. Everything runs on your PC.
- **RGB lighting:** 40 effects across motherboard RGB (MSI Mystic Light), Windows Dynamic Lighting devices and everything OpenRGB supports. Effects can react to temperatures, load, fan speed, music and the colors on your screen.
- **20 languages:** English, Español, Français, Deutsch, Português (Brasil), Italiano, Nederlands, Polski, Türkçe, Русский, Українська, العربية, हिन्दी, Bahasa Indonesia, Tiếng Việt, ไทย, 日本語, 한국어, 简体中文 and 繁體中文. FanPilot follows your Windows display language; pick another one under Settings → Language.

**No bundled driver.** FanPilot never installs a kernel driver. On its own it controls GPU fans (through the graphics driver) and USB fan hubs, and reads CPU clock and load from Windows. If the [PawnIO](https://pawnio.eu) driver is installed (it ships with tools like FanControl and LibreHardwareMonitor), FanPilot uses it for CPU temperatures and the motherboard fan headers: CPU fan, pump and case fans. You can switch this off under Settings → Hardware access; those fans then follow your BIOS curve.

![FanPilot dashboard](docs/images/overview.png)

## Download

Get **`FanPilot-x.y.z.msi`** from the [latest release](https://github.com/HemWeb-NL/FanPilot/releases/latest) and run it. FanPilot then keeps itself up to date from this repository's releases.

📖 **[User guide](docs/USER-GUIDE.md)**: every page, setting and lighting effect explained, with screenshots.

Sensor reading uses [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0).

---

## Build the MSI installer (one time, a few minutes)

**Option A — on your PC** (only one tool needed)

1. Install the .NET 8 SDK: open a terminal and run `winget install Microsoft.DotNet.SDK.8`
2. Open a **new** terminal window, unzip this folder, and double-click **`build.bat`**.
3. You get:
   - **`dist\FanPilot-1.4.0.msi`** — the Windows Installer package
   - `publish\FanPilot.exe` — a portable single-file version (no install needed)

The MSI is built with the [WiX Toolset](https://wixtoolset.org) v5, which `build.bat` downloads automatically through NuGet. Nothing else to install.

**Option B — in the cloud (nothing to install)**
Push this folder to a GitHub repository. The included workflow (`.github/workflows/build.yml`) builds both files; download **FanPilot-MSI** from the run's *Artifacts*.

## Publish a release (maintainers)

1. Bump the version in `FanPilot.csproj`, `build.bat` and `installer/FanPilot.wixproj`, and add `docs/release-notes/vX.Y.Z.md`. If you added or changed UI texts, add them to every file in `src/Localization/lang/` and run `python tools/check_translations.py` (it must print `OK`).
2. Commit, then tag and push: `git tag vX.Y.Z && git push origin main vX.Y.Z`.
3. The workflow builds the MSI and publishes a GitHub release with `SHA256SUMS.txt`. Every installed copy picks it up within 6 hours.

## Install

Double-click `FanPilot-1.4.0.msi` (or deploy it silently with `msiexec /i FanPilot-1.4.0.msi /qn`). It:

- installs FanPilot to `C:\Program Files\FanPilot` and adds it to the Start menu and *Settings → Apps*;
- **sets FanPilot to start automatically with Windows**. It launches about 10 seconds after you sign in, with admin rights and no UAC prompt, and sits in the system tray. To skip autostart in a silent install: `msiexec /i FanPilot-1.4.0.msi AUTOSTART=0`;
- offers to launch FanPilot when setup finishes.


Installing a newer MSI upgrades in place and keeps your settings. You can toggle autostart any time: right-click the tray icon → **Start with Windows**.

> Why at sign-in rather than before it? A tray app needs a desktop session. Until you sign in, your fans simply follow the BIOS curve, exactly as they do today.

## First run

1. Left-click the tray icon to open the dashboard.
2. Click **Calibrate fans** once (1–2 minutes, audible). FanPilot learns, per fan, the lowest speed where it still spins and restarts reliably, and the speed above which it only gets louder, not faster.
3. Pick your balance with the slider or **Silent / Balanced / Performance**.

## The dashboard

- **CPU and GPU cards** — animated temperature ring (green → amber → red as it nears the limit), clock speed with peak core clock, load bar, power draw, GPU hot spot, and a *THROTTLING* badge when clocks drop from heat. On multi-CPU (multi-socket) or multi-GPU systems each card gets a tab per device, showing its live temperature with a colored dot, so the hot one stands out.
- **Fan optimization** — gradient Silence ↔ Performance slider (drag, click a preset, or scroll), with the resulting CPU/GPU target temperatures and idle fan speed shown live.
- **Mode switch** (top right) — Automatic · Full speed · BIOS control.
- **Last 5 minutes** — smooth area chart of CPU temp, GPU temp and average fan speed. Hover for exact values.
- **Fans** — every fan with a spinning icon, RPM, animated speed bar and its learned speed range. Click the role pill to choose what it follows (Auto, CPU, GPU, Case, Fixed speed, or Leave to BIOS); double-click a name to rename it.

The tray icon shows the hottest CPU or GPU in a colored badge. The dark right-click menu has a live line for every CPU and GPU, plus presets, modes, calibration, autostart and exit.

## How the automatic optimization works

Every second FanPilot reads CPU and GPU temperature, load and clock, then for each fan:

| Step | What it does |
|---|---|
| Target temperature | Your preference sets a target to hold under load: Silent ≈ 78–80 °C, Balanced ≈ 72 °C, Performance ≈ 64–65 °C (always at least 8 °C below the critical limit). |
| Fan curve | Smooth curve from the fan's floor at idle, through the target, to 100% just below critical. |
| Load anticipation | Performance-leaning settings raise fan speed as soon as CPU/GPU load rises, before heat arrives, to protect boost clocks. Silent ignores short spikes. |
| Adaptive trim | Slowly learns how much airflow your system really needs. Silent finds the *lowest* speed that still holds the target; Performance only ever adds airflow. |
| Smoothing | Temperature smoothing, a dead-band and ramp-rate limits keep fan noise steady. Silent ramps gently; Performance reacts fast. |
| Learned limits | Never below a fan's calibrated minimum (no stalling). In quieter settings, never above its "saturation" speed, where extra noise buys no cooling. |
| Throttle guard | If clocks drop under load while the chip is near its limit, fans are boosted and you get a notification. |

In a 15-minute idle → gaming → idle simulation, Silent held about 78 °C at the lowest fan speed with only 4 speed changes, while Performance kept temperatures lowest and reacted to every load spike.

**Which fans follow what (Auto):**

- Each graphics card's own fans follow **that card**. With two or more GPUs, a hot GPU 2 spins up its own fans without making GPU 1 louder.
- Headers named CPU/Pump/AIO follow the CPU. On dual-socket boards they follow **whichever CPU is hotter**.
- Other case fans follow whichever CPU or GPU needs the most airflow.
- Integrated graphics (Intel iGPU, AMD APU graphics) are shown but not used as a separate heat source: they share the CPU's cooler, so the CPU temperature already covers them.

Every CPU package and GPU gets its own smoothing, adaptive trim and throttle detection. Click a fan's role pill to change what it follows. With several CPUs or GPUs, *Follow CPU* and *Follow GPU* open a submenu: the hottest one, or one specific device (and, for a card's own fans, *Its own card*). Many boards only report names like "Fan #2", so rename them and set the role yourself if needed.

## Lighting

Open the **Lighting** page:

- **Devices** (left) shows every connected RGB device and zone with a live preview, plus the status of each connection.
  - **MSI Mystic Light:** motherboard RGB headers (JRGB, JRAINBOW). It's experimental, off until you enable it in Settings, and limited to verified boards (currently MS-7E26). It never writes to the board's flash memory, and your previous lighting comes back when FanPilot exits.
  - **OpenRGB:** RAM, GPUs, coolers, fan hubs, keyboards, other motherboards and more, through the free OpenRGB app's SDK server.
  - **Windows Dynamic Lighting:** compatible keyboards, mice and light bars. Windows only lets non-Store apps light these while FanPilot's window is active.
- **Effects:** 40 effects in seven groups (Basic, Animated, Nature, Party, Reactive, Audio, Screen), each with a live preview. They include rainbow wave, comet, meteor shower, fire, aurora, ocean, thunderstorm, starry night, digital rain, plasma, temperature color, CPU/GPU load meters, fan spin, audio spectrum, beat pulse, VU meter and screen ambient.
- **Effect settings** (right): colors and palettes, speed, brightness, size, amount and direction. **React to your PC** makes *any* effect respond to temperature, CPU/GPU load, fan speed or music by tinting toward a color, getting brighter, speeding up or shifting hue.
- **Sync all devices** runs one effect flowing across everything. Turn it off to give each zone its own effect.
- **Profiles** save and load complete lighting setups.
- **Describe an effect**: type what you want and press Enter (see AI below).
- **Settings › Lighting & RGB devices**: lights off when locked or idle, night mode with dimming hours, match the fan preference, frame rate, LED counts per ARGB header, and the connection switches.

## Fans and custom curves

The **Fans** page lists every controllable fan. Each can be **Automatic** (the optimizer), **Custom curve**, **Fixed speed** or **Leave to BIOS**. For a custom curve, drag the points, double-click to add one and right-click to remove one, and choose which CPU/GPU it follows. The live operating point is shown on the graph. Safety limits always apply.

## Local AI

The **AI** page has two parts:

- **Thermal model** (on by default): learns, for each CPU/GPU, the steady temperature at every combination of load and fan speed. Once it knows, automatic mode jumps straight to the quietest fan speed that holds your target instead of hunting. When a load level has only been seen at one fan speed, it briefly tries a slightly different speed to learn what the fans do. That is the fan calibration, and it only happens far from any temperature limit. The page shows how much it has learned plus insights such as how many degrees extra fan speed buys. The model is a small file in `%AppData%\FanPilot`.
- **Effect assistant:** without a download, a built-in phrase parser handles requests like "fast purple comet" or "fire that gets brighter with CPU load". Download the optional model (Microsoft Phi-4-mini, MIT license, about 3.4 GB) and you can describe anything. It runs locally on your GPU through DirectML (or the CPU), and nothing you type leaves your PC.

## Safety

- At the critical temperature (CPU 90 °C, GPU 86 °C) fans go to 100% instantly.
- If temperatures can't be read, if FanPilot exits, crashes, is updated or uninstalled, or when Windows goes to sleep, every fan is handed back to BIOS / GPU-driver control.
- Pumps are never calibrated and never run below 50% in automatic mode.
- During calibration CPU fans never drop below 10%, and calibration aborts if anything gets warm.

## Troubleshooting

- **"No controllable fans"**: this edition only controls GPU fans and USB fan hubs. Motherboard fan headers follow your BIOS fan curve (set it in the BIOS).
- **RGB device not showing**: for MSI boards turn on *Settings › MSI Mystic Light* and close MSI Center. For anything else install [OpenRGB](https://openrgb.org), start its SDK server (SDK Server tab › Start Server) and keep it running; FanPilot connects automatically. Only one program should control a device at a time.
- **A fan "ignores speed control"** — its header is probably in the wrong mode in BIOS (PWM vs DC for 3-pin fans). Change it in BIOS and re-calibrate. Until then FanPilot leaves that fan to the BIOS.
- **Fan speeds jump around or settings don't stick** — close other fan software (Armoury Crate, iCUE, MSI Center/Afterburner fan curves, FanControl, SpeedFan…). Only one program should control fans.
- **Logs and settings** — `%AppData%\FanPilot\` (`settings.xml`, `FanPilot.log`).

## Uninstall

*Settings → Apps → FanPilot → Uninstall.* The uninstaller stops FanPilot cleanly (fans go back to BIOS control) and removes the startup entry. Your settings and calibration data stay in `%AppData%\FanPilot` in case you reinstall; delete that folder to remove them too.

## Project layout

```
build.bat                 builds the app + MSI
installer/                WiX v5 MSI project: Package.wxs (startup task, clean upgrade/uninstall), artwork, license
.github/workflows/        cloud build alternative
FanPilot.csproj           .NET 8 WinForms, single-file self-contained exe
app.manifest              requests administrator, per-monitor DPI
src/Program.cs            entry point, single instance, installer hooks (--register-startup, --exit)
src/TrayApp.cs            tray icon, menu, notifications, sleep/resume handling
src/DashboardForm.cs      dashboard window with sidebar pages
src/UI/                   custom-drawn dark UI: theme, controls, Overview cards, Lighting / Fans / AI / Settings pages
src/Engine.cs             background loop, safety, calibration, throttle detection, curves, AI tuning
src/FanOptimizer.cs       the silence/performance optimization logic
src/HardwareMonitor.cs    LibreHardwareMonitor wrapper (sensors, fan channels; PawnIO when installed)
src/SystemCounters.cs     Windows performance-counter fallbacks for CPU clock / temperature
src/Updater.cs            automatic updates from GitHub releases (SHA-256 verified, silent MSI upgrade)
src/Lighting/             effects (40), render engine, audio + screen input, backends (MSI, OpenRGB, Dynamic Lighting)
src/Ai/                   self-learning thermal model and the local effect assistant
src/Settings.cs           settings + logging
src/Localization/         L.T / L.F translation lookup; lang/<code>.json holds one file per language (English text → translation)
tools/check_translations.py  checks that every language file has every text the code uses
src/StartupManager.cs     start-with-Windows via Task Scheduler
```
