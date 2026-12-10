# The air-gapped (sheep-dip) PC

PatchSync can run on both sides of the gap. On the connected PC it downloads. On the air-gapped PC it imports the repository, installs ClamAV and scans, with every internet feature removed.

## The route a file takes

1. **Connected PC:** tick and download what you need, then click **Export transfer bundle**. A Save dialog asks where to put it (for example a USB drive). It writes one .zip holding the whole repository, the package list, a copy of PatchSync.exe and a list of every file with its SHA256. Save it outside the repository folder.
2. Carry the zip across (USB stick or similar).
3. **Air-gapped PC, first time:** unzip it, run the PatchSync.exe from the bundle and tick **This PC is air-gapped** in the install window (it is already ticked because the bundle includes an airgap.txt). Install for all users.
4. **Import transfer bundle** opens a file browser (it starts at a USB drive when one is plugged in). Choose the bundle zip: it is unzipped into this PC's repository, replacing the older installation files, and every file is checked against the bundle's list as it is copied in. A file that does not match is not imported and is reported as a problem. All Scanned lights are switched off.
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

## The record

Every scan is recorded in `ScanLog.txt` in the data folder (time, user, package, result, ClamAV version and database date), and in the repository's manifest.json files.
