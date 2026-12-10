# ClamAV on the Sheep Dip PC

This guide sets up ClamAV on a standalone Sheep Dip computer so that any file or folder can be scanned from the Windows Explorer right-click menu, with a scan record left next to it, before it is imported into the main air-gapped system.

How the pieces fit:

    Internet-connected PC                 Sheep Dip PC (offline)                 Main air-gapped system
    PatchSync + cvdupdate        ->       ClamAV service (clamd)         ->      files that were scanned
    downloads virus definitions           right-click "Scan with ClamAV"         clean, with a scan record
    (carried across on approved media)    scan record + log written

**Scanning the PatchSync repository:** you do not need this kit for that. Install PatchSync on the Sheep Dip PC as an air-gapped PC, import the transfer bundle and click Scan (see the PatchSync help page "The air-gapped (sheep-dip) PC"). This kit is for scanning other files and folders from the right-click menu.

Nothing here is affiliated with or endorsed by ClamAV, Cisco or Microsoft. A clean scan means ClamAV found nothing matching its current definitions. It does not prove a file is safe, so keep your normal import procedure.

# 1. One-time setup

## 1.1 Get ClamAV (on the internet-connected PC)

1. In PatchSync, tick the ClamAV-Windows package and click its download arrow. PatchSync finds the latest ClamAV release on GitHub, downloads the Windows x64 .zip (for example clamav-1.5.5.win.x64.zip) into Repo\\Latest\\ClamAV-Windows and checks its SHA256 against the value GitHub publishes for that file. The Hash Checked light turns green when it matches (red means do not use it).
2. If you prefer to do it by hand: download the Windows x64 .zip from https://www.clamav.net/downloads, then compare its SHA256 with the value shown for that file on the ClamAV GitHub release page, or verify the .sig file as described on the download page.

        Get-FileHash .\clamav-1.5.5.win.x64.zip -Algorithm SHA256

## 1.2 Get the virus definitions (on the internet-connected PC)

1. Nothing to install: PatchSync carries its own Python and cvdupdate for this.
2. In PatchSync, set the ClamAV-Databases package to Enabled, click Check for updates, then Download selected.
3. The definitions are in Repo\Latest\ClamAV-Databases\db and the hashes are in Repo\Latest\manifest.json. Copy the whole Repo\Latest folder.

## 1.3 Carry across to the Sheep Dip PC

Copy the ClamAV .zip (it is in Repo\Latest\ClamAV-Windows), the Repo\Latest folder and the SheepDip kit folder (Install-SheepDip.ps1, Scan-File.ps1, Update-ClamDB.ps1) using your approved media. Use the Help window's Save sheep-dip scripts button in PatchSync to create the kit folder.

## 1.4 Install (on the Sheep Dip PC)

1. Extract the ClamAV .zip so that clamd.exe sits directly in C:\ClamAV. (Extract, then move the contents of the inner clamav-x.y.z.win.x64 folder up into C:\ClamAV.)
2. Open PowerShell as Administrator, go to the kit folder and run:

        cd E:\SheepDipKit
        powershell -ExecutionPolicy Bypass -File .\Install-SheepDip.ps1 -DbSource E:\Latest\ClamAV-Databases\db

   This verifies and installs the definitions, writes C:\ClamAV\clamd.conf, installs the "ClamAV ClamD" Windows service (automatic start) and adds "Scan with ClamAV (Sheep Dip)" to the right-click menu for files and folders.
3. Check the service: run services.msc and look for ClamAV ClamD (Running), or:

        Get-Service | Where-Object { $_.DisplayName -like '*clam*' }

Recommended: add C:\ClamAV to the exclusions of any other antivirus on the Sheep Dip PC so it does not interfere with ClamAV or its definition files.

# 2. Scanning a file or folder

1. In Explorer, right-click the file or folder.
2. On Windows 11 the entry is under Show more options (or hold Shift while right-clicking).
3. Choose Scan with ClamAV (Sheep Dip).
4. A pop-up shows the result:
   - CLEAN: nothing was found.
   - INFECTED: a detection was found. The item is not deleted or moved. Do not import it.
   - ERROR: the scan did not complete (service stopped, unreadable file, file over the size limit). Treat as not scanned.

