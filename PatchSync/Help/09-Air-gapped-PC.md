# The air-gapped (sheep-dip) PC

PatchSync can run on both sides of the gap. On the connected PC it downloads. On the air-gapped PC it imports the repository, installs ClamAV and scans, with every internet feature removed.

## The route a file takes

1. **Connected PC:** tick and download what you need, then click **Export transfer bundle**. A Save dialog asks where to put it (for example a USB drive). It writes one .zip holding the whole repository, the package list, a copy of PatchSync.exe and a list of every file with its SHA256. Save it outside the repository folder.
2. Carry the zip across (USB stick or similar).
3. **Air-gapped PC, first time:** unzip it, run the PatchSync.exe from the bundle and tick **This PC is air-gapped** in the install window (it is already ticked because the bundle includes an airgap.txt). Install for all users. **Air-gapped PC, later bundles:** just run the PatchSync.exe from the new bundle. If PatchSync is already installed on the PC (for all users or for the current user) it is upgraded without asking, then the installed program opens. With an all-users install you approve one administrator prompt. A bundle older than what is installed never downgrades it.
4. **Import transfer bundle** opens a file browser (it starts at a USB drive when one is plugged in). Choose the bundle zip: it is unzipped into this PC's repository, replacing the older installation files, and every file is checked against the bundle's list as it is copied in. Before it starts, PatchSync asks for your name and what the bundle is for, and the import is recorded at once as its own line in the File imports log (marked not scanned yet). When it finishes it asks whether to scan the bundle now. A file that does not match is not imported and is reported as a problem. All Scanned lights are switched off.
5. **Install ClamAV** (greyed out once installed) sets up PatchSync's own copy of ClamAV and its virus databases from the repository. It is used only by PatchSync's Scan button: it is not a service, has no right-click entry and nothing else on the PC uses it (use the Sheep Dip kit if you want ClamAV as a general scanner). The databases are verified with ClamAV's own signature check and the bundle's SHA256 before they are installed.
6. **Scan.** Each package is scanned with ClamAV. The Scanned light turns green when it is clean and red when a threat was found or the files could not be fully scanned. Hover over the light for who scanned it, when, and with which ClamAV and database date.
7. **Keeping the AV current:** once a scan has finished, PatchSync updates its installed ClamAV (program and databases) from the repository, unless the new ClamAV program itself did not scan clean. **Install Defender update** installs the Defender definitions from the repository (mpam-fe.exe, with an administrator prompt) once that file has scanned clean; it is greyed out when Windows already has them.
8. **Export to PDQ** works on the air-gapped side too.

The two lines at the top of the window show whether ClamAV and Microsoft Defender are up to date on this PC (green), have something newer waiting in the repository or are more than a week old (amber), or are missing (red).

## Branding and Office settings travel too

If branding.json (and its logo) or the Office config.xml files named by your Office packages exist beside PatchSync on the connected PC, they go into the bundle. When the bundle is imported, the air-gapped PC updates its own copies if the bundle's are newer, and PatchSync restarts to pick them up. A copy on the air-gapped PC that is newer than the bundle's is left alone.

## Databases must not be stale

Files should not be newer than the virus databases that check them. If the installed databases are more than a week older than the newest file in the repository, Scan refuses to run and offers to install the databases held in the repository. If those are not new enough either, update **ClamAV virus databases** on the connected PC and make a new bundle.

## Air-gapped mode

Air-gapped mode is switched on by a file called airgap.txt in PatchSync's data folder (or beside the exe). The install window creates it. In this mode the download, update-check, package-editing and self-update features are removed from the window, and the command-line switches that use the internet refuse to run. Delete airgap.txt to switch them back on.

## Importing other files (File imports tab)

For files that are not part of the repository (things people bring in on a USB stick), use the **File imports** tab on the air-gapped PC:

