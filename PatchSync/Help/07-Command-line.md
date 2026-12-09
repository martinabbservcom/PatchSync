# Command line and scheduling

PatchSync.exe can run without a window, which is how you keep the repository up to date automatically.

## Switches

    PatchSync.exe --auto
    PatchSync.exe --check
    PatchSync.exe --update
    PatchSync.exe --export-pdq
    PatchSync.exe --help
    PatchSync.exe --auto --only Server2022

- --auto: checks every enabled package and downloads whatever is new. Progress is written to a PatchSync log file beside the exe.
- --check: checks only, and writes the result to PatchSync-check.txt beside the exe.
- --update: installs the latest PatchSync release if there is one.
- --export-pdq: writes the PDQ Deploy package files.
- --help: opens this window.
- --uninstall: removes an installed copy (its shortcut, its Apps entry and the program). Settings and the repository stay.
- --only <PackageName>: limits --auto and --check to one package.

The exit code is 0 when everything worked and 1 when something failed, so a scheduler can notice failures.

## Scheduling a daily run

The project folder on GitHub has a script, Register-PatchTask.ps1. Run it in an elevated PowerShell window:

    .\Register-PatchTask.ps1 -ExePath C:\Tools\PatchSync\PatchSync.exe

It creates a daily scheduled task, running as SYSTEM, that runs PatchSync.exe --auto. You can also create the task yourself in Task Scheduler with the same command.

Choose a folder that the task's account can write to, because the config, the repository and the log files are kept beside the exe.

## Files in the data folder

The data folder is next to PatchSync.exe for a portable or per-user install, and C:\ProgramData\PatchSync for an all-users install.

- config.json: the package list and settings.
- Repo\: the default repository folder (Documents\PatchSync Repository for a per-user install).
- PatchSync-*.log and PatchSync-check.txt: logs and the last check result.
- PatchSync-crash.log: written only if the window fails to start.
- branding.json: optional branding.

Your light or dark theme choice is stored per user in %APPDATA%\PatchSync\settings.json.

When you schedule PatchSync.exe --auto, run the task as an account that can write to the data folder.