Every scan writes two things:

- A scan record next to the item: <name>.clamav-scan.txt. It holds the result, SHA256, date and time, who scanned it, the ClamAV version and definition version. For a folder it lists every file with its SHA256. Import the record with the item if your procedure needs evidence of the scan.
- A line in C:\ClamAV\SheepDip\scan-log.csv (open it in Excel).

If the definitions are older than 7 days the pop-up and the record carry a warning. Update them (section 3) before relying on the scan.

Tips:

- Select several files and right-click: one scan window opens per file (Explorer's limit is 15). To scan many files at once, put them in a folder and scan the folder.
- Large archives and big files are scanned up to 2 GB per file. Files over the limit are reported as an ERROR rather than skipped silently.
- From a command line: powershell -File C:\ClamAV\SheepDip\Scan-File.ps1 "D:\incoming\file.zip" (add -NoPopup for scripts; exit code 0 clean, 1 infected, 2 error).

# 3. Updating the virus definitions

ClamAV publishes new definitions several times a day. Decide how often you need them (for example before each import batch, or weekly) and repeat this process.

1. On the internet-connected PC: open PatchSync, click Check for updates, then Download selected on ClamAV-Databases.
2. Copy Repo\Latest (both the ClamAV-Databases\db folder and manifest.json) to approved media and carry it across.
3. On the Sheep Dip PC, open PowerShell as Administrator and run:

        powershell -ExecutionPolicy Bypass -File C:\ClamAV\SheepDip\Update-ClamDB.ps1 -Source E:\Latest\ClamAV-Databases\db

The script checks each file with ClamAV's own signature check, compares SHA256 with the manifest, refuses an older set than the one installed (use -Force to override), installs them and tells the running service to reload. It prints the version now running.

# 4. Updating ClamAV itself

New ClamAV program versions are released a few times a year. Old versions eventually stop loading newer definitions, so check for a new release at least every few months, and read the release notes on https://www.clamav.net/downloads.

1. On the internet-connected PC: download and verify the new Windows x64 .zip as in 1.1. Carry it across.
2. On the Sheep Dip PC, in an elevated PowerShell:

        Stop-Service (Get-CimInstance Win32_Service | Where-Object { $_.PathName -like '*clamd.exe*' }).Name

3. Extract the new .zip over C:\ClamAV, overwriting the program files. Do not delete the db, logs or SheepDip folders or clamd.conf (they are not in the .zip, so they are kept).
4. Start the service again and check the version:

        Start-Service (Get-CimInstance Win32_Service | Where-Object { $_.PathName -like '*clamd.exe*' }).Name
        C:\ClamAV\clamdscan.exe --version

5. Scan a known-good test file and confirm the pop-up and record appear.

# 5. Testing that detection works

Download the harmless EICAR test file from https://www.eicar.org (the "eicar.com.txt" download) on the internet-connected PC and carry it across. Other antivirus products will flag it, which is expected, so handle it with care. Scan it: the result should be INFECTED. Do not keep the file afterwards.

# 6. Troubleshooting

- "Cannot talk to the ClamAV service" or "Could not connect to clamd": the service is not running. Start it from services.msc. If it will not start, read C:\ClamAV\logs\clamd.log. The usual cause is missing or corrupt definitions in C:\ClamAV\db.
- The right-click entry is missing: re-run Install-SheepDip.ps1 as Administrator. On Windows 11 look under Show more options.
- "does not match the SHA256 in the manifest": the file was damaged in transit. Copy it again from the connected PC.
- Scan says a file is over the size limit: raise MaxFileSize and StreamMaxLength in C:\ClamAV\clamd.conf (maximum about 4000M) and restart the service.
- To remove the setup: powershell -File .\Install-SheepDip.ps1 -Uninstall (removes the service and right-click entries, keeps files, definitions and logs).
- Scan log: C:\ClamAV\SheepDip\scan-log.csv. Service log: C:\ClamAV\logs\clamd.log.
