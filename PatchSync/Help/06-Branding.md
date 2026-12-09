# Applying custom branding

PatchSync can be re-skinned for your own organisation without changing the program. The product name, tagline, logo and colours come from a small file called branding.json that you put next to PatchSync.exe. Nothing in the interface switches it on or off.

Only use a name, logo and colours that you are entitled to use. The About window always keeps the original Abbserv.com copyright and the MIT licence text, and says the program is built on PatchSync, because the licence requires that notice to stay.

## Where branding.json goes

PatchSync looks for branding.json in this order and uses the first one it finds:

1. %APPDATA%\PatchSync\branding.json. This applies to your Windows user only, whichever way PatchSync is installed.
2. The data folder: next to PatchSync.exe for a portable or per-user install, or C:\ProgramData\PatchSync for an all-users install. This applies to everyone who uses that copy.
3. Next to PatchSync.exe, even for an all-users install in Program Files (Windows asks for administrator approval to put a file there).

The file must be called exactly branding.json. A name such as branding.plexsys.json is not read. The logo file named inside it must sit in the same folder.

The logo image sits in the same folder as the branding.json that names it.

## Steps

1. Copy branding.sample.json (from the project folder on GitHub) to one of the places above and rename it branding.json.
2. Put your logo image next to it, as png, jpg or ico. A square image of at least 128 pixels works best.
3. Edit branding.json in any text editor, as shown below.
4. Close and reopen PatchSync.

If a branding.json sits next to a downloaded copy when you choose to install, the install carries it over, along with the logo.
## The file

    {
      "Active": true,
      "ProductName": "Your Patch Tool",
      "Tagline": "Internal patch repository",
      "LogoFile": "logo.png",
      "AccentColor": "#e4572e",
      "AccentColor2": "",
      "HeaderColor": "#2b1d17",
      "HeaderColor2": ""
    }

- Active: true turns the branding on. false switches back to the stock look without deleting the file.
- ProductName: shown in the header, the window title and the About window.
- Tagline: the small line under the name. It can be empty.
- LogoFile: the image file. A relative name is looked for next to the exe. Without a valid file the stock logo is kept.
- AccentColor: colour of the main buttons, the line under the header and the focus glow. A hex value such as #e4572e.
- AccentColor2: optional second colour used in gradients. If empty one is derived from AccentColor.
- HeaderColor: optional colour of the header bar. If empty the stock dark navy is kept.
- HeaderColor2: optional second header colour. With both set the header fades from one to the other. Set it to the same value as HeaderColor for a flat header, which is what you want when your logo has a solid background tile: use the logo background colour for both and the logo blends into the bar.

## Going back

Set Active to false, or delete or rename branding.json, then restart.

## Good to know

- A missing or broken branding.json is ignored and the stock look is used.
- The file is not part of the program, so it survives a PatchSync self-update. The update itself downloads the standard build, though.
- The icon of PatchSync.exe in Explorer is built into the file and cannot be changed. The window and taskbar icon follow your logo.
- The Help window text is not rebranded.
- If you publish your copy of the project, add branding.json and your logo to .gitignore so they are not published by accident.
