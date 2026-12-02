# DeskDeck setup for Windows, like PhoneBox's: builds the agent, installs it in %LOCALAPPDATA%\DeskDeck\app, starts it,
# and (asked, yes by default) starts it every time you sign in. No admin needed. With the Android SDK it also builds
# the Android app and offers to install it on a phone plugged in over USB (USB debugging on), as PhoneBox's setup does.
#   powershell -ExecutionPolicy Bypass -File setup.ps1                 install or update
#   powershell -ExecutionPolicy Bypass -File setup.ps1 -Yes            no questions (start with Windows: yes)
#   powershell -ExecutionPolicy Bypass -File setup.ps1 -NoAutostart    do not start DeskDeck with Windows
#   powershell -ExecutionPolicy Bypass -File setup.ps1 -Uninstall      stop and remove it (pairings are kept)
# Start with Windows can also be switched on the settings page (http://127.0.0.1:8775) later.
param([switch]$Yes, [switch]$NoAutostart, [switch]$Uninstall)
$ErrorActionPreference = 'Stop'

$app = Join-Path $env:LOCALAPPDATA 'DeskDeck\app'
$exe = Join-Path $app 'DeskDeckAgent.exe'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'   # the same entry the settings page's switch writes

function Stop-Agent {
    Get-Process DeskDeckAgent -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500
}

if ($Uninstall) {
    Stop-Agent
    Remove-ItemProperty -Path $run -Name 'DeskDeck' -ErrorAction SilentlyContinue
    if (Test-Path $app) { Remove-Item -Recurse -Force $app }
    Write-Host "DeskDeck removed. Pairings and the certificate stay in $env:APPDATA\DeskDeck."
    exit 0
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'The .NET 10 SDK is needed: https://dotnet.microsoft.com/download' }
$rid = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'win-arm64' } else { 'win-x64' }

Write-Host "==> Building the agent ($rid)"
$new = "$app.new"
if (Test-Path $new) { Remove-Item -Recurse -Force $new }
dotnet publish (Join-Path $PSScriptRoot 'agent\DeskDeck.Agent') -f net10.0-windows10.0.19041.0 -c Release -r $rid --self-contained -o $new --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

Write-Host '==> Building the Android app (for installing over USB)'
$apk = $null
$sdk = $env:ANDROID_HOME; if (-not $sdk) { $sdk = $env:ANDROID_SDK_ROOT }
if ($sdk -or (Test-Path (Join-Path $PSScriptRoot 'android\local.properties')) -or (Test-Path (Join-Path $env:LOCALAPPDATA 'Android\Sdk'))) {
    Push-Location (Join-Path $PSScriptRoot 'android')
    & .\gradlew.bat -q assembleDebug *> $null
    $built = $LASTEXITCODE -eq 0
    Pop-Location
    if ($built) {
        $apk = Join-Path $PSScriptRoot 'android\app\build\outputs\apk\debug\app-debug.apk'
        New-Item -ItemType Directory -Force (Join-Path $new 'phone') | Out-Null
        Copy-Item $apk (Join-Path $new 'phone\DeskDeck.apk')
        Write-Host '    built'
    } else { Write-Host '    skipped: the Android build failed (needs the Android SDK and a JDK; see README)' }
} else { Write-Host '    skipped: no Android SDK on this computer (phones can still use DeskDeck in the browser)' }

Write-Host '==> Installing'
Stop-Agent
if (Test-Path $app) { Remove-Item -Recurse -Force $app }
Move-Item $new $app

Write-Host '==> Start with Windows'
$auto = -not $NoAutostart
if ($auto -and -not $Yes) {
    $answer = Read-Host 'Start DeskDeck when you sign in? [Y/n]'
    $auto = ($answer -eq '' -or $answer -match '^[Yy]')
}
if ($auto) { Set-ItemProperty -Path $run -Name 'DeskDeck' -Value "`"$exe`""; Write-Host '    on' }
else { Remove-ItemProperty -Path $run -Name 'DeskDeck' -ErrorAction SilentlyContinue; Write-Host '    off (switch it on later on the settings page)' }

Write-Host '==> Starting DeskDeck'
Start-Process -FilePath $exe -WorkingDirectory $app -WindowStyle Hidden
$ok = $false
for ($i = 0; $i -lt 15 -and -not $ok; $i++) {
    Start-Sleep -Seconds 1
    try { Invoke-WebRequest -UseBasicParsing -TimeoutSec 2 http://127.0.0.1:8775/api/pair/status | Out-Null; $ok = $true } catch { }
}
if (-not $ok) { throw 'DeskDeck did not answer on http://127.0.0.1:8775' }

# the Android app on a phone plugged in over USB, as PhoneBox's setup offers it (the agent runs adb)
if ($apk) {
    try { $usb = Invoke-RestMethod -TimeoutSec 15 http://127.0.0.1:8775/api/pair/usb } catch { $usb = $null }
    $ready = @($usb.phones | Where-Object { $_.state -eq 'device' })
    if ($ready.Count -gt 0 -and $Yes) {
        # never installs on a phone without a person saying so: -Yes only answers the computer's questions
        Write-Host '==> Phone app: a phone is plugged in; install from the settings page (Pasang app Android) or run setup without -Yes'
    } elseif ($ready.Count -gt 0) {
        Write-Host '==> Phone app'
        Write-Host '    USB debugging lets an allowed computer control the phone: allow only your own computers.'
        foreach ($p in $ready) {
            $name = if ($p.model) { $p.model } else { $p.serial }
            $answer = Read-Host "Install the DeskDeck app on $name (USB)? [Y/n]"
            if ($answer -eq '' -or $answer -match '^[Yy]') {
                Write-Host '    installing (if the phone asks "Install via USB?", tap Install)...'
                try {
                    $r = Invoke-RestMethod -Method Post -TimeoutSec 200 ("http://127.0.0.1:8775/api/pair/usb/install?serial=" + [uri]::EscapeDataString($p.serial))
                    Write-Host "    $($r.message)"
                } catch { Write-Host '    the install did not answer' }
            }
        }
    }
}

Write-Host ''
Write-Host 'DeskDeck is running: http://127.0.0.1:8775'
Write-Host 'If Windows Firewall asks, allow DeskDeckAgent on Private networks (phones connect on port 8776).'
Start-Process 'http://127.0.0.1:8775'
