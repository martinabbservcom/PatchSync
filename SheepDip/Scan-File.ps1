<#
.SYNOPSIS
  Scans files or folders with the local ClamAV service (clamd) and records the result.
  Called by the Explorer right-click entry "Scan with ClamAV (Sheep Dip)".

.DESCRIPTION
  For every item scanned this script:
    - shows a pop-up with CLEAN / INFECTED / ERROR,
    - writes a scan record next to the item:   <name>.clamav-scan.txt   (result, SHA256, date, user, ClamAV + definition version)
    - appends a line to <ClamDir>\SheepDip\scan-log.csv
  Exit code: 0 = clean, 1 = infection found, 2 = error (clamd not running, scan error, nothing to scan).
  Infected files are never deleted or moved by this script.

.EXAMPLE
  .\Scan-File.ps1 "D:\incoming\driver.zip"
  .\Scan-File.ps1 "D:\incoming" -NoPopup
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$Path,
    [string]$ClamDir = 'C:\ClamAV',
    [int]$MaxDbAgeDays = 7,        # warn when the virus definitions are older than this
    [switch]$NoPopup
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
Add-Type -AssemblyName System.Windows.Forms

function Show-Box([string]$Text, [string]$Title, [string]$Icon) {
    if (-not $NoPopup) { [void][Windows.Forms.MessageBox]::Show($Text, $Title, 'OK', $Icon) }
}

$clamdscan = Join-Path $ClamDir 'clamdscan.exe'
$conf      = Join-Path $ClamDir 'clamd.conf'
$logDir    = Join-Path $ClamDir 'SheepDip'
$csv       = Join-Path $logDir 'scan-log.csv'

if (-not (Test-Path -LiteralPath $clamdscan)) { Show-Box "ClamAV was not found at $ClamDir." 'Scan failed' 'Error'; exit 2 }
if (-not $Path) { Show-Box 'No file or folder was given to scan.' 'Scan failed' 'Warning'; exit 2 }

# --- ClamAV / definition version (also proves clamd is running) ---
$ver = Invoke-Native $clamdscan @("--config-file=$conf", '--version')
$verOut = $ver.Out
if ($ver.Code -ne 0 -or $verOut -notmatch 'ClamAV') {
    Show-Box ("Cannot talk to the ClamAV service (clamd).`n`nCheck that the 'ClamAV ClamD' service is running.`n`n" + $verOut.Trim()) 'Scan failed' 'Error'
    exit 2
}
$clamVersion = $verOut.Trim()                 # e.g. ClamAV 1.5.5/28206/Wed Dec  9 10:30:00 2026
$dbNote = ''
$parts = $clamVersion.Split('/')
if ($parts.Count -ge 3) {
    $dbDate = [datetime]::MinValue
    $clean = ($parts[2] -replace '\s+', ' ').Trim()
    if ([datetime]::TryParseExact($clean, 'ddd MMM d HH:mm:ss yyyy', [Globalization.CultureInfo]::InvariantCulture, 'None', [ref]$dbDate)) {
        $age = [int]((Get-Date) - $dbDate).TotalDays
        if ($age -gt $MaxDbAgeDays) { $dbNote = "WARNING: virus definitions are $age days old (limit $MaxDbAgeDays). Update them before relying on this scan." }
    }
}

$user = "$env:USERDOMAIN\$env:USERNAME"; $computer = $env:COMPUTERNAME
$overall = 0
$summary = New-Object System.Collections.Generic.List[string]

