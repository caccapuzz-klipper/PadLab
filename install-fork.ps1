# Installs the PadLab d10fix build over an existing PadLab 0.4.2 installation.
# Run from the extracted release folder (right-click -> Run with PowerShell).
param([switch]$Elevated)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$dest = Join-Path $env:ProgramFiles 'PadLab'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Start-Process powershell -Verb RunAs -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$($MyInvocation.MyCommand.Path)`"", '-Elevated'
    return
}

try {
    if (-not (Test-Path (Join-Path $dest 'D10MotionControl.exe'))) {
        throw "PadLab 0.4.2 non trovato in $dest. Installa prima PadLab 0.4.2 ufficiale. / PadLab 0.4.2 not found in $dest. Install the official PadLab 0.4.2 first."
    }

    $payload = Join-Path $here 'PadLab'
    if (-not (Test-Path (Join-Path $payload 'D10MotionControl.exe'))) {
        throw "Cartella 'PadLab' mancante accanto allo script. / 'PadLab' folder missing next to the script."
    }

    Get-Process | Where-Object { $_.Name -match '^(D10MotionControl|D10MotionService|PadLab\.V5\.Standalone)$' } | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 800

    $backup = Join-Path $dest ('backup-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    New-Item -ItemType Directory -Path $backup | Out-Null
    $files = Get-ChildItem $payload -File
    foreach ($f in $files) {
        $target = Join-Path $dest $f.Name
        if (Test-Path $target) { Copy-Item $target $backup -Force }
        Copy-Item $f.FullName $target -Force
    }

    Write-Host "OK: $($files.Count) file installati / files installed. Backup: $backup" -ForegroundColor Green
}
catch {
    Write-Host "ERRORE / ERROR: $($_.Exception.Message)" -ForegroundColor Red
}

if ($Elevated) { Read-Host 'Premi Invio per chiudere / Press Enter to close' | Out-Null }
