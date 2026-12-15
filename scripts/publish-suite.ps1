<#
.SYNOPSIS
    Pubblica l'intera Mini-SmartFactory Suite pronta al doppio clic (modalità All-in-One).
.DESCRIPTION
    Genera nella cartella di output (default: C:\Deploy\MiniSmartFactory\Suite):
      - MiniSmartFactory.HmiWpf.exe       (unica finestra da aprire con doppio clic)
      - services\PlcSimulator\...         (avviato automaticamente in background dalla HMI)
      - services\ErpApi\...               (avviato automaticamente in background dalla HMI)
      - services\MesWorker\...            (avviato automaticamente in background dalla HMI)
    Copia automaticamente i tuoi file appsettings.Local.json se presenti localmente.
#>

param(
    [string]$OutputDir = 'C:\Deploy\MiniSmartFactory\Suite'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'

Write-Host "=== Pubblicazione All-in-One Mini-SmartFactory Suite -> $OutputDir ===" -ForegroundColor Cyan

# Assicura che non ci siano vecchie istanze accese che bloccano i file
Stop-Process -Name MiniSmartFactory.HmiWpf,MiniSmartFactory.MesWorker,MiniSmartFactory.PlcSimulator,MiniSmartFactory.ErpApi -Force -ErrorAction SilentlyContinue

$hmiOut = $OutputDir
$plcOut = Join-Path $OutputDir 'services\PlcSimulator'
$erpOut = Join-Path $OutputDir 'services\ErpApi'
$mesOut = Join-Path $OutputDir 'services\MesWorker'

# 1. Pubblica la HMI WPF (entry point principale)
Write-Host "`n[1/4] Pubblicazione MiniSmartFactory.HmiWpf (Single-File WinExe)..." -ForegroundColor Yellow
dotnet publish (Join-Path $repoRoot 'src\MiniSmartFactory.HmiWpf\MiniSmartFactory.HmiWpf.csproj') `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    --disable-build-servers --nologo -v minimal -o $hmiOut
if ($LASTEXITCODE -ne 0) { throw "Publish HmiWpf fallito." }

# 2. Pubblica PlcSimulator in services\PlcSimulator
Write-Host "`n[2/4] Pubblicazione MiniSmartFactory.PlcSimulator..." -ForegroundColor Yellow
dotnet publish (Join-Path $repoRoot 'src\MiniSmartFactory.PlcSimulator\MiniSmartFactory.PlcSimulator.csproj') `
    -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
    --disable-build-servers --nologo -v minimal -o $plcOut
if ($LASTEXITCODE -ne 0) { throw "Publish PlcSimulator fallito." }

# 3. Pubblica ErpApi in services\ErpApi
Write-Host "`n[3/4] Pubblicazione MiniSmartFactory.ErpApi..." -ForegroundColor Yellow
dotnet publish (Join-Path $repoRoot 'src\MiniSmartFactory.ErpApi\MiniSmartFactory.ErpApi.csproj') `
    -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
    --disable-build-servers --nologo -v minimal -o $erpOut
if ($LASTEXITCODE -ne 0) { throw "Publish ErpApi fallito." }

# 4. Pubblica MesWorker in services\MesWorker
Write-Host "`n[4/4] Pubblicazione MiniSmartFactory.MesWorker..." -ForegroundColor Yellow
dotnet publish (Join-Path $repoRoot 'src\MiniSmartFactory.MesWorker\MiniSmartFactory.MesWorker.csproj') `
    -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
    --disable-build-servers --nologo -v minimal -o $mesOut
if ($LASTEXITCODE -ne 0) { throw "Publish MesWorker fallito." }

# 5. Copia appsettings.Local.json locali (se esistenti) nelle rispettive cartelle pubblicate
$localHmiSettings = Join-Path $repoRoot 'src\MiniSmartFactory.HmiWpf\appsettings.Local.json'
if (Test-Path $localHmiSettings) {
    Copy-Item $localHmiSettings (Join-Path $hmiOut 'appsettings.Local.json') -Force
}

$localMesSettings = Join-Path $repoRoot 'src\MiniSmartFactory.MesWorker\appsettings.Local.json'
if (Test-Path $localMesSettings) {
    Copy-Item $localMesSettings (Join-Path $mesOut 'appsettings.Local.json') -Force
}

Write-Host "`n============================================================" -ForegroundColor Green
Write-Host " PUBBLICAZIONE COMPLETATA!" -ForegroundColor Green
Write-Host " Avvia la suite con doppio clic su:" -ForegroundColor Green
Write-Host "   $(Join-Path $hmiOut 'MiniSmartFactory.HmiWpf.exe')" -ForegroundColor White
Write-Host "============================================================" -ForegroundColor Green

