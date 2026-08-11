[CmdletBinding()]
param(
    [switch]$BuildInstaller
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$projectFile = Join-Path $projectRoot 'src\Evoworks.Control.App\Evoworks.Control.App.csproj'

function Resolve-MsBuild {
    $command = Get-Command msbuild.exe -ErrorAction SilentlyContinue
    if ($null -ne $command) { return $command.Source }

    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $found = @(& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe') | Select-Object -First 1
        if ($found -and (Test-Path -LiteralPath $found)) { return $found }
    }

    $knownPaths = @(
        'C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\MSBuild.exe',
        'C:\Program Files\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe',
        'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe'
    )
    return $knownPaths | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}

$msbuild = Resolve-MsBuild

if ([string]::IsNullOrWhiteSpace($msbuild) -or -not (Test-Path -LiteralPath $msbuild)) {
    throw 'MSBuild was not found. Install Visual Studio Build Tools with the .NET Framework 4.8.1 targeting pack.'
}

& $msbuild $projectFile /t:Rebuild /p:Configuration=Release /p:Platform=AnyCPU /m
if ($LASTEXITCODE -ne 0) { throw 'Application build failed.' }

$outputDirectory = Join-Path $projectRoot 'src\Evoworks.Control.App\bin\Release'
$sourceIcon = Join-Path $projectRoot 'src\Evoworks.Control.App\Assets\EvoworksControl.ico'
$distributionIcon = Join-Path $outputDirectory 'EvoworksControl.ico'
Copy-Item -LiteralPath $sourceIcon -Destination $distributionIcon -Force
$portableExe = Join-Path $projectRoot 'EvoworksControl-Beta.exe'
Copy-Item -LiteralPath (Join-Path $outputDirectory 'EvoworksControl.exe') -Destination $portableExe -Force

$staging = Join-Path $projectRoot 'artifacts\portable'
if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
New-Item -ItemType Directory -Path $staging | Out-Null
Copy-Item -LiteralPath $portableExe -Destination (Join-Path $staging 'EvoworksControl.exe')
Copy-Item -LiteralPath (Join-Path $projectRoot 'README.md') -Destination (Join-Path $staging 'README.md')

$portableZip = Join-Path $projectRoot 'EvoworksControl-Beta-portable.zip'
if (Test-Path -LiteralPath $portableZip) { Remove-Item -LiteralPath $portableZip -Force }
Compress-Archive -Path (Join-Path $staging '*') -DestinationPath $portableZip

if ($BuildInstaller) {
    $isccCandidates = @(
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe',
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )
    $iscc = $isccCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if ($null -eq $iscc) {
        throw 'Inno Setup 6 is required for the installer. Install it, then rerun with -BuildInstaller.'
    }

    $iss = Join-Path $projectRoot 'installer\EvoworksControl.iss'
    & $iscc "/DSourceDir=$outputDirectory" "/DIconFile=$distributionIcon" "/O$projectRoot" '/FEvoworksControl-Beta-Setup' $iss
    if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }
}

Write-Host "Portable executable: $portableExe"
Write-Host "Portable ZIP: $portableZip"
if ($BuildInstaller) { Write-Host "Installer: $(Join-Path $projectRoot 'EvoworksControl-Beta-Setup.exe')" }
