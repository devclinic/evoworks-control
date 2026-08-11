[CmdletBinding()]
param(
    [switch]$RequireWiredEvo80,
    [switch]$TestStartupIntegration,
    [switch]$SkipInstallerChecks,
    [switch]$SkipLiveDeviceChecks
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$portableExe = Join-Path $projectRoot 'EvoworksControl-Beta.exe'
$portableZip = Join-Path $projectRoot 'EvoworksControl-Beta-portable.zip'
$installer = Join-Path $projectRoot 'EvoworksControl-Beta-Setup.exe'
$releaseExe = Join-Path $projectRoot 'src\Evoworks.Control.App\bin\Release\EvoworksControl.exe'

function Assert-Condition {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw "CHECK FAILED: $Message" }
    Write-Host "PASS: $Message"
}

function Remove-TestDirectory {
    param([string]$Path)
    for ($attempt = 1; $attempt -le 8; $attempt++) {
        if (-not (Test-Path -LiteralPath $Path)) { return }
        try {
            Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop
            return
        }
        catch {
            if ($attempt -eq 8) { throw }
            Start-Sleep -Milliseconds 350
        }
    }
}

$artifactsToCheck = @($portableExe, $portableZip, $releaseExe)
if (-not $SkipInstallerChecks) { $artifactsToCheck += $installer }
foreach ($artifact in $artifactsToCheck) {
    Assert-Condition (Test-Path -LiteralPath $artifact) ("Artifact exists: " + (Split-Path -Leaf $artifact))
}

$version = (Get-Item -LiteralPath $portableExe).VersionInfo.FileVersion
Assert-Condition ($version -eq '0.1.0.11') 'Portable executable has the beta file version.'

$appSource = Get-Content -LiteralPath (Join-Path $projectRoot 'src\Evoworks.Control.App\App.xaml.cs') -Raw
$windowSource = Get-Content -LiteralPath (Join-Path $projectRoot 'src\Evoworks.Control.App\MainWindow.xaml.cs') -Raw
$windowMarkup = Get-Content -LiteralPath (Join-Path $projectRoot 'src\Evoworks.Control.App\MainWindow.xaml') -Raw
Assert-Condition ($appSource -match 'DispatcherUnhandledException') 'UI-thread exception recovery is registered.'
Assert-Condition ($appSource -match 'UnobservedTaskException') 'Background-task exception logging is registered.'
Assert-Condition ($windowSource -match 'ShouldMinimizeToTrayOnClose') 'Close behaviour is explicitly controlled by the installed companion.'
Assert-Condition ($windowMarkup -match 'CRASH &amp; DIAGNOSTIC LOGS') 'The styled local log viewer is present.'

