<#
.SYNOPSIS
  Maintainer script: builds the private Python + cvdupdate bundle that PatchSync embeds, using the latest versions of both.
  Not needed to use PatchSync.

.DESCRIPTION
  PatchSync mirrors the ClamAV virus databases with ClamAV's cvdupdate tool, which is a Python program. So that no machine
  has to have Python installed, the app carries its own copy: python.org's embeddable Python plus cvdupdate and its packages.

  This script (run by Release.ps1 before every release):
    1. finds the latest stable Python that has a Windows embeddable build, and the latest cvdupdate on PyPI;
    2. compares them with Tools\bundle.json and skips the rebuild when both are current (and the bundle is under 30 days old);
    3. otherwise downloads that Python, checks python.exe carries a valid Python Software Foundation signature,
       installs cvdupdate into it with pip, smoke-tests it and writes Tools\cvdupdate-bundle.zip and Tools\bundle.json.
  The zip is a build product (not committed); bundle.json records what was embedded.
  Requires: a normal Python with pip on this machine (only used to download the packages), and internet access.

.EXAMPLE
  .\Tools\Build-Tools.ps1              # build if anything is out of date
  .\Tools\Build-Tools.ps1 -CheckOnly   # just report; exit code 1 if the bundle is out of date
  .\Tools\Build-Tools.ps1 -Force       # rebuild regardless
#>
param([switch]$CheckOnly, [switch]$Force)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = $PSScriptRoot
$zipPath = Join-Path $root 'cvdupdate-bundle.zip'
$jsonPath = Join-Path $root 'bundle.json'
$work = Join-Path $root 'build'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

# --- latest cvdupdate on PyPI
$latestCvd = (Invoke-RestMethod 'https://pypi.org/pypi/cvdupdate/json').info.version

# --- latest stable Python with a Windows embeddable zip (security-only releases of old branches have none)
$rel = Invoke-RestMethod 'https://www.python.org/api/v2/downloads/release/?is_published=true&pre_release=false&version=3&limit=500'
$versions = $rel | ForEach-Object { if ($_.name -match '^Python (\d+\.\d+\.\d+)$') { [version]$Matches[1] } } | Sort-Object -Descending -Unique
$latestPy = $null
foreach ($v in $versions) {
    $url = "https://www.python.org/ftp/python/$v/python-$v-embed-amd64.zip"
    try { $r = Invoke-WebRequest $url -Method Head -UseBasicParsing; if ($r.StatusCode -eq 200) { $latestPy = $v.ToString(); $pyUrl = $url; break } } catch { }
}
if (-not $latestPy) { throw 'Could not find a Python release with an embeddable Windows build.' }

$have = if (Test-Path $jsonPath) { Get-Content $jsonPath -Raw | ConvertFrom-Json } else { $null }
$fresh = $have -and (Test-Path $zipPath) -and $have.python -eq $latestPy -and $have.cvdupdate -eq $latestCvd -and
         (([datetime]::UtcNow - [datetime]$have.built).TotalDays -lt 30)
Write-Host ("Latest: Python {0}, cvdupdate {1}.  Embedded: {2}" -f $latestPy, $latestCvd, $(if ($have) { "Python $($have.python), cvdupdate $($have.cvdupdate) (built $($have.built))" } else { 'nothing' }))
if ($fresh -and -not $Force) { Write-Host 'The embedded tools are current.'; return }
if ($CheckOnly) { Write-Host 'The embedded tools are OUT OF DATE (run Tools\Build-Tools.ps1).'; exit 1 }

# --- build
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $work | Out-Null
$py = Join-Path $work 'python'
$pyZip = Join-Path $work 'python-embed.zip'
Write-Host "Downloading Python $latestPy (embeddable) ..."
Invoke-WebRequest $pyUrl -OutFile $pyZip -UseBasicParsing
Expand-Archive $pyZip $py

$sig = Get-AuthenticodeSignature (Join-Path $py 'python.exe')
if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'Python Software Foundation') {
    throw "python.exe is not signed by the Python Software Foundation ($($sig.Status): $($sig.SignerCertificate.Subject))."
}

$mm = ([version]$latestPy); $mm = "$($mm.Major).$($mm.Minor)"
$site = Join-Path $py 'Lib\site-packages'
New-Item -ItemType Directory $site | Out-Null
Write-Host "Installing cvdupdate $latestCvd and its packages ..."
& python -m pip install --disable-pip-version-check --quiet --target $site --only-binary=:all: --platform win_amd64 `
    --python-version $mm --implementation cp --upgrade "cvdupdate==$latestCvd"
if ($LASTEXITCODE -ne 0) { throw 'pip could not install cvdupdate for the embeddable Python.' }
Remove-Item (Join-Path $site 'bin') -Recurse -Force -ErrorAction SilentlyContinue
Get-ChildItem $site -Recurse -Directory -Filter '__pycache__' | Remove-Item -Recurse -Force

# the embeddable Python ignores PYTHONPATH and site: its ._pth file lists the search path
$pth = Get-ChildItem $py -Filter 'python*._pth' | Select-Object -First 1
$lines = Get-Content $pth.FullName | Where-Object { $_ -notmatch '^\s*#?\s*import site' }
Set-Content $pth.FullName (@($lines) + 'Lib\site-packages' + 'import site') -Encoding ascii

# smoke test: the module starts and its dependencies import
$exe = Join-Path $py 'python.exe'
& $exe -c "import cvdupdate, requests, dns.resolver, colorlog, certifi; print('imports ok')"
if ($LASTEXITCODE -ne 0) { throw 'The embedded Python could not import cvdupdate.' }
$ver = (& $exe -c "import importlib.metadata as m; print(m.version('cvdupdate'))").Trim()
if ($ver -ne $latestCvd) { throw "Embedded cvdupdate is $ver, expected $latestCvd." }
& $exe -m cvdupdate --help *> $null
if ($LASTEXITCODE -ne 0) { throw 'python -m cvdupdate does not run.' }

Remove-Item $zipPath -Force -ErrorAction SilentlyContinue
Compress-Archive -Path (Join-Path $py '*') -DestinationPath $zipPath -CompressionLevel Optimal
$info = [ordered]@{ python = $latestPy; cvdupdate = $latestCvd; built = [datetime]::UtcNow.ToString('s') }
$info | ConvertTo-Json | Set-Content $jsonPath -Encoding ascii
Remove-Item $work -Recurse -Force
Write-Host ("Built {0} ({1:N1} MB): Python {2}, cvdupdate {3}" -f $zipPath, ((Get-Item $zipPath).Length / 1MB), $latestPy, $latestCvd)
