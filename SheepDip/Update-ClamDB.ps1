<#
.SYNOPSIS
  Installs new ClamAV virus definitions (main/daily/bytecode .cvd or .cld) from a folder that was carried across
  from the internet-connected PC (the "db" folder PatchSync mirrors with cvdupdate), then reloads clamd.

.DESCRIPTION
  Safety checks before anything is replaced:
    - every file must pass 'sigtool --info' (ClamAV's own signature/format verification, "Verification OK"),
    - SHA256 values are compared with PatchSync's manifest.json when one is found (or given with -Manifest),
    - a definition set older than the one installed is refused unless -Force is used.
  Run from an elevated PowerShell.

.EXAMPLE
  .\Update-ClamDB.ps1 -Source E:\Latest\ClamAV-Databases\db
#>
param(
    [Parameter(Mandatory)][string]$Source,
    [string]$Manifest,
    [string]$ClamDir = 'C:\ClamAV',
    [switch]$Force
)
$ErrorActionPreference = 'Stop'

# Runs a native tool and returns its exit code and combined output. (With $ErrorActionPreference = 'Stop',
# Windows PowerShell 5.1 turns a native program's stderr into a terminating error, so avoid 2>&1 on native calls.)
function Invoke-Native([string]$Exe, [string[]]$Arguments) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo $Exe
    $psi.Arguments = ($Arguments | ForEach-Object {
        if ($_ -match '[\s"]' -or $_ -eq '') { '"' + ($_ -replace '(\\+)$', '$1$1' -replace '"', '\"') + '"' } else { $_ } }) -join ' '
    $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
    $p = [System.Diagnostics.Process]::Start($psi)
    $o = $p.StandardOutput.ReadToEndAsync(); $e = $p.StandardError.ReadToEndAsync(); $p.WaitForExit()
    [pscustomobject]@{ Code = $p.ExitCode; Out = (($o.Result + $e.Result).Trim()) }
}

$id = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $id.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run this from an elevated (Administrator) PowerShell.' }

$sigtool   = Join-Path $ClamDir 'sigtool.exe'
$clamdscan = Join-Path $ClamDir 'clamdscan.exe'
$conf      = Join-Path $ClamDir 'clamd.conf'
$dbDir     = Join-Path $ClamDir 'db'
foreach ($f in $sigtool, $clamdscan) { if (-not (Test-Path $f)) { throw "Not found: $f (is ClamAV extracted to $ClamDir ?)" } }
if (-not (Test-Path -LiteralPath $Source)) { throw "Source folder not found: $Source" }
New-Item -ItemType Directory -Force -Path $dbDir | Out-Null

function Get-DbInfo([string]$file) {
    $o = (Invoke-Native $sigtool @('--info', $file)).Out
    [pscustomobject]@{ Ok = ($o -match 'Verification OK'); Version = $(if ($o -match 'Version:\s*(\d+)') { [int]$Matches[1] } else { -1 }); Output = $o }
}

# optional manifest from PatchSync: <Latest>\manifest.json, with the db folder at <Latest>\ClamAV-Databases\db
if (-not $Manifest) { $guess = Join-Path (Resolve-Path -LiteralPath $Source).Path '..\..\manifest.json'; if (Test-Path $guess) { $Manifest = $guess } }
$expected = @{}
if ($Manifest) {
    $m = Get-Content -LiteralPath $Manifest -Raw | ConvertFrom-Json
    if ($m.'ClamAV-Databases') { foreach ($f in $m.'ClamAV-Databases'.Files) { $expected[(Split-Path $f.File -Leaf).ToLower()] = $f.SHA256 } }
    Write-Host "Using manifest: $Manifest"
} else { Write-Warning 'No manifest.json found: SHA256 transfer check skipped (sigtool verification still runs).' }

$names = 'main', 'daily', 'bytecode'
$plan = @()
foreach ($n in $names) {
    $src = Get-ChildItem -LiteralPath $Source -File | Where-Object { $_.Name -in "$n.cvd", "$n.cld" } | Sort-Object Name | Select-Object -First 1
    if (-not $src) { throw "Missing $n.cvd / $n.cld in $Source" }
    $new = Get-DbInfo $src.FullName
    if (-not $new.Ok) { throw "$($src.Name) failed ClamAV verification:`n$($new.Output)" }
    if ($expected.ContainsKey($src.Name.ToLower())) {
        $h = (Get-FileHash -LiteralPath $src.FullName -Algorithm SHA256).Hash
        if ($h -ne $expected[$src.Name.ToLower()]) { throw "$($src.Name) does not match the SHA256 in the manifest. Re-copy it from the connected PC." }
    }
    $cur = Get-ChildItem -LiteralPath $dbDir -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -in "$n.cvd", "$n.cld" } |
           ForEach-Object { Get-DbInfo $_.FullName } | Sort-Object Version -Descending | Select-Object -First 1
    $curV = if ($cur) { $cur.Version } else { -1 }
    if ($new.Version -lt $curV -and -not $Force) { throw "$($src.Name) is version $($new.Version) but version $curV is installed. Use -Force to downgrade." }
    $plan += [pscustomobject]@{ Name = $n; File = $src; NewVersion = $new.Version; OldVersion = $curV }
}

foreach ($p in $plan) {
    if ($p.NewVersion -eq $p.OldVersion) { Write-Host ("{0,-9} already at version {1}" -f $p.Name, $p.NewVersion); continue }
    $tmp = Join-Path $dbDir ($p.File.Name + '.new')
    Copy-Item -LiteralPath $p.File.FullName -Destination $tmp -Force
    Get-ChildItem -LiteralPath $dbDir -File | Where-Object { $_.Name -in "$($p.Name).cvd", "$($p.Name).cld" } | Remove-Item -Force
    Move-Item -LiteralPath $tmp -Destination (Join-Path $dbDir $p.File.Name) -Force
    Write-Host ("{0,-9} {1} -> {2}" -f $p.Name, $p.OldVersion, $p.NewVersion)
}

# tell the running service to load the new definitions
$svc = Get-CimInstance Win32_Service | Where-Object { $_.PathName -like '*clamd.exe*' } | Select-Object -First 1
if ($svc -and $svc.State -eq 'Running') {
    if ((Invoke-Native $clamdscan @("--config-file=$conf", '--reload')).Code -ne 0) { Write-Warning 'Reload request failed; restarting the service.'; Restart-Service -Name $svc.Name }
} elseif ($svc) { Write-Warning "Service '$($svc.Name)' is not running. Start it with: Start-Service '$($svc.Name)'" }
else { Write-Warning 'The clamd service is not installed yet (run Install-SheepDip.ps1).' }

Start-Sleep -Seconds 3
Write-Host ('Now running: ' + (Invoke-Native $clamdscan @("--config-file=$conf", '--version')).Out)


