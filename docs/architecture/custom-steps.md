# Custom steps

A package's custom step makes files on the player's computer from the player's own copy of the game, such as a film with
subtitles or a font with more letters. A WebAssembly module does the work in a sandbox: FFmpeg, which the app offers, or
a module that the package's author brings. The [package format](../package-format.md#custom-steps) describes what the
manifest holds and what a module sees. This page tells how the app runs it.

## Before the game changes

```mermaid
flowchart LR
    Check["Check the package<br/>against the game"] -->|files to make| Make["Make them<br/>in the sandbox"]
    Make --> Keep["Compare each with the<br/>manifest's hash and keep it"]
    Keep --> Check
    Check -->|nothing to make| Install["Install: copy them in<br/>like the package's files"]
```

- The engine never runs a module. Its check plays the whole package and, once nothing else stands in the way, names the
  files that are still to be made (`StepsPendingException`). The job makes them (`InstallSteps`) and has the install
  checked from the start again, since the game may have been played or updated meanwhile.
- A cancel, a crash or a power cut while files are made therefore leaves nothing to undo, an update keeps the installed
  release until the new files are there, and the journal, the backups and the uninstall treat a made file like a copied
  one.
- A step reads copies of the game's files as the package leaves them at that point, so what an earlier copy, patch or
  step gives is put together outside the game.
- The player's jobs make files for one game at a time and so do automatic ones, which run at the lowest priority with
  half as many runs side by side.
- A failed step of the base ends the job, and one of an add-on leaves the add-on out. `StepFailure` tells what another
  try may get past, such as too little memory, from what would end the same, which the automation does not repeat on the
  same build of the game.

`StepResults` keeps the finished files in the cache (`steps/results`), each named after its SHA-256, so an update, a
repair, a test install or another store's copy of the game takes a film that did not change from there. Before a
replacement the files that the cache lost are copied back from the game, so putting the previous release back never
depends on a module. Files that an install lists stay, others go a week after their last use, and above 5 GiB the
longest unused go first. A file that starts like a program never gets in.

## The step runner

Modules run in `steprunner`, an executable of its own with Wasmtime linked in, so neither the agent nor the window loads
Wasmtime. `ModuleRunner` starts it for one call with a line of JSON and files that are already open, never paths. The
runner compiles each module once, runs everything the call holds side by side and reports in lines of JSON. It serves
WASI itself (`Wasi.cs`, `StepFiles.cs`): what a module sees decides the bytes it gives, so it must not change with
Wasmtime's version.

Two layers hold a module: WebAssembly, and the system's sandbox around the process, in case code breaks out of the
first.

| System | Sandbox |
|---|---|
| Windows | an AppContainer without capabilities, in a job object that allows one process and limits its memory (`AppContainerSandbox`) |
| Linux | Landlock and a seccomp filter with a limit on memory, set by the small C program `stepguard`, which then becomes the runner (`LandlockSandbox`) |

A Linux kernel without Landlock (before 5.13, or with it switched off) cannot run custom steps. The app then refuses
packages with them, before the download where the site
[says which those are](../site-integration.md#files-made-on-the-players-computer) and after it otherwise.

The app trusts nothing the runner says. It compares every result with the manifest's hash, looks at the lengths of the
runner's files and at its processor time once a second, and ends the process past a limit; the operations that did not
cause it start again in a new one. The runner ends when its input does, so it goes with the app.

## Modules

- The app's own modules are listed in `ModuleCatalogue` by version and hash. The FFmpeg module is built from
  `modules/ffmpeg/` and lies in this repository's release `modules` ([releasing](../releasing.md#the-ffmpeg-module)).
  The agent downloads it when it is first needed (`ModuleSource`), checks its hash at every use and keeps it in
  `steps/modules`. The window asks the agent for it (`PrepareModule`).
- A module that a package brings is unpacked for the job and not kept.

## Films in pieces

A module has one thread, so the package creator cuts a film into pieces of 10 s that are made side by side, or 10.01 s
for 23.976, 29.97 and 59.94 frames a second, which is a whole number of frames for every usual rate. Each piece jumps to
a second before its start, takes the frames between its start and its end by the film's own times, so none is lost or
taken twice and a subtitle that spans a cut looks the same on both sides, and moves them to zero. A second run joins the
pieces, each at its exact place, and copies the sound and the other tracks from the original. The result keeps the
film's format and codec.

Formats that lose frames when they are cut (MPEG, FLV), another sound track and the author's own arguments take one run.
The app that installs the package knows nothing of films: it runs the arguments the manifest names.

## In the package creator

- `StepMaker` makes the files for the pages of steps and for builds. The project's `builds.json` remembers what each was
  made from, so nothing is made twice, and the files go into the same `StepResults`, so a test install finds them ready.
- An author's own module runs twice and has to give the same bytes, the second time within the limits players get.
- Subtitles that need a font the author's folder lacks or that are in another encoding are refused, since FFmpeg leaves
  those out and still ends well. The subtitles of every film are drawn over an empty picture before the first film is
  made, so a mistake in the last one costs no time.
- A film with fewer frames than its original is refused.
- Only `Creator/Films/` and the step's page know what a film is: reading one (`FilmFacts`), finding the subtitles or the
  recording of each film by its name (`FilmMatch`), FFmpeg's arguments (`FilmArguments`) and the check of subtitles
  (`SubtitleCheck`).

Code: `Core/CustomSteps/`, `Core/Installation/InstallSimulation.Custom.cs`, `src/JustModIt.Manager.StepRunner/`,
`Platform.Windows/AppContainerSandbox.cs`, `Platform.Linux/LandlockSandbox.cs`, `native/stepguard/`, `Creator/Steps/`,
`Creator/Films/`, `modules/ffmpeg/`.
