<#
.SYNOPSIS
  Maintainer script: builds the self-contained PatchSync.exe, writes its SHA256 file and publishes a GitHub release.
  Not needed to use PatchSync.

.DESCRIPTION
  1. Reads the version from PatchSync\PatchSync.csproj (<Version>) and uses tag v<Version>.
  2. Refuses to continue if the working tree has uncommitted changes or the release already exists.
  3. Publishes a single-file, self-contained win-x64 exe into .\publish and writes PatchSync.exe.sha256
     (the running app verifies this file before it replaces itself during a self-update).
  4. Pushes the branch and creates the release with gh, attaching both files.
  Requires: dotnet SDK, git, and the GitHub CLI (gh) signed in with rights to the repository.

.EXAMPLE
  .\Release.ps1 -Notes "Fixes the catalog search for ..." -DryRun    # build and hash only
  .\Release.ps1 -Notes "Fixes the catalog search for ..."
#>
param(
    [Parameter(Mandatory)][string]$Notes,
    [switch]$DryRun
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$csproj = Get-Content 'PatchSync\PatchSync.csproj' -Raw
if ($csproj -notmatch '<Version>(\d+\.\d+\.\d+)</Version>') { throw 'No <Version>x.y.z</Version> found in PatchSync.csproj' }
$version = $Matches[1]; $tag = "v$version"
Write-Host "Releasing $tag"

if (git status --porcelain) { throw 'Uncommitted changes: commit them first so the tag matches the build.' }
if (-not $DryRun) {
    # gh writes "release not found" to stderr, which Windows PowerShell 5.1 treats as an error under 'Stop'.
    $previous = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    gh release view $tag *> $null
    $exists = ($LASTEXITCODE -eq 0)
    $ErrorActionPreference = $previous
    if ($exists) { throw "Release $tag already exists. Bump <Version> in PatchSync.csproj." }
}

Remove-Item publish -Recurse -Force -ErrorAction SilentlyContinue
dotnet publish PatchSync -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish -nologo
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

$exe = Join-Path $PWD 'publish\PatchSync.exe'
$productVersion = (Get-Item $exe).VersionInfo.ProductVersion
if (-not $productVersion.StartsWith($version)) { throw "Built exe reports $productVersion, expected $version" }
"$((Get-FileHash $exe -Algorithm SHA256).Hash)  PatchSync.exe" | Set-Content 'publish\PatchSync.exe.sha256' -Encoding ASCII -NoNewline
Write-Host ("Built {0} ({1:N1} MB)" -f $productVersion, ((Get-Item $exe).Length / 1MB))

if ($DryRun) { Write-Host 'Dry run: nothing pushed or published.'; return }

git push
if ($LASTEXITCODE -ne 0) { throw 'git push failed' }
$notesFile = Join-Path ([IO.Path]::GetTempPath()) "patchsync-notes-$tag.md"
[IO.File]::WriteAllText($notesFile, $Notes + "`n`n`PatchSync.exe.sha256` is the SHA256 of `PatchSync.exe`. Not affiliated with any vendor or product. MIT licensed, no warranty.`n")
gh release create $tag 'publish\PatchSync.exe' 'publish\PatchSync.exe.sha256' --title "PatchSync $tag" --notes-file $notesFile
if ($LASTEXITCODE -ne 0) { throw 'gh release create failed' }
Remove-Item $notesFile -ErrorAction SilentlyContinue
Write-Host "Done: $tag"
