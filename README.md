# PatchSync

A small Windows tool that downloads the latest monthly updates you choose and stores them in a repository
folder, ready to be carried across to an **air-gapped** network and deployed with a tool such as PDQ Deploy.

> **Disclaimer:** PatchSync is an independent, open-source project. It is **not affiliated with, endorsed by or
> sponsored by** Microsoft, PDQ, ClamAV or any other product or vendor it can download from. All product names,
> logos and trademarks belong to their respective owners. It exists only to make patching air-gapped systems simpler.

Copyright (c) 2026 Abbserv.com - released under the [MIT License](LICENSE). The software is provided
"as is", with no warranty and no liability on the authors. You are responsible for testing updates before deploying them.

## Features

- Shows the current patch cycle and a countdown to the next **Patch Tuesday**.
- Status light per package: green (up to date), amber (new or newer version available), red (failed), grey (not published yet / not checked).
- **Catalog packages:** finds the month's update in the Microsoft Update Catalog (for example Windows 11 or Windows Server cumulative updates and .NET Framework updates) by search query plus include/exclude regex.
- **Direct URL packages:** downloads a fixed link (for example Defender definitions, Edge Enterprise) and detects changes from HTTP headers.
- **ClamAV databases** mirrored with ClamAV's own [cvdupdate](https://github.com/Cisco-Talos/cvdupdate) tool, which PatchSync carries together with a private copy of Python (no install needed), kept inside the repository.
- **PDQ Deploy export:** one package file per downloaded installer, ready to import.
- Verifies the Microsoft Authenticode signature (optional for direct URLs) and records SHA256 hashes in a `manifest.json`, so you can verify files after the transfer.
- Headless mode for a scheduled task: `PatchSync.exe --auto`.
- Checks GitHub Releases for a newer PatchSync and can update itself (SHA256-verified, asks first).

## Use

1. Download `PatchSync.exe` from the [latest release](../../releases/latest) onto an **internet-connected** machine and run it. A `config.json` with example packages is created next to it.
2. Click **Check for updates**, then **Download all outdated**, or use the down-arrow button on a row to download just that package.
3. Copy the repository folder (default: `Repo` next to the exe) to approved media and move it across.

Repository layout:

```
Repo\2026-12\<Package>\<file>.msu     monthly catalog packages
Repo\2026-12\manifest.json
Repo\Latest\<Package>\<file>          direct-URL packages (replaced in place)
Repo\Latest\manifest.json
```

Command line: `--auto` (check and download), `--check` (write `PatchSync-check.txt`), `--update` (install the latest release), `--export-pdq`,
and `--only <PackageName>` to limit the first two to one package.

### Scheduling

`Register-PatchTask.ps1 -ExePath C:\Tools\PatchSync\PatchSync.exe` (elevated) creates a daily task running `--auto`.

### Deploying with PDQ Deploy

