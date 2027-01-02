param(
    [string]$SyncToken = $(if ($env:ESTATE_SYNC_TOKEN) { $env:ESTATE_SYNC_TOKEN } else { "dev-estatetrack-sync-token-2026" }),
    [string]$FlutterDevice = "windows",
    [switch]$NoMobile,
    [switch]$NoWeb,
    [switch]$NoBackend
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path

if ($SyncToken.Length -lt 24) {
    throw "SyncToken must be at least 24 characters."
}

$backendDir = Join-Path $root "backend"
$webDir     = Join-Path $root "apps\web"
$mobileDir  = Join-Path $root "apps\mobile"

$syncHost = if ($FlutterDevice -match "android|emulator") { "10.0.2.2" } else { "127.0.0.1" }

function Encode-PsCommand([string]$Script) {
    [Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes($Script))
}

$backendEncoded = Encode-PsCommand "`$env:ESTATE_SYNC_TOKEN = '$SyncToken'; dotnet run --project EstateTrack.Api"
$webEncoded     = Encode-PsCommand "npm run dev"
$mobileEncoded  = Encode-PsCommand "flutter run -d $FlutterDevice --dart-define=ESTATE_SYNC_URL=http://${syncHost}:8788/sync --dart-define=ESTATE_SYNC_TOKEN=$SyncToken"

$services = @()
if (-not $NoBackend) {
    $services += [pscustomobject]@{ Title = "Backend (.NET)"; Dir = $backendDir; Encoded = $backendEncoded }
}
if (-not $NoWeb) {
    $services += [pscustomobject]@{ Title = "Web (Vite)"; Dir = $webDir; Encoded = $webEncoded }
}
if (-not $NoMobile) {
    $services += [pscustomobject]@{ Title = "Mobile (Flutter)"; Dir = $mobileDir; Encoded = $mobileEncoded }
}

if ($services.Count -eq 0) {
    Write-Host "Nothing selected to start." -ForegroundColor Yellow
    exit 0
}

$wt = Get-Command wt -ErrorAction SilentlyContinue

if ($wt) {
    $parts = foreach ($svc in $services) {
        "new-tab --title `"$($svc.Title)`" -d `"$($svc.Dir)`" powershell -NoExit -EncodedCommand $($svc.Encoded)"
    }
    Start-Process wt -ArgumentList ($parts -join " ; ")
} else {
    foreach ($svc in $services) {
        Start-Process powershell -WorkingDirectory $svc.Dir -ArgumentList "-NoExit", "-EncodedCommand", $svc.Encoded
    }
}

Write-Host "Started EstateTrack services:" -ForegroundColor Green
if (-not $NoBackend) { Write-Host "  - Backend (.NET API) : http://127.0.0.1:8788" }
if (-not $NoWeb)     { Write-Host "  - Web App (Vite)     : http://localhost:5173" }
if (-not $NoMobile)  { Write-Host "  - Mobile (Flutter)   : device '$FlutterDevice' -> http://${syncHost}:8788/sync" }
