<#
.SYNOPSIS
  One-time setup of ClamAV on the Sheep Dip PC: config, definitions, the clamd Windows service and the
  Explorer right-click entry "Scan with ClamAV (Sheep Dip)".
  Run from an elevated PowerShell, from the folder that contains this script, Scan-File.ps1 and Update-ClamDB.ps1.

.EXAMPLE
  .\Install-SheepDip.ps1 -DbSource E:\Direct\ClamAV-Databases\db
  .\Install-SheepDip.ps1 -Uninstall
#>
param(
    [string]$ClamDir = 'C:\ClamAV',     # folder the ClamAV Windows .zip was extracted into (clamd.exe must be directly inside)
    [string]$DbSource,                  # definitions folder carried across from the connected PC (needed on first install)
    [switch]$Uninstall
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

$clamd   = Join-Path $ClamDir 'clamd.exe'
$kitDir  = Join-Path $ClamDir 'SheepDip'
$scan    = Join-Path $kitDir 'Scan-File.ps1'
$verbs   = 'HKLM\SOFTWARE\Classes\*\shell\ClamAVScan', 'HKLM\SOFTWARE\Classes\Directory\shell\ClamAVScan'

function Get-ClamService { Get-CimInstance Win32_Service | Where-Object { $_.PathName -like '*clamd.exe*' } | Select-Object -First 1 }

if ($Uninstall) {
    foreach ($v in $verbs) { [void](Invoke-Native reg.exe @('delete', $v, '/f')) }
    $svc = Get-ClamService
    if ($svc) { Stop-Service -Name $svc.Name -Force -ErrorAction SilentlyContinue; [void](Invoke-Native $clamd @('--uninstall-service')) }
    Write-Host 'Removed the right-click entries and the clamd service. ClamAV files, definitions and scan logs were left in place.'
    return
}

if (-not (Test-Path $clamd)) { throw "clamd.exe not found in $ClamDir. Extract the ClamAV Windows .zip so that clamd.exe is directly inside $ClamDir." }

# 1. folders and kit scripts
foreach ($d in 'db', 'logs', 'SheepDip') { New-Item -ItemType Directory -Force -Path (Join-Path $ClamDir $d) | Out-Null }
foreach ($f in 'Scan-File.ps1', 'Update-ClamDB.ps1') {
    $src = Join-Path $PSScriptRoot $f
    if (-not (Test-Path $src)) { throw "$f must be in the same folder as this script." }
    Copy-Item $src (Join-Path $kitDir $f) -Force
}

# 2. clamd.conf (local-only TCP; large-file limits raised and oversize files reported instead of silently skipped)
$conf = Join-Path $ClamDir 'clamd.conf'
if (Test-Path $conf) { Copy-Item $conf "$conf.bak-$(Get-Date -Format yyyyMMddHHmmss)" }
@"
# Written by PatchSync Install-SheepDip.ps1
DatabaseDirectory "$ClamDir\db"
LogFile "$ClamDir\logs\clamd.log"
LogTime yes
LogVerbose no
TCPSocket 3310
TCPAddr 127.0.0.1
MaxThreads 4
StreamMaxLength 4000M
MaxFileSize 2000M
MaxScanSize 4000M
AlertExceedsMax yes
ScanArchive yes
ScanPDF yes
ScanOLE2 yes
ScanHTML yes
"@ | Set-Content -Path $conf -Encoding ASCII

# 3. definitions (clamd will not start without them)
if ($DbSource) { & (Join-Path $kitDir 'Update-ClamDB.ps1') -Source $DbSource -ClamDir $ClamDir }
$haveDb = @('main', 'daily', 'bytecode') | ForEach-Object { Get-ChildItem (Join-Path $ClamDir 'db') -Include "$_.cvd", "$_.cld" -Recurse -ErrorAction SilentlyContinue } | Measure-Object
if ($haveDb.Count -lt 3) { throw "No virus definitions in $ClamDir\db. Re-run with -DbSource <folder containing main.cvd, daily.cvd, bytecode.cvd>." }

# 4. Windows service (clamd reads clamd.conf from its own folder)
$svc = Get-ClamService
if (-not $svc) { [void](Invoke-Native $clamd @('--install-service')); Start-Sleep -Seconds 2; $svc = Get-ClamService }
if (-not $svc) { throw 'clamd --install-service did not create a service.' }
Set-Service -Name $svc.Name -StartupType Automatic
if ($svc.State -ne 'Running') { Start-Service -Name $svc.Name }
Write-Host "Service '$($svc.Name)' is installed, set to start automatically and running."

# 5. Explorer right-click entry (Windows 11: under 'Show more options', or Shift+right-click)
$cmd = "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$scan`" `"%1`""
foreach ($v in $verbs) {
    [void](Invoke-Native reg.exe @('add', $v, '/ve', '/d', 'Scan with ClamAV (Sheep Dip)', '/f'))
    $r = Invoke-Native reg.exe @('add', "$v\command", '/ve', '/d', $cmd, '/f')
    if ($r.Code -ne 0) { throw "Could not add the right-click entry: $($r.Out)" }
}
Write-Host 'Added "Scan with ClamAV (Sheep Dip)" to the right-click menu for files and folders.'
Write-Host ('Version: ' + (Invoke-Native (Join-Path $ClamDir 'clamdscan.exe') @("--config-file=$conf", '--version')).Out)