Click **Export to PDQ**. One `.xml` package file is written per installer to `Repo\PDQ\<yyyy-MM>\`; import them in PDQ Deploy
(File > Import). Set `PdqSourcePath` in `config.json` to where the repository lives as PDQ sees it on the air-gapped side, for example
`\\server\PatchRepo`; the packages point at that location. The format follows a PDQ Deploy 19 export template, so import one first and check
it before relying on the rest. `.msu` files use `/quiet /norestart`, `.msi` files `/qn /norestart`. ClamAV databases are data, not installers, so they are not exported.

### ClamAV and the Sheep Dip PC

PatchSync mirrors the ClamAV virus definitions (no Python needed: it is built in. Enable the `ClamAV-Databases` package). The **Help**
button in the app has the full guide, and **Save sheep-dip scripts...** writes the kit to a folder. The same files are in [SheepDip/](SheepDip/):

- [Instructions.md](SheepDip/Instructions.md): install ClamAV as a Windows service on a standalone Sheep Dip PC, scan files, update definitions and the program.
- `Install-SheepDip.ps1`: one-time setup (config, service, Explorer right-click entry "Scan with ClamAV (Sheep Dip)").
- `Scan-File.ps1`: scans a file or folder, shows CLEAN / INFECTED / ERROR, writes `<name>.clamav-scan.txt` (result, SHA256, date, user, ClamAV and definition version) next to the item and appends to a CSV log.
- `Update-ClamDB.ps1`: verifies (ClamAV signature check, SHA256 against the manifest) and installs new definitions, then reloads the service.

PatchSync stores its ClamAV mirror under `Repo\Latest\ClamAV-Databases\` and writes nothing to your user profile. Set `Command` only if you want to use your own cvdupdate instead of the built-in one.
## Notes and limits

- The Microsoft Update Catalog has no official API; PatchSync reads its web pages, so a layout change on Microsoft's side can break catalog lookups.
- Some vendors block generic download clients (ClamAV's CDN does), which is why ClamAV uses its own mirroring tool.
- Downloads requiring a login (for example Broadcom, Omnissa, HYCU) are not supported.

## Build and release

`Release.ps1` is a maintainer script that builds, hashes and publishes a GitHub release (not needed to use the tool).



Requires the .NET SDK (10.0): `dotnet build PatchSync`. Release build:
`dotnet publish PatchSync -c Release -r win-x64 --self-contained -p:PublishSingleFile=true`.

## Custom branding (optional)

PatchSync can be re-skinned locally without changing the code. Copy `branding.sample.json` next to `PatchSync.exe`, rename it to
`branding.json`, and edit it: product name, tagline, a logo image (png, jpg or ico) and accent / header colours. Restart the app.
Set `"Active": false` to go back to the stock look; a missing or broken file is ignored. There is no setting for this in the
interface. The About window always keeps the original copyright and MIT licence notice. `branding.json` is git-ignored, so a
private branding file is never published with the project.

## What's new in 1.3

- **Web packages**: version and download link read from a vendor page or API (PuTTY, WinDirStat, TightVNC, KeePass, .NET 8, Openfire and more are in the default list).
- **Dark and light themes**: follows Windows on first launch, then remembers your choice.
- **Package details form**: select a row to edit it in the panel below the list; the Log has its own tab.
- **Integrity checks**: a second light shows whether a download's hash matches. Hashes come from the Update Catalog file name, an optional vendor checksum page, or one you paste in (MD5, SHA-1, SHA-256, SHA-512). Mismatching files are kept but left out of the PDQ export.

## Installing

On first launch a downloaded copy offers to install itself: for the current user (`%LOCALAPPDATA%\Programs\PatchSync`, no admin needed, self-updates), for all users
(`C:\Program Files\PatchSync`, data in `C:\ProgramData\PatchSync`, admin approval needed to install and update), or to keep running portably from where it is
(`portable.txt` next to the exe, or "Don't ask again", stops the prompt). `PatchSync.exe --uninstall` removes an installed copy and leaves your settings and repository.
`branding.json` is read from `%APPDATA%\PatchSync` (per user) or the data folder.

## What's new in 1.5

- **Office installer type**: builds a customised Office installer from the Office Deployment Tool and your own `config.xml` (`setup.exe /download config.xml`), the same way every time. A generic default `config.xml` is included; see the Help page "Customised Office installer".
- **Package list**: a single On column first, a one-click download button on every row (it asks you to confirm), "Up To Date" and "Hash Checked" lights, and the checkbox now ticks with one click.
- **Hash Checked light**: green matches, red does not match, amber means no hash is available, grey means not downloaded.
- **Branding**: the Start menu shortcut and Apps entry follow your branding logo; the program icon is a neutral download/refresh icon.
## What's new in 1.5.2

- The **On** column saves as soon as you tick or untick it.
- The Office row's config.xml field takes a file name, looked for beside `PatchSync.exe` and then in the data folder, so you can keep several config files for different Office installs.
- The Type dropdown is readable in the dark theme.

## What's new in 1.5.3

- **Stop**: the *Download all outdated* button becomes *Stop* while a check or download runs; half-written files are removed.
- **Progress per row**: percentage and bar in the Status column, based on the server's size or the size of the last download (Office is estimated from what setup.exe has read).
- The row being worked on is highlighted and scrolled into view, and its light becomes a spinner.
- Package Types are corrected when the list loads (for example the Office Deployment Tool link becomes an Office row); fixes are logged.

## What's new in 1.5.4

- The `Direct` folder in the repository is now called `Latest`. An existing repository's `Direct` folder is renamed automatically the first time it is opened.

## What's new in 1.5.5

- The package list now saves itself: when you pick another row, when a check or download finishes and when you close the app (Save list still works).
- The Type drop-down is themed, so every entry is readable in the dark theme.
- The Office config.xml box shows an example file name.

## What's new in 1.6.0

- **Nothing is ticked on a first run**, and the **On** column header has a box to tick or untick every row.
- The list is sorted: ticked rows first, then unticked, each A-Z, with sub-rows under their parent. The operating-system rows read "Microsoft Windows ..." (a new optional **Display name**; folders and PDQ names are unchanged).
- **Delete files**: right-click a row to open its folder or delete what it has downloaded; unticking a row that has files offers to delete them.
- **Manual** package type for downloads behind a login or form (Omnissa Horizon, Broadcom, HYCU, Cisco, Dell): it keeps the link, the folder to save into and the version needed, and checks the file you saved.
- New packages: WinSCP, PDQ Deploy, PDQ Inventory, PRTG, 10ZiG NOS firmware (Omnissa and Microsoft 16.6) and 10ZiG Manager. They are added to an existing list switched off.
- A Web package can follow a second page to find a short-lived file link, and when a page lists several versions the highest is used.
- **ClamAV needs no Python any more**: PatchSync carries a private Python and cvdupdate, rebuilt with the latest versions by `Tools\Build-Tools.ps1` at every release.
- The Office config keeps its own file name beside `setup.exe` (`setup.exe /download config.plexsys.xml`).
- A Stop button, progress on each row and a spinning light for the active row (1.5.3).

## What's new in 1.6.1

- A **Go** button beside the Download page link of a Manual package opens it in your browser.
- The .NET 8, Edge and Defender rows read "Microsoft ..." in the list.

## What's new in 1.6.2

- Right-click **Open its folder** asks whether to create the folder when it does not exist yet (handy for Manual downloads), instead of opening the repository root.

## What's new in 1.6.3

- **ClamAV for Windows (x64)** is now a package: PatchSync finds the latest release on GitHub, downloads the Windows zip into `Repo\Latest\ClamAV-Windows` and checks its SHA256 against the value GitHub publishes. The ClamAV virus databases row sits under it. This replaces the manual download in the Sheep Dip instructions.
- Manual packages show **In repo <version>**, reading the version from the saved file (or its file name), and **Manual Check** in the Latest column.

## What's new in 1.7.0

- **Transfer bundle**: *Export transfer bundle* zips the repository, the package list, PatchSync.exe and a SHA256 list of every file into one file for the sheep-dip PC.
- **Air-gapped mode**: tick *This PC is air-gapped* at install (or place an `airgap.txt` beside the exe). All internet features are removed from the window; the sheep-dip PC shows *Import transfer bundle*, *Install / upgrade ClamAV*, *Scan* and *Export to PDQ*.
- **Import** (browse to the zip, e.g. on a USB drive) unzips into the local repository, replacing older files, verifies every file against the bundle and resets the new **Scanned** light. **Install ClamAV** sets up PatchSync's own ClamAV from the repository (greyed out once installed). **Scan** runs it over each package and records who scanned what, when, and with which databases; it is refused when the databases are more than a week older than the newest file. After a scan the installed ClamAV is brought up to date from the repository.
- **Install Defender update** installs the Defender definitions from the repository, and two status lines at the top show whether ClamAV and Defender are up to date on the air-gapped PC.
- The install window now recommends installing for all users.

## What's new in 1.7.1

- The transfer bundle now carries your **branding** (`branding.json` and its logo) and the **Office config.xml** files found beside PatchSync (or in its data folder). On import, the air-gapped PC updates its copies when the bundle's are newer, even if PatchSync was installed earlier, and restarts itself to pick them up.
- HYCU-Licensing is no longer in the built-in package list.

## What's new in 1.8.0

- **File imports** tab on the air-gapped PC: import files, compressed folders or a folder from a USB stick, enter your name and what they are for, and PatchSync scans them with ClamAV. A .zip is opened and each file inside is checked; each import is one row with every file listed in its notes (open them full screen). Files that could not be checked carry a warning and the reason.
- The import log is **permanent**: encrypted, one file per month (earlier months can be opened read-only), chained so edits, removals or a missing month are detected, with a monthly seal to record off the PC. It survives upgrades and has no delete.
- The repository scan now shows progress (percentage, files, bytes, time) and no longer asks ClamAV for a file-size limit it does not support.

## What's new in 1.8.1

- **File imports:** a password-protected file inside a .zip that was stored without compression could be unpacked as scrambled data and shown as Clean. PatchSync now reads each file's encrypted flag first, so every password-protected file is reported as Not checked with a warning, and the import result is Warning.

## What's new in 1.8.2

- **Scan** on the air-gapped PC now checks one package at a time, so each row shows its result as soon as it is done instead of waiting for the whole repository. Rows show a queue, elapsed time while ClamAV loads, and file and byte progress; the log has a line per package. A second scan cannot be started while one is running.
- File imports show how long PatchSync has been waiting for ClamAV.
- Help: password-protected zips.

## What's new in 1.8.3

- **Install:** no old copy of PatchSync is kept. The previous exe is renamed aside only while the new one is copied in, deleted straight away, and any leftover is removed when PatchSync starts. A locked leftover no longer makes the all-users install fail.
- **Install errors:** a failed all-users install shows the reason in the window and saves it to `C:\ProgramData\PatchSync\install-error.log`.
- **Missing Temp folder:** PatchSync creates the Temp folder, or falls back to `C:\ProgramData\PatchSync\Temp`, so installs, file imports and bundle upgrades work on a PC whose Temp folder does not exist.

## What's new in 1.8.4

- **Scan:** when ClamAV could not look at everything in a package (archives nested too deeply, too big, too many files, out of time, or locked), the row now shows **Not fully checked** in amber with the reason, instead of being reported as an infection. A real detection is still red.

## What's new in 1.8.5

- **Files over 2 GB** (for example a Windows cumulative update): ClamAV for Windows cannot read them and used to fail the whole package ("Can't fstat descriptor"). They are now skipped by ClamAV and scanned by **Microsoft Defender** instead (detection only, nothing is removed), in the package scan and in File imports. The rest of the package is still scanned by ClamAV. A Defender detection is red; if Defender cannot scan the file either, the row shows Not fully checked with the reason.

## What's new in 1.8.6

- Two new packages in the built-in list (switched off until you tick them): **Delcom SetPID utility (Windows)** and **Delcom Setup utility**, both downloaded from delcomproducts.com and signature-checked. They are left out of the PDQ export (the SetPID tool is a command-line utility, and DelcomSetup's silent switches are not known).

## What's new in 1.8.7

- **Fix:** cancelling or timing out the permission (UAC) prompt when updating an all-users install no longer closes PatchSync; it stays open and says the update was cancelled.
- An unexpected error now shows a message and is written to `PatchSync-error.log` in the data folder, instead of the program closing without a word.
- The in-app update no longer fails if a leftover old copy of PatchSync is still locked.

## What's new in 1.8.8

- **Bundle scan is recorded like any other import.** Pressing Scan on the air-gapped PC asks for your name and what the bundle is for, and when the scan finishes one line goes into the permanent File imports log. Its notes hold every package's result plus the complete log of the bundle import and of the scan, so the whole history is kept. A scan that is stopped or fails is recorded too.
- **Right-click a package** (air-gapped PC): *Scan again with ClamAV* or *Scan with Microsoft Defender*. A pass turns the Scanned light green and is written to the scan log.
- **Not fully checked is amber** (red is now only for a detection).

## What's new in 1.8.9

- **Importing a bundle is recorded at once.** Import transfer bundle now asks for your name and what the bundle is for, and writes its own line to the permanent File imports log as soon as the import finishes (marked not scanned yet), with the full import log in its notes.
- **Then it offers to scan.** The scan asks again with your name filled in and adds a second line that points back to the import.

## What's new in 1.8.10

- **Next-step guide on the connected PC.** Only one button is highlighted at a time: Check for updates when you first open the program, then Download all outdated if anything is out of date, then Export transfer bundle once the repository is up to date.

## What's new in 1.8.11

- **Opening a newer copy upgrades the installed one.** Run PatchSync.exe from a bundle or download on a PC that already has PatchSync installed (all users or current user) and it upgrades that install without asking, then opens it. A copy that is older than the installed one never downgrades it.

## What's new in 1.8.12

- **Automatic Microsoft Defender retry.** When ClamAV cannot fully check a package (too many files, nested archives, out of time, password-protected), the log says it failed with ClamAV and is retrying with Microsoft Defender. Clean is green, a detection is red, and amber only if Defender cannot check it either.
- **The list follows the scan** to the package being scanned, and a pop-up says when it is done: successful, finished with errors, or virus found.
