# Sims 4 Mod Conflict Detector 3

A rewrite of Mod Conflict Detector 2.2: a desktop app (`ModConflictDetector.exe`,
WPF) and a command-line tool (`mcd-cli.exe`) that share one scanning engine.

The version number is set once, in `Directory.Build.props`.

## Installation

If you downloaded the release ZIP, you don't need to build anything or install .NET separately.

1. Extract the ZIP to a folder of your choice, outside your Sims 4 Mods folder.
2. Open `ModConflictDetector.exe`.
3. Check that MCD has found your Mods folder. If it hasn't, use Browse to select it.
4. Start a scan and open Results to see what MCD found.

MCD is a standalone Windows application, not a mod. You don't need to put it in your Mods folder. The included `mcd-cli.exe` is optional and is intended for command-line use.

A scan won't change your files. I recommend backing up your Mods folder before using file actions or starting a 50/50 test. A clean scan doesn't guarantee that every mod will work in-game.

## Build

1. Install the **.NET 8 SDK** (x64): https://dotnet.microsoft.com/download/dotnet/8.0
2. Double-click `build.bat` (or run it from a terminal in this folder).
   It runs the tests, then creates `publish\ModConflictDetector.exe` and
   `publish\mcd-cli.exe`: single self-contained EXEs that need nothing else installed.

You can also open `ModConflictDetector.sln` in Visual Studio 2022.

## Try it

```
publish\mcd-cli.exe where                         # detected Mods + game folders
publish\mcd-cli.exe scan --report report.txt      # scan, print summary, save full report
publish\mcd-cli.exe scan --mods "D:\Sims\Mods" --game "D:\Games\The Sims 4"
publish\mcd-cli.exe scan --no-game                # mods only (faster)
publish\mcd-cli.exe check "%USERPROFILE%\Downloads\NewMod.zip"   # is this download safe to add?
publish\mcd-cli.exe inspect "path\to\file.package"   # list a package's resources
```

The first scan reads every package; later scans reuse a cache and only read
files that changed. Data lives in `%LOCALAPPDATA%\Sims4MCD`. The engine never
changes or deletes files while scanning.

## What it reports

| Finding | Meaning | Default severity |
|---|---|---|
| Resource conflict | Two mods contain the same resource (Type/Group/Instance) with **different contents** | High for tuning/SimData, Low for images, Medium otherwise |
| Two versions of one mod | Packages or scripts share ≥90% of their content but some of it differs | High |
| Already inside another package | A package's entire content is also in another one (merged package + original) | Medium |
| Duplicate file | Byte-identical copies | Medium |
| Script conflict | Two `.ts4script` files contain different code for the same Python module | High |
| Won't load | Script more than 1 folder deep / package deeper than Resource.cfg allows | High |
| Damaged / wrong game / archive | Corrupt or truncated packages, non-Sims 4 packages, .zip/.rar/.7z in Mods | Medium-High |
| Game setting | Mods or script mods turned off in Options.ini | High |
| Identical shared resources | Same resource, identical contents: harmless | Info (hidden unless `--all`) |
| Replaces game resources | Overrides base-game/pack content: normally intended | Info |

## How it differs from 2.2

* Compares resource **contents** (after decompressing zlib or EA RefPack), not
  just IDs, which removes most false positives.
* One bad file no longer stops the scan.
* Ignores index records marked deleted.
* Hash lookups instead of repeated list scans, plus a cache, so large folders are fast.
* Only game resources that mods also contain are kept in memory.
* New checks: merged-package leftovers, two versions of a mod, script module
  clashes, folder depth, archives, OneDrive online-only files, Options.ini.
