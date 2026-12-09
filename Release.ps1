<#
.SYNOPSIS
  Maintainer script: builds the self-contained PatchSync.exe, writes its SHA256 file and publishes a GitHub release.
  Not needed to use PatchSync.

.DESCRIPTION
  1. Reads the version from PatchSync\PatchSync.csproj (<Version>) and uses tag v<Version>.
  2. Refuses to continue if the working tree has uncommitted changes or the release already exists.
  3. Runs Tools\Build-Tools.ps1 first, which updates the embedded Python + cvdupdate if newer ones exist (a changed
     Tools\bundle.json then has to be committed before the release can continue).
  3b. Publishes a single-file, self-contained win-x64 exe into .\publish and writes PatchSync.exe.sha256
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

# Native tools (git, gh) write progress to stderr, which Windows PowerShell 5.1 treats as an error under 'Stop'.
# Runs the tool with errors relaxed, discards its output and returns its exit code.
function Invoke-Tool {
    $prev = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { & $args[0] $args[1..($args.Count - 1)] *> $null; return $LASTEXITCODE }
    finally { $ErrorActionPreference = $prev }
}

$csproj = Get-Content 'PatchSync\PatchSync.csproj' -Raw
if ($csproj -notmatch '<Version>(\d+\.\d+\.\d+)</Version>') { throw 'No <Version>x.y.z</Version> found in PatchSync.csproj' }
$version = $Matches[1]; $tag = "v$version"
Write-Host "Releasing $tag"

# The app embeds its own Python + cvdupdate: make sure they are the latest before every release (rebuilds only when something is newer).
& (Join-Path $PSScriptRoot 'Tools\Build-Tools.ps1')
$tools = Get-Content (Join-Path $PSScriptRoot 'Tools\bundle.json') -Raw | ConvertFrom-Json
Write-Host "Built-in tools: Python $($tools.python), cvdupdate $($tools.cvdupdate)"

if (git status --porcelain) { throw 'Uncommitted changes: commit them first so the tag matches the build.' }
if (-not $DryRun) {
    $exists = ((Invoke-Tool gh release view $tag) -eq 0)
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

if ((Invoke-Tool git push) -ne 0) { throw 'git push failed' }
$notesFile = Join-Path ([IO.Path]::GetTempPath()) "patchsync-notes-$tag.md"
$footer = "Built-in tools for the ClamAV mirror: Python $($tools.python), cvdupdate $($tools.cvdupdate).`n`n" + '`PatchSync.exe.sha256` is the SHA256 of `PatchSync.exe`. Not affiliated with any vendor or product. MIT licensed, no warranty.'
[IO.File]::WriteAllText($notesFile, $Notes + "`n`n" + $footer + "`n")
if ((Invoke-Tool gh release create $tag 'publish\PatchSync.exe' 'publish\PatchSync.exe.sha256' --title "PatchSync $tag" --notes-file $notesFile) -ne 0) { throw 'gh release create failed' }
Remove-Item $notesFile -ErrorAction SilentlyContinue
Write-Host "Done: $tag"

