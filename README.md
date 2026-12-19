<p align="center">
  <img src="src/LumiRGB/Assets/logo.jpg" width="96" alt="LumiRGB logo" />
</p>

<h1 align="center">LumiRGB</h1>

<p align="center">
  A lightweight, native RGB lighting controller for Windows — built to replace Gigabyte's Dynamic Lighting (GCC).
</p>

<p align="center">
  <img alt="Platform" src="https://img.shields.io/badge/platform-Windows-0078D6">
  <img alt=".NET" src="https://img.shields.io/badge/.NET-8-512BD4">
  <img alt="Dependencies" src="https://img.shields.io/badge/OpenRGB-none-brightgreen">
</p>

---

GCC's Dynamic Lighting is heavy, fragile, and drags in a pile of bundled software to do one job.
LumiRGB does that one job natively: it talks **directly to your hardware** over USB HID and NVAPI,
with **no OpenRGB dependency** and nothing bundled beyond the .NET runtime.

## Features

- **One unified Lights page** — a single mode at a time: **Off**, **Static**, or **Effects**.
- **Effects engine** — Rainbow, Rainbow Wave, Color Cycle, Breathing, Spectrum Sweep, Twinkle and
  Marquee, each with adjustable speed.
- **Static color** — HSL sliders, hex input, or one-tap presets, applied across all devices.
- **All devices together** — motherboard and GPU are driven by the same mode; every LED zone each
  device exposes is addressed (per-zone effects like Rainbow Wave and Marquee included).
- **Remembers your setup** — optionally restores the last effect on startup.
- **Minimizes to the tray** — the window steps aside while the lights keep running.
- **Modern dark UI** — follows Windows 11 dark mode.

## Supported hardware

| Device | How it is driven |
| --- | --- |
| Gigabyte motherboards with the IT5701 / IT5702 RGB controller (USB VID `048D`, PID `5702`) | Direct USB HID (64-byte feature reports) |
| NVIDIA GPUs | NVAPI |

Developed and tested on a Gigabyte B650 EAGLE AX + RTX 5070 system. The backend interface
(`IRgbBackend`) is intentionally small, so more devices can be added.

## Requirements

- Windows 10 or 11 (designed for, and tested on, Windows 11)
- The [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) to run a published
  build — or the .NET 8 SDK to build from source.

## Building from source

```powershell
git clone https://github.com/Robertas81/LumiRGB.git
cd LumiRGB
dotnet build src/LumiRGB/LumiRGB.csproj -c Release
```

The app is produced at `src\LumiRGB\bin\Release\net8.0-windows\LumiRGB.exe`.

For a trimmed, self-contained publish:

```powershell
dotnet publish src/LumiRGB/LumiRGB.csproj -c Release
```

## Using it

1. Launch `LumiRGB.exe`. Detected devices appear on the **Lights** page — use the refresh button to
   rescan.
2. Pick a mode: **Off**, **Static**, or **Effects**.
3. **Static** — choose a color with the sliders, hex box, or presets, then apply.
4. **Effects** — pick an effect, set the speed, and press play.
5. The minimize button parks the app in the system tray. Double-click the tray icon to restore it,
   or right-click it for **Open LumiRGB** / **Exit**.

> Tip: if you previously used GCC or OpenRGB, close them first — they may hold the lighting
> controller for themselves.

## Project layout

```
LumiRGB/
├── LumiRGB.sln
├── src/LumiRGB/            main WPF application
│   ├── Assets/             app icon + logo
│   ├── Controls/           custom controls (gradient slider)
│   ├── Core/               device backends (NVAPI, Gigabyte HID, composite, mock)
│   ├── Models/             shared data models
│   ├── Services/           effect engine, settings, DWM helpers
│   ├── Themes/             dark theme resources
│   ├── ViewModels/         MVVM view models (CommunityToolkit.Mvvm)
│   └── Views/              pages (Lights, Settings)
└── tools/GbHidProbe/       diagnostic CLI for the Gigabyte IT5701 HID protocol
```

## tools/GbHidProbe

A small command-line probe for the Gigabyte IT5701/IT5702 USB RGB controller, used during
development to reverse-engineer and validate the HID protocol (`info`, `scan`, `sweep`, `set`,
`mode`, `raw`). It is not required to run LumiRGB.

## Tech stack

C# · .NET 8 · WPF · ModernWpfUI · CommunityToolkit.Mvvm · NVAPI · raw USB HID