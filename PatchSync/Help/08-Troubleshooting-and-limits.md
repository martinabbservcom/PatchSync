# Troubleshooting and limits

## Catalog lookups fail or find nothing

- Before Patch Tuesday of the cycle month the status shows that no update is published yet. That is normal.
- The Microsoft Update Catalog has no official programming interface. PatchSync reads its web pages, so a layout change at Microsoft can break the lookup.
- Check the Title must match and Title must not match expressions. A search that is too narrow finds nothing, and one that is too wide may pick the wrong update.

## A link returns "a web page, not a file"

The vendor sent an HTML page, often a download landing page or a block. Use a direct file link, or switch the package to the Web type so PatchSync can find the real link on the page.

## A download is refused or returns 403

Some vendors block generic download clients. ClamAV's content network does, which is why the definitions are mirrored with ClamAV's own cvdupdate tool (built into PatchSync, together with a private copy of Python). PatchSync does not pretend to be a browser.

## Web package says it could not find the version

The vendor page layout has probably changed. Open the page in a browser, look at how the version is written and adjust Version regex. The first capture group must be the version.

## Signature check failed

The file was deleted because its Authenticode signature was missing or not valid, or the signer did not contain the text in Signer contains. Check that the text is right. Some open-source tools are unsigned, and for those turn the signature option off and use the Hash Checked light instead.

## The Hash Checked light is red

The file's hash does not match the expected one. Either the expected hash is for a different version (for example an old pasted hash), or the download is not genuine. Download it again and compare with the vendor's published value before you use the file. Files with a red Hash Checked light are kept out of the PDQ export.

## Downloads that need a login

Software that needs an account to download (for example Broadcom, Omnissa or HYCU) is not supported.

## The window looks wrong or will not start

PatchSync writes PatchSync-crash.log beside the exe if the window cannot start. The log holds the error.

## Limits and responsibility

- PatchSync is provided as is, with no warranty and no liability on Abbserv.com or the authors.
- It is not affiliated with Microsoft, PDQ, ClamAV or any other vendor. Product names and trademarks belong to their owners.
- A signature, a matching hash and a clean virus scan are useful checks, not proof that a file is safe. Test updates before deploying them widely and follow your own import procedures.