if (-not $SkipInstallerChecks) {
    $installerSource = Get-Content -LiteralPath (Join-Path $projectRoot 'installer\EvoworksControl.iss') -Raw
    Assert-Condition ($installerSource -match 'CurrentVersion\\Run') 'Installer declares a current-user sign-in startup entry.'
    Assert-Condition ($installerSource -match '--startup') 'Installer starts the installed companion in tray mode.'
    Assert-Condition ($installerSource -match 'uninsdeletevalue') 'Uninstall removes the sign-in startup entry.'
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($portableZip)
try {
    $entries = @($archive.Entries | ForEach-Object { $_.FullName })
    Assert-Condition ($entries.Count -eq 2) 'Portable ZIP contains only the app and README.'
    Assert-Condition ($entries -contains 'EvoworksControl.exe') 'Portable ZIP contains the executable.'
    Assert-Condition ($entries -contains 'README.md') 'Portable ZIP contains the README.'
    Assert-Condition (-not ($entries -contains 'installed.flag')) 'Portable ZIP cannot enable installed tray/startup behaviour.'
}
finally {
    $archive.Dispose()
}

if ($SkipLiveDeviceChecks) {
    Write-Host 'PASS: Live HID smoke test was skipped by request.'
}
elseif ($PSVersionTable.PSEdition -ne 'Desktop') {
    Assert-Condition (-not $RequireWiredEvo80) 'Live HID smoke test was skipped because Windows PowerShell is required for .NET Framework device probing.'
}
else {
    [void][Reflection.Assembly]::LoadFrom($releaseExe)
    $detector = New-Object Evoworks.Control.Services.DeviceDetector
    $devices = @($detector.Scan())
    $wired = $devices | Where-Object { $_.IsWiredConfigurationEligible } | Select-Object -First 1
    if ($null -eq $wired) {
        Assert-Condition (-not $RequireWiredEvo80) 'No direct wired EVO80 is attached; live HID smoke test was skipped.'
    }
    else {
        $via = New-Object Evoworks.Control.Services.ViaProtocol
        $handshake = $via.TryHandshake($wired)
        Assert-Condition $handshake.IsSuccess ('Direct wired EVO80 VIA handshake succeeds (protocol ' + $handshake.ProtocolVersion + ').')
    }
}

if ($TestStartupIntegration) {
    # A prior interrupted test can leave only this script's uniquely named
    # disposable folder behind. Clear those folders before creating a fresh one.
    Get-ChildItem -LiteralPath $env:TEMP -Directory -Filter 'evoworks-beta-startup-*' -ErrorAction SilentlyContinue |
        ForEach-Object { Remove-TestDirectory $_.FullName }

    $testRoot = Join-Path $env:TEMP ('evoworks-beta-startup-' + [Guid]::NewGuid().ToString('N'))
    $first = $null
    $second = $null
    $previousTestInstance = $env:EVOWORKS_CONTROL_TEST_INSTANCE
    try {
        # Do not interfere with a real installed companion already running on
        # the developer's desktop. Both test processes inherit this unique
        # scope, while normal user launches keep the app-wide single-instance
        # name.
        $env:EVOWORKS_CONTROL_TEST_INSTANCE = [Guid]::NewGuid().ToString('N')
        New-Item -ItemType Directory -Path $testRoot | Out-Null
        Copy-Item -LiteralPath $releaseExe -Destination (Join-Path $testRoot 'EvoworksControl.exe')
        Copy-Item -LiteralPath (Join-Path $projectRoot 'installer\installed.flag') -Destination (Join-Path $testRoot 'installed.flag')
        Copy-Item -LiteralPath (Join-Path $projectRoot 'src\Evoworks.Control.App\bin\Release\Definitions') -Destination (Join-Path $testRoot 'Definitions') -Recurse

        $first = Start-Process -FilePath (Join-Path $testRoot 'EvoworksControl.exe') -ArgumentList '--startup' -PassThru
        Start-Sleep -Milliseconds 1200
        $first.Refresh()
        Assert-Condition (-not $first.HasExited) 'Installed startup copy remains running in the background.'
        Assert-Condition ($first.MainWindowHandle -eq [IntPtr]::Zero) 'Installed startup copy does not show a main window.'

        $second = Start-Process -FilePath (Join-Path $testRoot 'EvoworksControl.exe') -PassThru
        Assert-Condition ($second.WaitForExit(5000)) 'A second launch hands activation to the existing companion and exits.'
        $windowRestored = $false
        for ($attempt = 1; $attempt -le 12; $attempt++) {
            Start-Sleep -Milliseconds 250
            $first.Refresh()
            if ($first.MainWindowHandle -ne [IntPtr]::Zero) {
                $windowRestored = $true
                break
            }
        }
        Assert-Condition (-not $first.HasExited) 'The original companion remains available after activation.'
        Assert-Condition $windowRestored 'A normal launch brings the existing companion window forward.'
    }
    finally {
        foreach ($process in @($second, $first)) {
            if ($process -ne $null -and -not $process.HasExited) {
                Stop-Process -Id $process.Id -Force
                try { Wait-Process -Id $process.Id -Timeout 5 -ErrorAction Stop }
                catch { }
            }
        }
        if ($null -eq $previousTestInstance) {
            Remove-Item Env:EVOWORKS_CONTROL_TEST_INSTANCE -ErrorAction SilentlyContinue
        }
        else {
            $env:EVOWORKS_CONTROL_TEST_INSTANCE = $previousTestInstance
        }
        Remove-TestDirectory $testRoot
    }
}

Write-Host 'All requested beta checks passed.'