* No network access at all (2.2 sent the PC's MAC address to a server).
* File actions (disable / quarantine / Recycle Bin, with undo) never delete permanently,
  and quarantine stays on the same drive.

## Languages

The app, the scan results and saved reports are translated into English, Spanish,
French, Russian, Chinese (Simplified) and Chinese (Traditional), the same six
languages MCD 2.x shipped with. The app follows the Windows display language and
can be switched live in Settings; the command line takes `--lang es` (or another code).

All text lives in `src/Mcd.Core/Localization/Languages/<code>.json`:

* `en.json` is the source. Every other file must have the same keys.
* `{name}` is a placeholder; `{count:N0}` also formats the number for the language.
  Keep placeholders exactly as they are.
* Keys ending in `.one` / `.few` / `.many` / `.other` are plural forms. English, Spanish
  and French use `one` + `other`, Russian `one` + `few` + `many`, Chinese only `other`.
* `LocalizationTests` fails the build if a language misses a key or changes a placeholder.

The non-English translations reuse MCD 2.x terminology but have not yet been reviewed by
native speakers. In-game option names in the advice texts should be checked against the
game in each language.

## The app

* **Scan**: finds the Mods and game folders automatically; Browse to change them.
* **Results**: everything found, filterable by category, severity and text. The
  right pane explains each item, says what to do, lists the files (with Show,
  Disable, Quarantine and Recycle Bin buttons) and the resources involved.
  Harmless items are hidden unless you ask for them. Copy or save a report.
* **Check a file**: drop a download (.package, .ts4script, a folder or a .zip) to
  see whether it's already installed, another version of something you have, or
  conflicts with your mods, before you add it. Also works on an installed file
  (*Check this file* on the All files page). Nothing is copied or changed.
* **Package viewer**: open any .package to see every resource in it (tuning,
  CAS parts, objects, pictures, text) with names and sizes, and preview tuning
  XML, string tables and thumbnails. After a scan it also shows which other
  mods contain the same resources and which of those are conflicts. Export a
  resource or copy its key. *View contents* buttons on the Results, Check a file
  and All files pages open it directly. Read-only.
* **All files**: every file in Mods with type, size, resource count and problems.
* **History**: every file action, with *Put back* for disabled/quarantined files.
* **50/50 test**: finds the mod behind an error that the scan can't see (see below).
* **Settings**: language, Soft or Dark theme, confirmations, cache.

## 50/50 test

Follows the community 50/50 guide by NeedCoffee4That, with MCD doing the moving:

* Three folders outside the Sims folders (default `Documents\MCD 50-50`):
  *Untested*, *Tested - Faulty*, *Tested - Clear*. Files are moved, never renamed.
* **Step One** tests with no mods at all, MCCC and Better Exceptions included
  (they wait in *Kept aside*). From Step Two on they stay in Mods.
* Steps Two to Six are the guide's steps, including both double-checks and the
  final test with every cleared mod back in place.
* A mod's files always move together. Subfolders are moved whole first; a
  category folder (no `.ts4script` directly inside) is opened up only when it
  holds the problem. *Review groups* lets you link mods that need each other,
  mark a folder as one mod, or mark extra helpers.
* `localthumbcache.package` is deleted before every test. New exception files
  from MCCC or Better Exceptions are noticed and shown.
* If every half tests clear but everything together still fails, an extra step
  (not in the guide) narrows down mods that only break together.
* Optional, off by default: test the mods the last scan flagged first.
* The game must be closed before files move. Progress is saved after every move,
  so closing MCD is safe; *Undo last answer* and *Stop and put back* are always there.

## Layout

```
src/Mcd.Core      engine (no UI)
  Packages/       DBPF reader, RefPack, resource type names
  Scanning/       folder walk, script inspection, index cache
  Game/           game install detection, game index lookup
  Analysis/       conflicts, duplicates, health checks
  Actions/        safe file operations with undo log
  FiftyFifty/     50/50 test: grouping, guide steps, file moves
  Check/          single-file check (new downloads or one installed file)
  Reporting/      text report
src/Mcd.App       desktop app (WPF, MVVM, no third-party packages)
  Themes/         Soft (muted light) and Dark colors, control styles
  ViewModels/     Scan, Results, Check, Files, History, 50/50, Settings
  Views/          the pages
src/Mcd.Cli       command-line front end
tests/Mcd.Tests   xUnit tests (builds synthetic packages)
```

## Credits

Special thanks to Dmitry Malfatto, the original creator of Mod Conflict Detector 2.x.
His work laid the foundation for this project. This version builds upon his original
work, introducing new features and improvements while honoring his contributions to
The Sims community.

Original project: [Mod Conflict Detector on Mod The Sims](https://modthesims.info/d/561550/mod-conflict-detector-update-03-03-2018.html)

The original copyright notice is kept in [NOTICE.txt](NOTICE.txt) and in the app
(Settings > Credits).

Not affiliated with or endorsed by Electronic Arts. The Sims is a trademark of
Electronic Arts Inc.
