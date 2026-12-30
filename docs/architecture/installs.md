# Installs

## Packages

A package is a `.zip` laid out like the game, or a manifest package with ordered copy, patch (xdelta3), rename, delete
and custom operations. The [package format](../package-format.md) describes it. Every archive is validated before
anything happens: no paths outside the game, no links, size limits.

A package is opened for a game (`PackageReader.OpenAsync`), so where its folders lie on that game and which operations
run on its store are settled there, and everything after that reads game paths. A plain `.zip` gets its folder rules
from the site. A patch with several alternatives is chosen while the package is checked against the game, by what the
file holds at that point, and the install runs the chosen patch (`InstallPlan.Steps`).

## The install engine

```mermaid
flowchart LR
    Check["Check the whole package<br/>against the game"] -->|problems| Stop["Refuse; nothing changed"]
    Check <-->|files to make| Make["Make them in the sandbox"]
    Check --> Journal["Open a journal"]
    Journal --> Step["For each file: back up the original,<br/>write a staging file, rename it in"]
    Step --> Commit["Write the install record"]
    Step -->|failure or crash| Undo["Roll back in reverse"]
```

- Before changing anything, the engine replays the package over the game in memory and reports every problem at once:
  missing files, locked files, a running game, too little space.
- Files that [custom steps](custom-steps.md) make are made after that check, outside the game, and the check then runs
  again.
- Originals go to a backup folder (by default a hidden folder in the game, so a move is instant). New content is written
  next to the target and renamed in.
- Every step is journaled. An install that a crash interrupted is rolled back at the next start.
- Uninstalling puts the originals back, but never overwrites a file the store changed after the install.
- Updates and repairs uninstall and install again, and put the previous release back if anything fails.
- On Linux the engine finds game paths ignoring letter case, as Wine does, keeps files' permission bits, counts a file
  that another program holds open (read from `/proc`) as in use, and flushes the folders of its renames before a record
  commits, since a rename survives a power cut only then.

## Jobs and automation

One state coordinator owns the agent's state in a single loop, so nothing needs locks and nothing waits on disk or
network inside it. Every change to a game runs as a job, one per game at a time. Jobs wait for the game to close and the
store to finish its work before they write, while the files of custom steps are made whether the game runs or not. A
package made for another build or store version of the game, or for a version the site marks as not confirmed, that fits
every file it changes stops a job the player started before anything changes and asks; the package stays downloaded, and
the answer holds for that release and build.

The automation can install new translations, apply updates and repair installs that a game update broke. It goes ahead
with a package made for another build, since every game update changes the build, and says so in its notice. It never
switches a player's choice, never installs into a game that officially offers the target language, and turns itself
off for a game the player changed by hand.

Code: `Core/Packages/`, `Core/Installation/`, `Core/Patching/`, `Core/State/`, `Core/Jobs/`, `Core/Automation/`.
