# Getting started

PatchSync downloads the updates you choose onto an internet-connected PC and stores them in a repository folder. You then carry that folder across to your air-gapped network on approved media and deploy it, for example with PDQ Deploy.

PatchSync is independent open-source software from Abbserv.com. It is not affiliated with Microsoft, PDQ, ClamAV or any other vendor it downloads from.

## Installing PatchSync

If PatchSync is already installed on the PC, opening a newer downloaded copy upgrades the installed one without asking and opens it. Otherwise, the first time you open a downloaded copy, PatchSync offers to install itself:

- Install for me only (recommended): copies the program to %LOCALAPPDATA%\Programs\PatchSync and adds a Start menu shortcut. No administrator rights are needed and updates install themselves. A new config uses a Documents\PatchSync Repository folder for downloads.
- Install for all users: asks for administrator approval and copies the program to C:\Program Files\PatchSync. Settings, branding and the repository go in C:\ProgramData\PatchSync, which every user of the PC can change. Installing an update then asks for administrator approval each time.
- Just run it from here: nothing is installed. The config and repository stay next to the exe, which suits a USB stick. Tick Do not ask again, or put an empty file called portable.txt next to the exe, to stop the question.

Any config.json and branding.json (and the logo it uses) beside the downloaded copy are carried into the install. To remove an installed copy use Apps, Installed apps in Windows, or run PatchSync.exe --uninstall. Your settings and repository are left in place.

## The basic routine

1. Run PatchSync.exe on a machine with internet access and choose how to install it (see above). A config.json with an example package list is created the first time.
2. Click Check for updates. Each package gets a status light.
3. Click Download all outdated, or click the down-arrow button on a single row to download just that package. The arrow asks you to confirm first.
4. Check the Hash Checked light (see Integrity checks) and the Log tab for anything red.
5. Click Export to PDQ if you deploy with PDQ Deploy.
6. Copy the repository folder to approved media and move it across.

## What the screen shows

- The top banner shows the current patch cycle (year-month) and a countdown to the next Patch Tuesday.
- The Repository box is where files are stored. Open shows the folder in Explorer. A relative path such as Repo is resolved next to the exe.
- The list has one row per package. The Up To Date light: green is up to date, amber is new or a newer version is available, red is a failure, grey is not checked yet or not published yet.
- Hash Checked is a second, separate light: green means the downloaded file matches a known hash, red means it does not, amber means no hash is available to check against (you can paste one in), and grey means the package has not been downloaded yet.
- On, in the first column, is a standing setting: it includes or excludes the package from Check for updates, from Download all outdated and from the scheduled run. Nothing is ticked the first time you run PatchSync: tick what you want, or use the box in the On header to tick every row and then untick what you do not need. The choice is saved as you go. Unticking a row that has downloaded files offers to delete them, and right-clicking a row can open its folder or delete its files.
- The down-arrow button on each row (tooltip: Download Now) downloads that one package straight away, after asking you to confirm.
- Indented rows are sub-items of the row above. The .NET Framework updates sit under their operating system, so you can see which .NET update goes with which OS. They are separate downloads: tick the ones you need. The Package types page explains which .NET row to choose.
- Select a row to edit it in the Package details tab underneath. The Log tab shows what the app is doing and switches into view while a check or download runs.
- Add package, Remove and Save list change the package list. Changes in the form only reach config.json when you click Save list.

## Patch Tuesday

Microsoft releases the monthly security updates on the second Tuesday of the month. The optional preview update arrives in the fourth week. The catalog packages look for the cycle month's update, so a new cycle starts after Patch Tuesday, and before then the status shows that the month's update is not published yet.

## Where things are stored

    Repo\2026-12\<Package>\<file>        monthly catalog packages
    Repo\2026-12\manifest.json           what was downloaded, with SHA256 hashes
    Repo\Latest\<Package>\<file>         links, vendor pages, Office and ClamAV (replaced in place)
    Repo\Latest\manifest.json
    Repo\PDQ\2026-12\*.xml               PDQ Deploy export files

The Repo folder is the default location. An installed copy for one user uses Documents\PatchSync Repository, and an all-users install uses C:\ProgramData\PatchSync\Repo. Change it in the Repository box at any time.

The manifest.json files record a SHA256 hash for every file, so you can check the files again after they have crossed the gap.

## Updating PatchSync itself

The Check app update button looks at the project's GitHub releases. If a newer version exists an Install update button appears. The new exe is verified against its published SHA256 before it replaces the running one, and you are asked first.
