# Customised Office installer

The Office package type builds a customised Office installer from the Office Deployment Tool (ODT), the same way every time. You choose what goes in it with a config.xml file (edition, language, apps to leave out). PatchSync does the downloading, so the result only depends on that file.

Office installers are several gigabytes, so the default Office-Installer row is switched Off. Switch On when you want it included in Check and Download all outdated, or use the row's own download button.

## Doing it from PatchSync

1. Select the Office-Installer row. In Package details check the Deployment Tool URL (the default is Microsoft's own setup.exe link) and the config.xml box.
2. The first time, click the row's down-arrow button. If there is no config.xml yet, PatchSync writes a default one and stops, so nothing big is downloaded with the wrong settings. Edit that file to what you need. Use Save Office config.xml below to get a copy of the default.
3. Click the down-arrow button again and confirm. PatchSync downloads setup.exe (and checks that Microsoft signed it), copies your config.xml next to it, and runs the same command you would run by hand:

    setup.exe /download <your config file>

4. The Log notes every 30 seconds that it is still going. setup.exe shows no progress of its own and the main file is created at full size straight away, so folder size is not a guide. A typical download is a few GB and takes around ten minutes on a good connection. When it finishes the status is green.

The result is one folder, Repo\Latest\Office-Installer\, holding setup.exe, your config file (under its own name, for example config.plexsys.xml), Install-Office.cmd and an Office folder with the downloaded files. Carry the whole folder across.

## Installing on the air-gapped network

On the target PC, or from a deployment tool such as PDQ Deploy, run this in that folder, elevated:

    setup.exe /configure <your config file>

Install-Office.cmd in the same folder runs exactly that line. In PDQ Deploy make a package with one Command step and the folder on a share as the working directory. PatchSync leaves Office out of its PDQ export, because the files are not a single installer.

## Which config.xml is used

PatchSync uses the file named in the config.xml box. Type just a file name (for example config.plexsys.xml) and it is looked for in the same folder as PatchSync.exe, then in the PatchSync data folder (C:\ProgramData\PatchSync for an all-users install). A full path also works. Make one Office row per install type, each pointing at its own config file. If the box is empty it uses office-config.xml. The same file is used for every download, and a copy is placed beside setup.exe in the output folder, so the installer always matches it.

PatchSync remembers a short fingerprint of the file. If you change config.xml the row turns amber and says config.xml changed, so you know to download again. It also turns amber each new month, because Microsoft publishes new Office builds monthly and a download gets the latest build for your channel.

## What the default config.xml contains

- Channel PerpetualVL2024 and product Standard2024Volume: Office LTSC 2024 Standard, volume licensed.
- OfficeClientEdition 64: 64-bit.
- A Language line. Change it to your language, for example en-gb.
- ExcludeApp lines, shown as examples. Add one for each app you do not want installed.
- AllowCdnFallback FALSE: Office installs only from the files you carried across and never reaches for the internet.
- Updates Enabled FALSE: Office does not update itself. Update it by downloading again and redeploying.
- RemoveMSI: removes older Windows Installer versions of Office.
- Display Level Full with AcceptEULA FALSE: the person installing sees the licence terms. Set AcceptEULA to TRUE only if you are entitled to accept them for your users. For unattended deployment with PDQ Deploy set Display Level to None.

Do not set SourcePath in the config. Without it setup.exe uses the Office folder next to itself, so the folder works wherever you move it.

## Good to know

- You need valid licences for the edition you download. PatchSync does not supply or check them.
- Product and channel names in config.xml come from Microsoft and change over time. config.office.com builds a config for you, and Microsoft's Office Deployment Tool documentation lists every option.
- If the download fails, the Log shows setup.exe's exit code. Check the product, channel and language lines, and the Office log in %TEMP%.
- Test the finished folder on one PC before deploying widely.