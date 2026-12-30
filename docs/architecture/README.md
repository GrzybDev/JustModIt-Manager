# Architecture

JustModIt Manager finds the games a player installed through stores and launchers, installs and updates what a
JustModIt site offers for them, and can undo every change, even offline. The repository builds two apps on it: the
generic JustModIt Manager and Menadżer Spolszczeń for [Baza Spolszczeń](https://bazaspolszczen.pl). Both run on Windows
and Linux.

Three requirements shape most of the design:

1. Never hang. Nothing blocking runs on a UI thread.
2. Stay light in the tray. The app runs all the time, so its idle memory matters most.
3. Never damage a game. Every change to game files is journaled and reversible.

## Overview

```mermaid
flowchart LR
    Launcher["Launcher<br/>shortcut, app link"] -- Activate --> Agent
    subgraph Agent["Agent (tray)"]
        Detection["Game detection"] --> State["State"]
        Catalogue["Catalogue"] --> State
        State <--> Jobs["Jobs"]
    end
    Agent <-- pipe --> Window["Window<br/>(on demand)"]
    Jobs --> Games[("Game folders")]
    Jobs -- "files to make" --> Runner["Step runner<br/>(sandboxed)"]
    Window -- "package creator" --> Runner
    Catalogue --> Site(("Site API"))
```

The agent runs in the background, in the tray where the desktop has one, and does all the work. The window is a
separate process, started when needed; it renders the agent's state and sends commands back. A launcher only passes its
request on to the agent and exits, or on Linux becomes the window. The step runner is a program of its own without any
rights, which runs the modules of packages that make files on the player's computer.

| Page | Covers |
|---|---|
| [Processes](processes.md) | the agent, the window and the launcher, how they talk, and how they run on Linux |
| [Game detection](game-detection.md) | finding games in Steam, GOG and the Epic Games Store |
| [Catalogue and downloads](catalogue-and-downloads.md) | reading the site, matching games, choosing files, counted downloads |
| [Installs](installs.md) | packages, the install engine, jobs and automation |
| [Custom steps](custom-steps.md) | files made on the player's computer: the sandbox, the modules and films with subtitles |
| [Package creator](package-creator.md) | building packages from a folder of changed files |
| [UI](ui.md) | the window, its screens and its texts |
| [Apps](apps.md) | how an app is put together, and what it sends where |

## Projects

| Project | Role |
|---|---|
| `Core` | the engine: detection, catalogue, packages, installs, jobs, settings. No UI, no user-facing text |
| `Platform.Windows` | Windows implementations of Core's interfaces |
| `Platform.Linux` | Linux implementations of Core's interfaces: processes and open files from `/proc`, the agent's systemd unit, the desktop entry, the tray and notifications over D-Bus, AVIF decoding, the step runner's sandbox |
| `Protocol` | messages and views shared by the agent and the window |
| `Agent` | tray, notifications, updates, the pipe server |
| `Ui` | the Avalonia window |
| `Creator` | the package creator |
| `Localization` | texts and formatting |
| `StepRunner` | the step runner, which holds Wasmtime |
| `Host` | shared startup; composes the platform project of the system it runs on |
| `JustModIt.Manager`, `MenadzerSpolszczen` | the two apps |

`Core` depends on nothing but .NET. Only `Host` references the platform projects: `Agent` and `Ui` reach the system
through Core's interfaces. No app references `StepRunner`: its published program lies beside theirs. The window never
changes a game: that goes through the agent, and only the package creator does work of its own in the window's process.
Everything must stay compatible with NativeAOT and trimming.

## Terms

- **Game**: an installed game, keyed by store and id (`steam:1000`).
- **Project**: what a team publishes for a game, such as a translation.
- **Release**: a version of a project, with base files and optional add-ons.
- **Package**: a release file as the app installs it, a `.zip` or a [manifest package](../package-format.md).
- **Install**: one project installed in one game, with its backups and journal.
- **Custom step**: a step of a package that makes files on the player's computer, one `custom` operation for each file
  or set of files.
