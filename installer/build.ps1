# Builds installer\out\AutoBrightness-Setup-<ver>.exe:
#   the service (.NET Framework 4, in every Windows 10/11), the tray app (self-contained .NET), the engine with the
#   official Python embeddable package and pyserial (both checked against pinned SHA-256), then Inno Setup.
# -Version overrides the csproj version (CI passes the tag's version).
param([string]$Version)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$stage, $dl = "$PSScriptRoot\stage", "$PSScriptRoot\dl"
$PyVer, $PySha = '3.12.10', '4ACBED6DD1C744B0376E3B1CF57CE906F9DC9E95E68824584C8099A63025A3C3'
$SerUrl = 'https://files.pythonhosted.org/packages/07/bc/587a445451b253b285629263eb51c2d8e9bcea4fc97826266d186f96f558/pyserial-3.5-py2.py3-none-any.whl'
$SerSha = 'C4451DB6BA391CA6CA299FB3EC7BAE67A5C55DDE170964C7A14CEEFEC02F2CF0'

function Get-Pinned([string]$Url, [string]$File, [string]$Sha) {
    if (-not (Test-Path $File) -or (Get-FileHash $File -Algorithm SHA256).Hash -ne $Sha) { Invoke-WebRequest $Url -OutFile $File }
    if ((Get-FileHash $File -Algorithm SHA256).Hash -ne $Sha) { Remove-Item $File; throw "SHA-256 mismatch: $Url" }
}

Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $stage, $dl, "$stage\app\pyserial" | Out-Null

# engine: Python + pyserial + the scripts
Get-Pinned "https://www.python.org/ftp/python/$PyVer/python-$PyVer-embed-amd64.zip" "$dl\python.zip" $PySha
Expand-Archive "$dl\python.zip" "$stage\python"
Copy-Item "$stage\python\python.exe" "$stage\python\python3.exe"   # the service starts python3.exe
Get-Pinned $SerUrl "$dl\pyserial.zip" $SerSha
Remove-Item "$dl\pyserial" -Recurse -Force -ErrorAction SilentlyContinue
Expand-Archive "$dl\pyserial.zip" "$dl\pyserial"
Copy-Item "$dl\pyserial\serial" "$stage\app\pyserial\serial" -Recurse
foreach ($f in 'autobright.py', 'frames.py', 'keyevents.ps1') { Copy-Item "$root\tools\$f" "$stage\app\$f" }

# service
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize /target:exe `
    /out:"$stage\AutoBrightnessService.exe" /r:System.ServiceProcess.dll "$root\service\AutoBrightnessService.cs"
if ($LASTEXITCODE) { throw 'service build failed' }

# tray app
[string[]]$ver = if ($Version) { "-p:Version=$Version" } else { @() }
dotnet publish "$root\app" -c Release -r win-x64 --self-contained true -o "$stage\ui" @ver
if ($LASTEXITCODE) { throw 'publish failed' }
Copy-Item "$PSScriptRoot\setup.ps1" "$stage\setup.ps1"

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 not found' }
& $iscc /Q "$PSScriptRoot\AutoBrightness.iss"
if ($LASTEXITCODE) { throw 'ISCC failed' }
Get-ChildItem "$PSScriptRoot\out\*.exe" | Select-Object Name, Length
