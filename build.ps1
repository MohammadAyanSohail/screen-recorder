# Builds dist\ScreenRecorderSetup.exe. Needs only the .NET 8 SDK (or newer) on 64-bit Windows.
# ffmpeg and Inno Setup are downloaded once into .cache and checked against these checksums.
param([string]$Version = '1.0.0')
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = $PSScriptRoot
$cache = Join-Path $root '.cache'

function Get-Package($name, $url, $sha256) {
    $zip = Join-Path $cache "$name.zip"
    New-Item -ItemType Directory -Force $cache | Out-Null
    if (-not (Test-Path $zip)) { Write-Host "Downloading $name..."; Invoke-WebRequest $url -OutFile $zip -UseBasicParsing }
    if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $sha256) { Remove-Item $zip; throw "The $name download is damaged or has changed. Run the script again." }
    $dir = Join-Path $cache "$name-files"
    if (-not (Test-Path $dir)) { Expand-Archive $zip $dir }
    $dir
}

$ffmpeg = Get-Package 'ffmpeg' 'https://github.com/BtbN/FFmpeg-Builds/releases/download/autobuild-2026-11-30-12-45/ffmpeg-n8.1.3-1018-g945159fc5b-win64-gpl-8.1.zip' '69f58130894c67902d03a475cc3faec8ed621118f803b32a954d430035762264'
$inno = Get-Package 'inno' 'https://api.nuget.org/v3-flatcontainer/tools.innosetup/7.1.1/tools.innosetup.7.1.1.nupkg' '116cc1548c861f2f9bb9aef9b3017ed834e49804b6435853a8b6ba2e8f76ba67'

$app = Join-Path $root 'dist\app'
if (Test-Path $app) { Remove-Item -Recurse -Force $app }
dotnet publish (Join-Path $root 'src') -c Release -r win-x64 --self-contained true -p:Version=$Version -o $app --nologo -v q
if ($LASTEXITCODE) { throw 'The app did not build.' }

Copy-Item (Get-ChildItem $ffmpeg -Recurse -Filter ffmpeg.exe).FullName $app
Copy-Item (Get-ChildItem $ffmpeg -Recurse -Filter LICENSE.txt).FullName (Join-Path $app 'ffmpeg-LICENSE.txt')
Copy-Item (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD-PARTY-NOTICES.md') $app

& (Join-Path $inno 'tools\ISCC.exe') /Qp "/DAppVersion=$Version" (Join-Path $root 'installer\setup.iss')
if ($LASTEXITCODE) { throw 'The installer did not build.' }
Write-Host "Done: $(Join-Path $root 'dist\ScreenRecorderSetup.exe')"
