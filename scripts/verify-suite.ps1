<#
.SYNOPSIS
    Collaudo automatico end-to-end (non distruttivo) della Mini-SmartFactory Suite.
.DESCRIPTION
    Esegue build Release dell'intera soluzione, self-test Modbus TCP (PlcSimulator),
    self-test Delta/Reset/Rollover e Webhook HTTP (MesWorker), verifica live HTTP
    degli endpoint ErpApi e validazione sintattica di n8n/docker-compose.yml.
#>

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$solutionPath = Join-Path $repoRoot 'Mini-SmartFactory Suite.slnx'

$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'

function Write-Step([string]$Title) {
    Write-Host ""
    Write-Host "============================================================" -ForegroundColor Cyan
    Write-Host " $Title" -ForegroundColor Cyan
    Write-Host "============================================================" -ForegroundColor Cyan
}

# 1. Build Release dell'intera soluzione
Write-Step "1/6 - Build Release soluzione Mini-SmartFactory Suite"
dotnet build $solutionPath -c Release --no-restore --disable-build-servers --nologo -v minimal
if ($LASTEXITCODE -ne 0) {
    throw "Build Release fallito (exit code $LASTEXITCODE)."
}

$plcExe = Join-Path $repoRoot 'src\MiniSmartFactory.PlcSimulator\bin\Release\net10.0\MiniSmartFactory.PlcSimulator.exe'
$workerExe = Join-Path $repoRoot 'src\MiniSmartFactory.MesWorker\bin\Release\net10.0\MiniSmartFactory.MesWorker.exe'
$erpDir = Join-Path $repoRoot 'src\MiniSmartFactory.ErpApi\bin\Release\net10.0'
$erpExe = Join-Path $erpDir 'MiniSmartFactory.ErpApi.exe'

# 2. Self-test Modbus TCP (PlcSimulator)
Write-Step "2/6 - Self-Test Modbus TCP (PlcSimulator --self-test)"
& $plcExe --self-test
if ($LASTEXITCODE -ne 0) {
    throw "Self-test Modbus fallito (exit code $LASTEXITCODE)."
}

# 3. Self-test calcolo Delta / Reset / Rollover 16-bit (MesWorker)
Write-Step "3/6 - Self-Test CounterDeltaCalculator (MesWorker --test-delta)"
& $workerExe --test-delta
if ($LASTEXITCODE -ne 0) {
    throw "Self-test CounterDeltaCalculator fallito (exit code $LASTEXITCODE)."
}

# 4. Self-test Webhook HTTP n8n online + offline (MesWorker)
Write-Step "4/6 - Self-Test N8nWebhookClient (MesWorker --test-webhook)"
& $workerExe --test-webhook
if ($LASTEXITCODE -ne 0) {
    throw "Self-test N8nWebhookClient fallito (exit code $LASTEXITCODE)."
}

# 5. Verifica live HTTP degli endpoint ErpApi su porta temporanea 5056 (evita conflitti con 5055)
Write-Step "5/6 - Test live HTTP MiniSmartFactory.ErpApi (porta di collaudo 5056)"
$erpPort = 5056
$erpBase = "http://127.0.0.1:$erpPort"
$erpProc = Start-Process -FilePath $erpExe -ArgumentList "--urls=$erpBase" -WorkingDirectory $erpDir -PassThru -WindowStyle Hidden

try {
    $ready = $false
    for ($i = 0; $i -lt 15; $i++) {
        Start-Sleep -Milliseconds 300
        try {
            $health = Invoke-RestMethod "$erpBase/health" -TimeoutSec 2
            if ($health.status -eq 'ok') {
                $ready = $true
                break
            }
        }
        catch {
            # Attende che Kestrel apra il socket
        }
    }

    if (-not $ready) {
        throw "MiniSmartFactory.ErpApi non ha risposto su $erpBase/health entro il timeout."
    }

    $pendingBefore = Invoke-RestMethod "$erpBase/api/erp/orders/pending" -TimeoutSec 3
    if ($pendingBefore.Count -lt 1) {
        throw "Attesi ordini pendenti demo, ottenuti 0."
    }
    Write-Host "  [OK] GET /api/erp/orders/pending -> $($pendingBefore.Count) ordini pendenti."

    $firstCode = $pendingBefore[0].orderCode
    $completePayload = @{
        orderCode      = $firstCode
        machineCode    = $pendingBefore[0].machineCode
        goodParts      = $pendingBefore[0].targetQuantity
        scrapParts     = 1
        completedAtUtc = (Get-Date).ToUniversalTime().ToString('o')
    } | ConvertTo-Json

    $resp1 = Invoke-RestMethod -Method Post -Uri "$erpBase/api/erp/orders/$firstCode/complete" -Body $completePayload -ContentType 'application/json' -TimeoutSec 3
    if ($resp1.alreadyCompleted -ne $false) {
        throw "Prima chiamata complete doveva restituire alreadyCompleted=false."
    }
    Write-Host "  [OK] POST complete (1a volta) -> status=$($resp1.status), alreadyCompleted=$($resp1.alreadyCompleted)."

    $resp2 = Invoke-RestMethod -Method Post -Uri "$erpBase/api/erp/orders/$firstCode/complete" -Body $completePayload -ContentType 'application/json' -TimeoutSec 3
    if ($resp2.alreadyCompleted -ne $true) {
        throw "Seconda chiamata complete doveva essere idempotente (alreadyCompleted=true)."
    }
    Write-Host "  [OK] POST complete (2a volta) -> idempotenza confermata (alreadyCompleted=true)."

    $badPayload = @{
        orderCode      = 'ORD-ERP-102'
        machineCode    = 'FORNO_01'
        goodParts      = -5
        scrapParts     = 0
        completedAtUtc = (Get-Date).ToUniversalTime().ToString('o')
    } | ConvertTo-Json

    $got400 = $false
    try {
        Invoke-RestMethod -Method Post -Uri "$erpBase/api/erp/orders/ORD-ERP-102/complete" -Body $badPayload -ContentType 'application/json' -TimeoutSec 3 | Out-Null
    }
    catch {
        if ($_.Exception.Response -and $_.Exception.Response.StatusCode.value__ -eq 400) {
            $got400 = $true
        }
    }

    if (-not $got400) {
        throw "Input negativo su POST complete doveva restituire HTTP 400 Bad Request."
    }
    Write-Host "  [OK] Validazione input negativo -> HTTP 400 Bad Request confermato."
}
finally {
    if ($erpProc -and -not $erpProc.HasExited) {
        Stop-Process -Id $erpProc.Id -Force -ErrorAction SilentlyContinue
    }
}

# 6. Validazione Docker Compose n8n (se docker CLI è presente)
Write-Step "6/6 - Validazione configurazione Docker Compose (n8n/docker-compose.yml)"
$composeFile = Join-Path $repoRoot 'n8n\docker-compose.yml'
if (Get-Command docker -ErrorAction SilentlyContinue) {
    docker compose -f $composeFile config --quiet
    if ($LASTEXITCODE -ne 0) {
        throw "Validazione docker-compose.yml fallita."
    }
    Write-Host "  [OK] n8n/docker-compose.yml valido."
}
else {
    Write-Host "  [SKIP] Docker CLI non trovato nel PATH." -ForegroundColor Yellow
}

Write-Host ""
Write-Host "============================================================" -ForegroundColor Green
Write-Host " TUTTI I 6 CONTROLLI AUTOMATICI SUPERATI CON SUCCESSO!" -ForegroundColor Green
Write-Host "============================================================" -ForegroundColor Green
exit 0