1. Click **Import files...** (or **Import a folder...**) and choose the files, compressed folders (.zip) or folder. The browser starts at a USB drive when one is plugged in.
2. Enter your name and what the files are for. Both are required and are recorded permanently.
3. PatchSync scans everything with ClamAV. A .zip is opened and each file inside is checked individually; the zip shows as one row. Several files chosen together also make one row.
4. The row shows who imported, when, why, the result, and in the Notes column every file with its result. **Open notes full screen** (or double-click the row) shows each file with its size, SHA256, and whether it was checked.

A file that could not be checked (a password-protected or damaged zip, an encrypted file, a file too large for ClamAV, a file that could not be read) is marked with a warning and the reason, and the row is amber. Anything ClamAV flags is red.

**Password-protected zips.** PatchSync cannot open a zip that needs a password, and ClamAV cannot look inside one either. Every locked file in it is listed as Not checked with the note "Password-protected", the import result is Warning, and the row is amber. It is never shown as Clean, because nothing was checked. To have its contents scanned, ask the sender for an unlocked copy (or unlock it on a PC you trust) and import that instead.

**Files over 2 GB.** ClamAV for Windows cannot scan a file bigger than about 2 GB (a Windows cumulative update, for example). PatchSync skips it in ClamAV and has **Microsoft Defender** scan it instead, so a big update is still checked and the rest of the package is scanned by ClamAV as normal. The scan note says which files Defender checked. Defender only reports: nothing is removed or quarantined. If Defender cannot scan the file either, the row shows Not fully checked with the reason.

**Scanning the bundle is recorded.** When you press **Scan**, PatchSync asks for your name and what the bundle is for, the same as for any other import. Your name is filled in from the import. When the scan finishes, a second line is added to the File imports log with the result; its notes hold every package and the complete log of the scan, and point back to the import's own line, which holds the log of the import. A scan that is stopped or fails is recorded as well.

**Scan one package again.** Right-click a package and choose **Scan again with ClamAV** or **Scan with Microsoft Defender**. A pass turns its Scanned light green and is written to the scan log.

**While a scan runs** the package list follows the package being scanned, and when it finishes a pop-up says whether it was successful, finished with errors (packages that could not be fully checked), or found a virus.

**Not fully checked (amber).** ClamAV sometimes cannot look at everything in a file: archives nested deeper than its limit, a locked file, too many files, or running out of time. That is not a virus detection. The row is amber with the reason, ClamAV found nothing in what it could scan, and it is for you to decide whether to use the package. A real detection is red. When ClamAV cannot fully check a package, the log says it failed with ClamAV and that it is retrying with **Microsoft Defender**, which then scans the whole package folder. If Defender finds nothing the row goes green, if Defender finds something it goes red, and only if Defender cannot check it either does it stay amber. This needs Defender to be present on the PC; without it the row stays amber as before.

The import log cannot be edited or deleted from PatchSync. It is kept in the `ImportLog` folder in PatchSync's data folder, which an upgrade never touches. Do not delete that folder or its `log.key` file: the records cannot be read without the key.

- **One log per month.** The list shows the current month and starts empty each new month. The **Month** box opens any earlier month's log (view only). A new import always goes into the current month and carries on from the last record, including across the month change.
- **Encrypted and chained.** Each record is encrypted (AES-GCM) with a key that belongs to this PC, and carries a hash of the record before it. If a record is edited, removed or moved, or a whole month's file is removed, the line above the list shows a warning, and no new imports are recorded until an administrator deals with it.
- **Seal.** The line above the list also shows a short seal for the month (the end of its chain). Write it down somewhere off this PC (a ticket, an email or a log book) at the end of each month. Local files can never be made completely tamper-proof by an administrator who knows how the app works; an outside copy of the seal is what proves later that a month's log has not been changed.

Like the repository scan, importing is refused when the virus databases are more than a week older than the newest file chosen.

## The record

Every scan is recorded in `ScanLog.txt` in the data folder (time, user, package, result, ClamAV version and database date), and in the repository's manifest.json files.
