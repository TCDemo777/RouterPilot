[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$projectPath = Join-Path $repoRoot 'RouterPilot\RouterPilot.csproj'
$developmentOutput = Join-Path $repoRoot 'RouterPilot\bin\DevelopmentValidation'
$developmentExe = Join-Path $developmentOutput 'RouterPilot.exe'

if (-not (Test-Path -LiteralPath $projectPath -PathType Leaf)) {
    throw "RouterPilot project was not found at '$projectPath'."
}

function Get-RouterPilotProcesses {
    @(Get-CimInstance Win32_Process -Filter "name = 'RouterPilot.exe'" -ErrorAction SilentlyContinue)
}

function Show-RouterPilotProcesses {
    param([object[]] $Processes)

    foreach ($process in $Processes) {
        $path = if ([string]::IsNullOrWhiteSpace($process.ExecutablePath)) { '<path unavailable>' } else { $process.ExecutablePath }
        $isInstalled = $path.StartsWith((Join-Path $env:ProgramFiles 'RouterPilot'), [StringComparison]::OrdinalIgnoreCase)
        $kind = if ($isInstalled) { 'INSTALLED' } else { 'EXISTING INSTANCE' }
        Write-Host ("  {0}: PID {1}  {2}" -f $kind, $process.ProcessId, $path) -ForegroundColor Yellow
    }
}

function Stop-ForExistingInstance {
    param([object[]] $Processes)

    if ($Processes.Count -eq 0) { return }
    Write-Host 'Development launch refused because the shared single-instance mutex may be held.' -ForegroundColor Red
    Show-RouterPilotProcesses -Processes $Processes
    Write-Host 'Close RouterPilot from its normal window or tray menu, then confirm no RouterPilot.exe process remains.'
    Write-Host 'This script does not terminate processes or fall back to the installed executable.'
    exit 3
}

Write-Host "Repository: $repoRoot"
Write-Host "Canonical Debug output: $developmentOutput"

# Check before rebuilding: a running instance may hold files in the shared
# development output as well as the application-wide single-instance mutex.
Stop-ForExistingInstance -Processes (Get-RouterPilotProcesses)

$startedAt = [DateTime]::UtcNow
Write-Host 'Building the current working tree (Debug, Rebuild)...'
& dotnet build $projectPath -c Debug --no-restore -v:minimal -t:Rebuild "-p:OutDir=$developmentOutput\"
if ($LASTEXITCODE -ne 0) {
    Write-Error "Debug build failed with exit code $LASTEXITCODE. No executable will be launched."
    exit $LASTEXITCODE
}

if (-not (Test-Path -LiteralPath $developmentExe -PathType Leaf)) {
    throw "Build succeeded but the expected development executable is missing: '$developmentExe'."
}

$builtExe = Get-Item -LiteralPath $developmentExe
if ($builtExe.LastWriteTimeUtc -lt $startedAt.AddSeconds(-2)) {
    throw "The expected executable was not refreshed by this build: '$developmentExe'. Refusing to launch a potentially stale binary."
}
$developmentExe = $builtExe.FullName
Write-Host "Built executable: $developmentExe"
Write-Host "Build timestamp (UTC): $($builtExe.LastWriteTimeUtc.ToString('O'))"

# RouterPilot uses Local\RouterPilot.SingleInstance in both production and
# Debug and shares settings, credentials and scheduled work. Never start a
# second copy, even if it appears to be another development build.
Stop-ForExistingInstance -Processes (Get-RouterPilotProcesses)

# Recheck immediately before launch to catch a process that appeared during build.
Stop-ForExistingInstance -Processes (Get-RouterPilotProcesses)

$launched = Start-Process -FilePath $developmentExe -WorkingDirectory $developmentOutput -PassThru
Write-Host "Started development PID $($launched.Id); verifying process path and visible window..."

if (-not ('RouterPilotDevelopmentWindowCheck' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class RouterPilotDevelopmentWindowCheck
{
    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);
}
'@
}

$verified = $false
$actualPath = $null
$windowTitle = $null
$deadline = [DateTime]::UtcNow.AddSeconds(30)
while ([DateTime]::UtcNow -lt $deadline) {
    $processInfo = Get-CimInstance Win32_Process -Filter "ProcessId = $($launched.Id)" -ErrorAction SilentlyContinue
    if ($null -eq $processInfo) {
        Start-Sleep -Milliseconds 500
        continue
    }

    $actualPath = $processInfo.ExecutablePath
    $process = Get-Process -Id $launched.Id -ErrorAction SilentlyContinue
    if ($null -ne $process -and $process.MainWindowHandle -ne [IntPtr]::Zero) {
        $windowTitle = $process.MainWindowTitle
        $windowVisible = [RouterPilotDevelopmentWindowCheck]::IsWindowVisible($process.MainWindowHandle)
        if ($actualPath -eq $developmentExe -and $windowVisible -and $windowTitle -like '*RouterPilot*DEVELOPMENT*') {
            $verified = $true
            break
        }
    }
    Start-Sleep -Milliseconds 500
}

if (-not $verified) {
    Write-Host 'Development runtime verification failed.' -ForegroundColor Red
    Write-Host "Expected path: $developmentExe"
    Write-Host "Actual PID path: $actualPath"
    Write-Host "Window title: $windowTitle"
    if ($null -eq (Get-CimInstance Win32_Process -Filter "ProcessId = $($launched.Id)" -ErrorAction SilentlyContinue)) {
        Write-Host 'The launched process exited before a visible development window could be verified.'
    }
    Write-Host 'Do not perform visual or functional validation against this process.' -ForegroundColor Red
    exit 4
}

Write-Host 'DEVELOPMENT LAUNCH VERIFIED' -ForegroundColor Green
Write-Host "Process ID: $($launched.Id)"
Write-Host "Executable: $actualPath"
Write-Host "Visible window: $windowTitle"
