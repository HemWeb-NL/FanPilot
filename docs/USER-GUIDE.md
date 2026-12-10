# FanPilot user guide

FanPilot keeps your PC cool and quiet. It reads every CPU and GPU, chooses fan speeds for you, and controls your RGB lighting. It runs in the system tray and starts with Windows.

- [Installing and updating](#installing-and-updating)
- [The tray icon](#the-tray-icon)
- [Overview](#overview)
- [Fans](#fans)
- [Lighting](#lighting)
- [AI](#ai)
- [Settings](#settings)
- [Which fans can FanPilot control?](#which-fans-can-fanpilot-control)
- [Troubleshooting](#troubleshooting)

---

## Installing and updating

1. Download `FanPilot-x.y.z.msi` from the [latest release](https://github.com/HemWeb-NL/FanPilot/releases/latest).
2. Double-click it and follow the installer. Windows asks once for administrator rights, because FanPilot needs them to read sensors and set fan speeds.
3. FanPilot starts, opens its dashboard, and from then on starts with Windows (quietly, in the tray, without a UAC prompt).

**Updates install themselves.** FanPilot checks GitHub for a new release two minutes after it starts and then every six hours. A new version is downloaded, checked against its published SHA-256 checksum, and installed silently. Your fans go back to BIOS control for a few seconds while that happens, then the new version starts in the tray. Your settings, curves and learned thermal model are kept.

To check right away, right-click the tray icon and choose **Check for updates**. To get a notification instead of an automatic install, turn off **Install updates automatically** under [Settings](#settings).

To uninstall, use *Settings → Apps → Installed apps → FanPilot → Uninstall*. Every fan goes back to BIOS control.

## The tray icon

FanPilot lives in the notification area next to the clock. Click **^** if you don't see it. To keep it visible, drag it onto the taskbar.

- **Left-click** opens the dashboard.
- **Right-click** opens the quick menu:
  - live temperatures for each CPU and GPU;
  - **Silent / Balanced / Performance**;
  - **Automatic optimization / Full speed / BIOS control**;
  - fan calibration, *Start with Windows*, and the temperature-in-icon option;
  - **Check for updates**;
  - **Exit**, which hands every fan back to the BIOS.

When **Show temperature in the tray icon** is on, the icon shows your hottest temperature as a number.

## Overview

![Overview page](images/overview.png)

The home page shows what your PC is doing right now.

| Area | What it shows |
|---|---|
| **CPU / GPU cards** | Temperature gauge, clock speed, load and power. With more than one CPU or GPU, tabs at the top right switch between them; each tab shows that chip's temperature. **iGPU** is the graphics built into the processor. |
| **Last 5 minutes** | CPU and GPU temperature plus the average fan speed, so you can see how the fans respond to load. |
| **Fan optimization** | The silence ↔ performance slider and the three presets. Below it are the temperatures FanPilot aims for and the idle fan speed for the current setting. |
| **Fans** | Every fan with its speed in RPM, its current duty (%) and what drives it. Use the menu on the right of a fan to change that. |
| **Mode** (top right) | **Automatic** lets FanPilot optimize. **Full speed** runs every fan at 100%. **BIOS control** hands all fans back to the motherboard and graphics driver. |

**Silent, Balanced or Performance?**

- **Silent** lets the hardware run warmer (still well within limits) and keeps the fans as slow as possible. The fans ramp up gently and come down slowly, so they don't "hunt" up and down.
- **Performance** keeps the chips cooler, so they boost longer under load, at the cost of more noise.
- **Balanced** is in between. Any position on the slider works, not just the three presets.

**Calibrate fans** (bottom right) measures each fan once: the lowest speed at which it keeps spinning, and the point where more power stops adding airflow. It takes a minute or two, with the fans briefly at full speed. Calibrated fans run quieter, because FanPilot never wastes power above that point.

## Fans

![Fans page](images/fans.png)

Pick a fan on the left, then choose how it is driven:

- **Automatic (optimizer):** FanPilot picks the speed from the temperatures and your silence/performance preference. You choose which chip the fan cools: CPU, GPU, a specific CPU or GPU, or *all devices* (it follows whichever is hottest).
- **Custom curve:** you draw the temperature → speed curve yourself. Drag the points; the live dot shows where the fan is right now.
- **Fixed speed:** always the same percentage.
- **Leave to BIOS:** FanPilot doesn't touch this fan.

Safety comes first in every mode: if a chip reaches its critical temperature (see [Settings](#settings)), every controlled fan goes to 100% immediately.

## Lighting

![Lighting page](images/lighting.png)

FanPilot drives RGB lighting through three kinds of connection. Each one is optional:

- **Windows Dynamic Lighting:** keyboards, mice and other devices that support it.
- **OpenRGB:** almost any RGB device. Start [OpenRGB](https://openrgb.org) with its SDK server turned on, and FanPilot connects to it automatically.
- **MSI Mystic Light:** the RGB headers on MSI motherboards. Turn it on in [Settings](#settings) first.

How to use the page:

1. **Devices** lists everything FanPilot found. Click a device or zone to give it its own effect, or leave **Sync all devices** on to run one effect across all of them as a single strip.
2. **Effects** has 40 effects in seven groups:
   - **Basic:** Off, Static, Gradient, Breathing, Pulse, Heartbeat, Strobe, Color Cycle
   - **Animated:** Rainbow Wave, Gradient Flow, Wave, Comet, Meteor Shower, Marquee, Scanner, Color Wipe, Dual Wave, Plasma
   - **Nature:** Fire, Candle, Lava Lamp, Ocean, Aurora, Rain, Thunderstorm, Starry Night, Sunset
   - **Party:** Sparkle, Confetti, Police Lights, Digital Rain, Galaxy
   - **Audio:** Audio Spectrum, Beat Pulse, VU Meter (these react to whatever is playing)
   - **Screen:** Screen Ambient (matches the colors at the edges of your screen)
   - **Reactive:** Temperature, CPU Load Meter, GPU Load Meter, Fan Spin
3. In the **Effect** editor you can change the colors, speed, brightness, size, density and direction.
4. **React to your PC** makes any effect respond to a temperature, a load, fan speed or music. It can tint toward a color, change brightness, change speed or shift the hue between two values you set. For example, a calm blue wave that turns red as the GPU heats up.
5. **Live preview** shows the result before it reaches your devices. **Profiles ▾** saves and loads complete setups. **Master brightness** and **Lighting on** apply to everything.
6. **Describe an effect** turns plain text into an effect, for example *"slow purple breathing that turns orange when the CPU is busy"*. See [AI](#ai).

## AI

![AI page](images/ai.png)

Both AI features run entirely on your PC. Nothing is uploaded.

**Thermal model.** FanPilot learns how your PC heats up: for every combination of load and fan speed, it records the temperature each chip settles at. Once it knows enough, automatic mode goes straight to the quietest fan speed that still holds the target, instead of slowly searching for it. Now and then it briefly tries a slightly different speed to learn more, but never close to a critical temperature.

- The progress bars show how much it has learned per chip. It fills up by itself during normal use.
- **Let the learned model tune the fans** switches the feature on or off.
- **Forget what it learned** starts over. Use this after changing coolers, fans or thermal paste.

**Effect assistant.** It powers *Describe an effect* on the Lighting page.

- Without the optional model, it understands simple requests built from colors, effect names and speeds.
- **Download model (3.4 GB)** adds Microsoft Phi-4-mini (MIT license), which understands free-form descriptions. It runs on your graphics card when possible, otherwise on the CPU.
- **Remove model** deletes the download.

## Settings

![Settings page](images/settings.png)

**General**

- **Language:** FanPilot is available in 20 languages. *System default* follows your Windows display language (English if FanPilot doesn't have it yet); pick any other language from the list and the window and tray menu switch right away.
- **Start with Windows:** starts FanPilot in the tray when you sign in.
- **Show temperature in the tray icon** and **Notify about thermal throttling** (you get a notification when a chip slows down because it is too hot).
- **Sensor update interval:** how often temperatures are read. Shorter intervals react faster; longer ones use a tiny bit less CPU.

**Safety limits**

- **CPU and GPU critical temperature:** at these temperatures every controlled fan goes to 100% straight away.

**Hardware access**

- **Use the PawnIO driver when installed:** needed for the CPU temperature and the motherboard fan headers. See below.

**Updates**

- **Check for updates automatically** and **Install updates automatically**. See [Installing and updating](#installing-and-updating).

**Lighting**

- **Automation:** lights off when the PC is locked or idle, a night mode with its own schedule and brightness, matching the brightness to your fan preference, and the animation frame rate.
- **Connections:** MSI Mystic Light (with the LED count of each ARGB header), the OpenRGB server address and Windows Dynamic Lighting.

## Which fans can FanPilot control?

| Fan | Needs | Without it |
|---|---|---|
| Graphics card fans | Nothing extra (the graphics driver) | — |
| USB fan hubs / controllers | Nothing extra | — |
| CPU fan, pump and case fans on the motherboard | The free [PawnIO](https://pawnio.eu) driver | They follow your BIOS fan curve |
| CPU temperature | PawnIO | A motherboard sensor near the CPU, if the board has one; otherwise "—" |

FanPilot never installs a kernel driver itself. PawnIO is a signed, open-source driver that other fan tools also use. If it is already on your PC (FanControl and LibreHardwareMonitor install it), FanPilot uses it automatically. To install it separately, get it from [pawnio.eu](https://pawnio.eu). You can turn this off under **Settings → Hardware access**.

## Troubleshooting

- **A fan doesn't appear.** Is it on a motherboard header? See the table above. Is it plugged into a header that reports no speed, such as a splitter's secondary lead? Those fans still follow their header, but FanPilot can't see them.
- **The CPU temperature shows "—".** PawnIO isn't installed, or it is switched off in Settings, and the motherboard has no sensor that Windows exposes.
- **The fans pulse up and down.** Run **Calibrate fans** once, or move the slider toward *Silent*.
- **The MSI lighting stays off or flickers.** Close MSI Center / Mystic Light first, because only one program can drive the board's RGB at a time.
- **OpenRGB devices are missing.** Start OpenRGB, enable *SDK Server* (port 6742), then reopen the Lighting page.
- **Logs** are in `%AppData%\FanPilot\FanPilot.log`. Please attach them when you report a problem on [GitHub Issues](https://github.com/HemWeb-NL/FanPilot/issues).
