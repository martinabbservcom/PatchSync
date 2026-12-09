# PDQ Deploy export

Click Export to PDQ. PatchSync writes one .xml package file per downloaded installer into Repo\PDQ\<yyyy-MM>\ and opens that folder. In PDQ Deploy use File, Import and choose the files.

PatchSync is not affiliated with PDQ. The export follows the structure of a PDQ Deploy 19 export file. Import a single package first and check it before you rely on the rest.

## Pointing the packages at the right place

The packages need the path to the installers as PDQ Deploy sees it on the air-gapped side, which is often a network share. Set PdqSourcePath in config.json, for example:

    "PdqSourcePath": "\\\\server\\PatchRepo"

If it is empty, the repository path on this machine is used, which only works if PDQ Deploy runs from the same place.

## Silent-install switches

- .msu files use /quiet /norestart
- .msi files use /qn /norestart
- Other installers use the Install switches value from the form, for example /VERYSILENT /NORESTART for KeePass. Leave it blank for the default of the file type.

Always check the switches against the vendor's documentation, because they differ between installers.

## What is left out

- Packages ticked Leave out of the PDQ export, for tools that are not installers such as the Office deployment tool.
- Files that are not installers, such as the ClamAV databases.
- Files whose Hash Checked light is red.

Monthly packages are named with the cycle month, for example Server2022 - KB5012345 (2026-12). Direct and Web packages keep a single stable name so that PDQ Deploy updates the same package.

## Reminder

Test every update on a few machines before deploying widely. PatchSync is provided as is, with no warranty.
