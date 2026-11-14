# Baut die eigenständige EXE und daraus das Setup nach dist\Clipfang-Setup-<Version>.exe.
# Voraussetzung: Inno Setup 6 (winget install -e --id JRSoftware.InnoSetup --scope user).
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 nicht gefunden: winget install -e --id JRSoftware.InnoSetup --scope user' }

[xml]$csproj = Get-Content "$root\src\Clipfang.App\Clipfang.App.csproj" -Encoding UTF8
$version = ($csproj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)

dotnet publish "$root\src\Clipfang.App" -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -o "$root\publish"
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish fehlgeschlagen' }

& $iscc "/DAppVersion=$version" "$PSScriptRoot\Clipfang.iss"
if ($LASTEXITCODE -ne 0) { throw 'ISCC fehlgeschlagen' }

Write-Host "Setup: $root\dist\Clipfang-Setup-$version.exe"
