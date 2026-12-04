# Installer smoke test (Windows only, run in CI after build.ps1).
# Silent install -> upgrade over a running agent -> silent uninstall, asserting
# the rev. 2 safety rules:
#   * a chosen folder gets our own "AI CreditPulse" subfolder,
#   * the uninstall entry is registered under HKCU,
#   * upgrade stops the agent without a hard kill being required,
#   * uninstall removes only installed files; the user's own files survive.
$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$Version = if ($env:VERSION) { $env:VERSION } else { "0.2.0" }
$Setup = Join-Path $Root "dist\AI-CreditPulse-Setup-$Version.exe"
$Parent = Join-Path $env:RUNNER_TEMP "aicp-installer-smoke"
$Target = Join-Path $Parent "AI CreditPulse"
$UninstKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\AICreditPulse"
$failures = 0

function Check([string]$Name, [bool]$Condition) {
    if ($Condition) { Write-Host "PASS  $Name" }
    else { Write-Host "FAIL  $Name"; $script:failures++ }
}

function Agent { Get-Process -Name AICreditPulse -ErrorAction SilentlyContinue }

Remove-Item -Recurse -Force $Parent -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $Parent | Out-Null
# A file the user owns, sitting in the folder they picked.
Set-Content (Join-Path $Parent "users-own-file.txt") "must survive uninstall"

# /D must be last and unquoted (NSIS rule).
Start-Process $Setup -ArgumentList "/S", "/D=$Parent" -Wait
Check "installs into its own subfolder of the chosen folder" (Test-Path (Join-Path $Target "AICreditPulse.exe"))
Check "install manifest is present" (Test-Path (Join-Path $Target "install-manifest.txt"))
Check "uninstall entry registered" (Test-Path $UninstKey)
Check "InstallLocation points at the subfolder" ((Get-ItemProperty $UninstKey).InstallLocation -eq $Target)

# Start the agent hidden (autostart path), then upgrade over it.
Start-Process (Join-Path $Target "AICreditPulse.exe") -ArgumentList "--autostart"
Start-Sleep -Seconds 5
Check "agent starts on Windows" ($null -ne (Agent))

Start-Process $Setup -ArgumentList "/S", "/D=$Parent" -Wait
Start-Sleep -Seconds 1
Check "upgrade stopped the running agent" ($null -eq (Agent))
Check "upgrade left the app in place" (Test-Path (Join-Path $Target "AICreditPulse.exe"))

# `_?=` makes the uninstaller run in place and block until done.
Start-Process (Join-Path $Target "Uninstall.exe") -ArgumentList "/S", "_?=$Target" -Wait
Check "uninstall removed the app" (-not (Test-Path (Join-Path $Target "AICreditPulse.exe")))
Check "uninstall removed the manifest" (-not (Test-Path (Join-Path $Target "install-manifest.txt")))
Check "uninstall entry removed" (-not (Test-Path $UninstKey))
Check "user's own file survived" (Test-Path (Join-Path $Parent "users-own-file.txt"))
$leftover = Get-ChildItem $Target -Recurse -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -ne "Uninstall.exe" }  # stays only because of _?=
Check "no installed files left behind" ($null -eq $leftover)

Remove-Item -Recurse -Force $Parent -ErrorAction SilentlyContinue
if ($failures -gt 0) { Write-Host "$failures installer check(s) failed"; exit 1 }
Write-Host "installer smoke passed"
