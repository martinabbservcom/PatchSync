# Integrity checks

The Hash Checked light shows whether a downloaded file matches a hash that is known to be correct. This catches corrupted or tampered downloads, and it lets you prove after the transfer that the files are the ones that were checked.

## What the lights mean

- Green: the file's hash matches. The form explains what it was compared with.
- Red: the hash does not match. The file is kept so you can investigate, it is listed in the Log, and it is left out of the PDQ export so a bad file is never handed to PDQ Deploy.
- Amber: the package is downloaded but no published hash could be found to compare it with. Paste one into the form to check it.
- Grey: the package has not been downloaded yet.

This is separate from the digital signature check. A signature proves who published the file. A hash proves the file is the one the publisher listed.

## Where the expected hash comes from

PatchSync looks in this order:

1. A hash you pasted into the form.
2. A checksum page you named, for the Url and Web types.
3. For catalog packages, the SHA-1 hash that Microsoft puts in the download file name, where there is one.

## Pasting a hash yourself

If you cannot see where a vendor publishes the hash, or you have it from another source:

1. Download the package first.
2. Select the row and find the Integrity check strip at the bottom of the Package details form.
3. Paste the hash into Paste hash and click Verify now.

The hash can be MD5, SHA-1, SHA-256 or SHA-512 (the length tells PatchSync which). Prefixes such as SHA256: and spaces or colons between the digits are ignored. If the pasted hash matches, the light turns green and the file counts as verified. If not, it turns red.

A pasted hash belongs to one version of one file. After a new version is downloaded, the old pasted hash no longer matches, and the light turns red until you paste the new one or clear the box.

## Checksum page

For Url and Web packages you can give a vendor page or a small checksum file in the Checksum page box. PatchSync reads it, finds the line that names the downloaded file and uses the hash on it. If the page holds only one hash and no file names, that hash is used. Press Verify now to re-check.

## Checking again later

Verify now hashes the stored files again from disk, so it also detects a file that was changed after download. The manifest.json files record SHA256 hashes of everything downloaded. After moving the repository across the gap you can compare against them with Get-FileHash in PowerShell.

The ClamAV databases are not hash-checked this way. They are verified by the ClamAV tools, as described on the ClamAV and Sheep Dip page.