foreach ($p in $Path) {
    if (-not (Test-Path -LiteralPath $p)) { $summary.Add("NOT FOUND: $p"); $overall = [Math]::Max($overall, 2); continue }
    $item = Get-Item -LiteralPath $p -Force
    $isDir = $item.PSIsContainer
    $target = $item.FullName

    # ClamAV reads the path itself (clamd runs as a service); a folder is scanned recursively.
    $run = Invoke-Native $clamdscan @("--config-file=$conf", '--no-summary', $target)
    $out = $run.Out; $code = $run.Code
    $lines = $out -split "`r?`n" | Where-Object { $_.Trim() }
    $found  = @($lines | Where-Object { $_ -match ' FOUND\s*$' })
    $errors = @($lines | Where-Object { $_ -match ' ERROR\s*$' -or $_ -match '^ERROR' -or $_ -match "can't connect" })

    if ($code -eq 1 -or $found.Count -gt 0) { $result = 'INFECTED'; $level = 1 }
    elseif ($code -ne 0 -or $errors.Count -gt 0) { $result = 'ERROR'; $level = 2 }
    else { $result = 'CLEAN'; $level = 0 }
    $overall = [Math]::Max($overall, $level)

    # --- hashes (every file when a folder is scanned) ---
    $files = if ($isDir) { Get-ChildItem -LiteralPath $target -Recurse -File -Force -ErrorAction SilentlyContinue } else { @($item) }
    $hashes = foreach ($f in $files) {
        try { [pscustomobject]@{ Path = $f.FullName; Size = $f.Length; Hash = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash } }
        catch { [pscustomobject]@{ Path = $f.FullName; Size = $f.Length; Hash = '(could not hash)' } }
    }

    # --- scan record next to the item ---
    $rec = New-Object System.Collections.Generic.List[string]
    $rec.Add('CLAMAV SCAN RECORD'); $rec.Add('==================')
    $rec.Add("Result       : $result")
    $rec.Add("Item         : $target")
    $rec.Add("Type         : $(if ($isDir) { 'Folder (scanned recursively)' } else { 'File' })")
    $rec.Add("Scanned (UTC): $((Get-Date).ToUniversalTime().ToString('yyyy-MM-dd HH:mm:ss'))")
    $rec.Add("Scanned (loc): $((Get-Date).ToString('yyyy-MM-dd HH:mm:ss'))")
    $rec.Add("Scanned by   : $user on $computer")
    $rec.Add("ClamAV       : $clamVersion")
    if ($dbNote) { $rec.Add($dbNote) }
    $rec.Add('')
    if (-not $isDir) { $rec.Add("SHA256       : $($hashes[0].Hash)"); $rec.Add("Size (bytes) : $($hashes[0].Size)") }
    else { $rec.Add("Files scanned : $($hashes.Count)"); $rec.Add(''); $rec.Add('SHA256                                                            Size        Path'); foreach ($h in $hashes) { $rec.Add(('{0}  {1,10}  {2}' -f $h.Hash, $h.Size, $h.Path.Substring($target.Length).TrimStart('\'))) } }
    $rec.Add(''); $rec.Add('ClamAV output:'); foreach ($l in $lines) { $rec.Add("  $l") }
    $rec.Add(''); $rec.Add('A clean result means ClamAV found nothing matching its current definitions. It is not a guarantee that the item is safe.')

    $recordPath = "$target.clamav-scan.txt"
    try { $rec | Set-Content -LiteralPath $recordPath -Encoding UTF8 }
    catch {   # read-only media: keep the record locally instead
        $fallback = Join-Path $logDir 'records'; New-Item -ItemType Directory -Force -Path $fallback | Out-Null
        $recordPath = Join-Path $fallback ((Split-Path $target -Leaf) + '.' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.clamav-scan.txt')
        $rec | Set-Content -LiteralPath $recordPath -Encoding UTF8
    }

    # --- central log (mutex: several Explorer selections can run at once) ---
    New-Item -ItemType Directory -Force -Path $logDir | Out-Null
    $mutex = New-Object System.Threading.Mutex($false, 'Global\PatchSyncSheepDipLog')
    [void]$mutex.WaitOne()
    try {
        [pscustomobject]@{
            Timestamp = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss'); User = $user; Computer = $computer; Item = $target
            Type = $(if ($isDir) { 'Folder' } else { 'File' }); Result = $result
            Detail = ($found + $errors) -join ' | '
            SHA256 = $(if ($isDir) { "($($hashes.Count) files, see record)" } else { $hashes[0].Hash })
            ClamAV = $clamVersion
        } | Export-Csv -LiteralPath $csv -Append -NoTypeInformation -Encoding UTF8
    } finally { $mutex.ReleaseMutex() }

    $name = Split-Path $target -Leaf
    switch ($result) {
        'CLEAN'    { $summary.Add("CLEAN: $name") }
        'INFECTED' { $summary.Add("INFECTED: $name`n    " + (($found | ForEach-Object { $_ -replace '^.*\\', '' }) -join "`n    ")) }
        default    { $summary.Add("ERROR scanning $name`n    " + (($lines | Select-Object -First 3) -join "`n    ")) }
    }
    $summary.Add("    Record: $recordPath")
}

$text = ($summary -join "`n")
if ($dbNote) { $text += "`n`n$dbNote" }
switch ($overall) {
    0 { Show-Box $text 'ClamAV scan: CLEAN' 'Information' }
    1 { Show-Box ($text + "`n`nDo NOT transfer this item. It has not been deleted or moved.") 'ClamAV scan: INFECTED' 'Error' }
    default { Show-Box $text 'ClamAV scan: ERROR' 'Warning' }
}
exit $overall



