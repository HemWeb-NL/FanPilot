# FanPilot

A Windows system-tray app that monitors your fans (RPM and speed %), CPU and GPU temperature, clock speed and load, and automatically optimizes fan speeds toward the balance you choose: **Silence ↔ Performance**. It installs with a regular setup wizard and starts automatically with Windows.

Sensor reading and fan control use [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0).

---

## Build the MSI installer (one time, a few minutes)

**Option A — on your PC** (only one tool needed)

1. Install the .NET 8 SDK: open a terminal and run `winget install Microsoft.DotNet.SDK.8`
2. Open a **new** terminal window, unzip this folder, and double-click **`build.bat`**.
3. You get:
   - **`dist\FanPilot-1.1.0.msi`** — the Windows Installer package
   - `publish\FanPilot.exe` — a portable single-file version (no install needed)

The MSI is built with the [WiX Toolset](https://wixtoolset.org) v5, which `build.bat` downloads automatically through NuGet. Nothing else to install.

**Option B — in the cloud (nothing to install)**
Push this folder to a GitHub repository. The included workflow (`.github/workflows/build.yml`) builds both files; download **FanPilot-MSI** from the run's *Artifacts*.

## Install

Double-click `FanPilot-1.1.0.msi` (or deploy it silently with `msiexec /i FanPilot-1.1.0.msi /qn`). It:

- installs FanPilot to `C:\Program Files\FanPilot` and adds it to the Start menu and *Settings → Apps*;
- **sets FanPilot to start automatically with Windows**. It launches about 10 seconds after you sign in, with admin rights and no UAC prompt, and sits in the system tray. To skip autostart in a silent install: `msiexec /i FanPilot-1.1.0.msi AUTOSTART=0`;
- offers to launch FanPilot when setup finishes.

On first launch, if the **PawnIO driver** is missing FanPilot offers to install it with one click (it downloads the official signed installer, runs it, and restarts itself). PawnIO ([pawnio.eu](https://pawnio.eu/)) is needed to control motherboard fan headers (CPU and case fans); GPU fans and all temperatures work without it.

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

## Safety

- At the critical temperature (CPU 90 °C, GPU 86 °C) fans go to 100% instantly.
- If temperatures can't be read, if FanPilot exits, crashes, is updated or uninstalled, or when Windows goes to sleep, every fan is handed back to BIOS / GPU-driver control.
- Pumps are never calibrated and never run below 50% in automatic mode.
- During calibration CPU fans never drop below 10%, and calibration aborts if anything gets warm.

## Troubleshooting

- **"No controllable fans"** — install PawnIO and restart FanPilot. Some boards (and most laptops) don't expose fan control to software; FanPilot then works as a monitor.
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
src/DashboardForm.cs      dashboard window
src/UI/                   custom-drawn dark UI: theme, cards, gauges, slider, chart, fan list, dialogs
src/Engine.cs             background loop, safety, calibration, throttle detection
src/FanOptimizer.cs       the silence/performance optimization logic
src/HardwareMonitor.cs    LibreHardwareMonitor wrapper (sensors, fan channels)
src/Settings.cs           settings + logging
src/StartupManager.cs     start-with-Windows via Task Scheduler
```
