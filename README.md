# IgnitionMergePR

This is my personal fork of [Ignition](https://github.com/zro-zro-zro-zro/Ignition), where I keep my changes and test things.

My changes add a PR tab that follows the repository selected in setup or settings, including custom forks, with repository-specific merge history and backups.

The original launcher is made by zro. See the [original project](https://github.com/zro-zro-zro-zro/Ignition) for its releases and documentation.

---

<div align="center">

<img src="mark.png" width="96" alt="Ignition logo">

# Ignition

**A launcher for [larp][larp] and [Darner][darner], which run the Xbox Series build of GTA VI on Windows.**

[![Windows 10/11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4)](#getting-started)
[![License: MIT](https://img.shields.io/badge/license-MIT-555555)](LICENSE)
[![Unofficial](https://img.shields.io/badge/status-unofficial%20fan%20project-555555)](#disclaimer)

**[Download the latest release][releases]**

</div>

![Ignition's Play page](docs/play.png)

Ignition installs larp (or Darner) for you, keeps it up to date, and gives you one window for
everything around the game: settings, mods, ReShade, saves and crash help. You still need your own
copy of the game.

## What it does

- **Installs and updates larp.** Pick a build (CNF, LarpCity, DelusionFix or dilih), use a zip you
  already have, or point it at any larp fork. Darner works too.
- **Settings in one place.** Resolution, upscaler, frame generation, frame rate, controls, sound
  output and which graphics card to use, with a line on what each one does. Tabs jump to each
  group, and every section folds away.
- **Controls.** Change your keys and mouse in the launcher. For dilih, the list shows dilih's own
  actions, sorted by situation (on foot, driving, aiming and more).
- **Mods.** Browse and install mods in one click, like Kerosene, the Modmee character editor and
  NVIDIA Streamline. They load through [VISE][vise], which Ignition installs and updates for you.
  One switch turns them all off.
- **ReShade.** Installed and set up in one click, with a few ready-made looks.
- **Saves.** Back up, restore, export, import and rename saves, or bring them over from another
  launcher. Each save shows its mission, progress and a picture of the mission (by
  [ZeroNuxi](https://github.com/ZeroNuxi)).
- **Crash help.** Type in the code the game closed with and get what it means and how to fix it.
- **Your look.** Four designs, seven color sets and nine languages.
- **Discord status** and your play time.
- **Changelog.** What changed in each version, right in the launcher.

<table>
  <tr>
    <td><img src="docs/mods.png" alt="The mod browser"></td>
    <td><img src="docs/reshade.png" alt="ReShade"></td>
  </tr>
  <tr>
    <td align="center"><sub>Mods</sub></td>
    <td align="center"><sub>ReShade</sub></td>
  </tr>
  <tr>
    <td><img src="docs/saves.png" alt="The Saves tab"></td>
    <td><img src="docs/settings.png" alt="Settings"></td>
  </tr>
  <tr>
    <td align="center"><sub>Saves</sub></td>
    <td align="center"><sub>Settings</sub></td>
  </tr>
</table>

<details>
<summary>The four designs</summary>

| | |
|---|---|
| ![Classic](docs/design-classic.png) | ![Showcase](docs/design-showcase.png) |
| <p align="center"><sub>Classic</sub></p> | <p align="center"><sub>Showcase</sub></p> |
| ![Dashboard](docs/design-dashboard.png) | ![Library](docs/design-library.png) |
| <p align="center"><sub>Dashboard</sub></p> | <p align="center"><sub>Library</sub></p> |

</details>

## Getting started

1. Download the zip from the [latest release][releases], put `Ignition.exe` from it in an empty folder
   and run it.
2. Pick what to install: a larp build, Darner, or a fork of your own. If a larp zip or folder is
   already next to `Ignition.exe`, Ignition offers to use that.
3. Click **Choose a folder** and pick your game folder (the one with `game_scarlett_master.exe`).
   Then press **Play**.

You need Windows 10 or 11 (64-bit) and your own copy of the game. larp wants an NVIDIA card (there's
a test build for AMD, which Ignition picks for you). Darner needs an NVIDIA RTX card.

Ignition checks GitHub for new versions of itself and of larp or Darner when it starts, and asks
before installing anything. Your saves are backed up before every larp update.

## Help

Ignition only starts the game. If GTA VI crashes or runs badly, try the **Crash** tab first, then
ask on [larp's GitHub][larp] or [Fluxer server][fluxer]. **Copy bug report** on the Log page puts
everything people will ask for on your clipboard.

<details>
<summary>Shaders compile again every time</summary>

larp saves its shaders when the game closes. Close it with its own close button, Alt+F4 or **Stop**,
not Task Manager. A driver or larp update needs one full compile again.
</details>

<details>
<summary>The game breaks with ReShade or a mod</summary>

Untick **Mods on (VISE)** on the Mods tab (it turns ReShade off too), or tick **Start the game
without any mods** in Settings, and try again.
</details>

## For mod authors

The mod list is [`mods.json`](mods.json). [MODS.md](MODS.md) explains how to add a mod.

## Building

You need the [.NET SDK](https://dotnet.microsoft.com/download) 6 or later. The exe runs on .NET
Framework 4.8, which Windows already has.

```powershell
powershell -ExecutionPolicy Bypass -File launcher\build.ps1
```

## Credits

- [larp][larp], the fork of [VIctory][victory] that runs the game, and [Darner][darner], by their authors.
- [VISE][vise], the mod loader, by [Letilav](https://github.com/letilav0).
- [ReShade][reshade] by crosire, and the effect packages it lists, by their authors.
- The mods in the mod browser, by their authors: each one links to its own repository.
- The save manager's mission names, progress and mission pictures, by [ZeroNuxi](https://github.com/ZeroNuxi).
- Ignition is made by zro.

## Disclaimer

Ignition is an unofficial fan project. It isn't affiliated with or endorsed by Rockstar Games,
Take-Two Interactive, Microsoft, or the makers of larp, Darner, VISE or ReShade. Grand Theft Auto and
its names, logos and artwork belong to their owners and are only used to identify the game. The game
is not included.

## License

Ignition's own code is under the [MIT License](LICENSE). That doesn't cover the GTA VI artwork in
`art\` and `docs\` (Rockstar Games / Take-Two Interactive), the game, fonts, or the software Ignition
installs or starts, which have their own licenses.

[larp]: https://github.com/gamingwithhomie/larp
[darner]: https://github.com/tyr0nsur/Darner
[victory]: https://github.com/Marvisak/VIctory
[vise]: https://github.com/letilav0/VISE
[reshade]: https://reshade.me
[fluxer]: https://fluxer.gg/AIsq2bg7
[releases]: https://github.com/zro-zro-zro-zro/Ignition/releases/latest
