# Package types

Every row in the list has a Type. Pick it in the Package details form. The fields shown change with the type.

## Catalog

Finds the month's update in the Microsoft Update Catalog. Used for Windows 11 and Windows Server cumulative updates and for .NET Framework updates.

- Catalog search: the text searched for. {YYYY-MM} is replaced by the cycle month, for example 2026-12.
- Title must match: a regular expression the update title has to match.
- Title must not match: a regular expression that rules titles out, for example Preview, Dynamic or .NET to avoid the wrong kind of update.

The newest matching update whose title starts with the cycle month is used. Digital signatures are always checked for catalog files and a file that fails the check is deleted. The Update Catalog has no official programming interface, so PatchSync reads its web pages. If Microsoft changes those pages, catalog lookups can break.

## Url

Downloads one fixed link, for example Defender definitions or Edge Enterprise. Redirects are followed. A new file is detected from the server's headers (last-modified time, size or entity tag).

- Download URL: the link.
- Verify the file's digital signature: only accept the file if it has a valid Authenticode signature.
- Signer contains: text the signing certificate's subject must contain, for example Microsoft. Leave it blank to accept any valid signature.

A link that returns a web page instead of a file is rejected with a clear message.

## Web

For software whose download link changes with every version (PuTTY, WinDirStat, TightVNC, KeePass, .NET and so on). PatchSync reads the latest version from a vendor page or API and then builds or finds the link.

- Version page URL: the page or API to read. GitHub release API addresses work well.
- Version regex: a regular expression. Its first capture group is the version number.
- Download link regex: optional. The first capture group (or the whole match) is the link, taken from the same page.
- URL template: used when there is no download link regex. {version} is replaced by the version, and {version_} by the version with dots turned into underscores.

The signature options work as for Url. Web packages are only downloaded again when the vendor's version number changes.

## ClamAV

Mirrors the ClamAV virus definitions with ClamAV's own cvdupdate tool. PatchSync carries its own copy of Python and cvdupdate, so nothing needs installing: the first update unpacks it into your profile (under AppData\Local\PatchSync\tools) and runs it from there. The log names the versions used. Leave Command blank for this. Set Command only to use a different cvdupdate of your own. The databases are kept under Repo\Latest\ClamAV-Databases and nothing is written to your user profile. See the ClamAV and Sheep Dip page for how to use them.

## Office

Builds a customised Office installer with the Office Deployment Tool and your own config.xml, so it is the same every time. See the Customised Office installer page.

## Manual

For downloads that cannot be automated because they need a login or a form (the Omnissa, Broadcom and HYCU portals, for example). The row keeps the link, the folder to save the file in and what to do:

- Download page: the link to open. Click the download arrow on the row to open it in your browser together with the folder.
- Save the file in: Repo\Latest\<Name>. The row shows this folder in Package details.
- Version needed: optional. A file in the folder whose name contains it turns the row green; any other file leaves it amber with "need <version>".
- Notes: anything to remember, such as which login to use.

Click Check for updates after saving the file. PatchSync records its hash like any other download, and the folder is carried across with the rest of the repository.

## Web: a link on a second page

Some vendors link to a page that holds the real, short-lived file link (WinSCP does). Link on that page is a regular expression that finds the real link there. When a page lists several versions, the highest one is used.

## Install switches and the PDQ export

For every type, Install switches is the silent-install command line used for the PDQ Deploy export, and Leave out of the PDQ export hides tools that are not installers. See the PDQ Deploy page.

## Editing config.json by hand

The form edits config.json for you, but the file can also be edited directly while the app is closed. The package fields are Name, Enabled, Type, Query, Include, Exclude, Url, VerifySignature, SignerName, VersionUrl, VersionRegex, DownloadRegex, LinkPageRegex, Command, InstallArgs, PdqSkip, ExpectedHash, HashUrl, ConfigFile, Notes and WantVersion. RepositoryPath and PdqSourcePath sit at the top of the file.

## Choosing the right .NET Framework package

Windows Server 2025 has a single .NET Framework row, Server2025-DotNet-35-481, because it includes .NET Framework 4.8.1 as standard. Windows Server 2022 is different: Microsoft publishes the monthly .NET Framework cumulative update as three separate catalog entries, depending on which Framework versions a server has. The three Server2022-DotNet rows match those entries by their titles:

- Server2022-DotNet-35-48-481: for .NET Framework 3.5, 4.8 and 4.8.1 together.
- Server2022-DotNet-35-48: for .NET Framework 3.5 and 4.8.
- Server2022-DotNet-35-481: for .NET Framework 3.5 and 4.8.1.

You only need the one that matches the servers you patch. Windows Server 2022 includes .NET Framework 4.8 as standard, 3.5 is an optional Windows feature, and 4.8.1 is a separate install. To find out what a server has, run this on it in PowerShell:

    Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP' -Recurse | Get-ItemProperty -Name Version -ErrorAction SilentlyContinue | Select PSChildName, Version

Version numbers starting 4.8.0 mean 4.8, and 4.8.1 or higher (for example 4.8.9xxx) means 4.8.1. A 3.5 entry means the 3.5 feature is installed.

Then keep the matching row switched On and switch the other two off, so you do not download duplicates. If your servers are mixed, the row with all three versions is the usual choice, but click Check for updates first: the list of what is published for the month is the real guide, and a row that finds nothing means Microsoft did not publish that combination this month. Test the update on one server of each kind before rolling it out.
