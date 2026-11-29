<#
.SYNOPSIS
  Stops Dial and removes the autostart entry, the Start menu shortcut and the exe (%ProgramFiles%\Dial, plus the old
  %LOCALAPPDATA%\Dial copy of 0.3.4 and older). Removing the Program Files copy asks for admin rights once (UAC).
  The pad keeps sending F13-F20; put the old keymap back before uninstalling if you want it:
    (Start-Process "$env:ProgramFiles\Dial\Dial.exe" '--pad', 'restore', '<backup>' -Wait -PassThru).ExitCode
  (backups are in %APPDATA%\Dial\pad-backup-*.json).
.PARAMETER Purge
  Also delete the settings (%APPDATA%\Dial: config, log, pad backups).
.PARAMETER RemoveCert
  Also remove the "CN=Dial Local Code Signing" certificate that install.ps1 created: from LocalMachine\Root and
  LocalMachine\TrustedPublisher (admin) and from Cert:\CurrentUser\My (the private key). The next install makes a new one.
#>
param([switch]$Purge, [switch]$RemoveCert)
$ErrorActionPreference = 'Stop'
$CertSubject = 'CN=Dial Local Code Signing'
$dest = Join-Path $env:ProgramFiles 'Dial'
$exe = Join-Path $dest 'Dial.exe'
$legacyDir = Join-Path $env:LOCALAPPDATA 'Dial'
$legacyExe = Join-Path $legacyDir 'Dial.exe'

function Step([string]$m) { Write-Host "==> $m" -ForegroundColor Cyan }
function Quote([string]$s) { "'" + ($s -replace "'", "''") + "'" }

# Same helper as install.ps1: one hidden elevated PowerShell, script in -EncodedCommand, status back via a log file.
function Invoke-Elevated([string]$Script, [string]$What) {
    $log = Join-Path ([IO.Path]::GetTempPath()) ('dial-admin-' + [guid]::NewGuid().ToString('N') + '.log')
    $full = "`$ErrorActionPreference = 'Stop'`n`$log = $(Quote $log)`n" +
            "function Say([string]`$m) { Add-Content -LiteralPath `$log -Value `$m }`n" +
            "try {`n$Script`nexit 0`n} catch { Say ('ERROR: ' + (`$_ | Out-String)); exit 1 }"
    $enc = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($full))
    $shell = Join-Path $PSHOME ($(if ($PSVersionTable.PSEdition -eq 'Core') { 'pwsh.exe' } else { 'powershell.exe' }))
    Step "Asking for admin rights (UAC) to $What"
    try {
        $p = Start-Process $shell -Verb RunAs -Wait -PassThru -WindowStyle Hidden `
            -ArgumentList '-NoProfile', '-NonInteractive', '-EncodedCommand', $enc
    } catch { throw "The admin step did not run (UAC cancelled?): $($_.Exception.Message)" }
    $text = if (Test-Path -LiteralPath $log) { (Get-Content -LiteralPath $log -Raw).Trim() } else { '' }
    Remove-Item -LiteralPath $log -Force -ErrorAction SilentlyContinue
    if ($text) { $text -split "`r?`n" | ForEach-Object { Write-Host "    $_" } }
    if ($p.ExitCode -ne 0) { throw "The admin step failed (exit $($p.ExitCode))." }
}

# Stop the old copy here; the Program Files copy is stopped by the admin step (a uiAccess process runs one notch
# above medium integrity, so a normal process can't terminate it). A test copy started from elsewhere keeps running.
$running = @(Get-Process Dial -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $legacyExe })
if ($running) { Step 'Stopping the old Dial'; $running | Stop-Process -Force; $running | Wait-Process -Timeout 5 -ErrorAction SilentlyContinue }

Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name Dial -ErrorAction SilentlyContinue
Remove-Item (Join-Path ([Environment]::GetFolderPath('Programs')) 'Dial.lnk') -Force -ErrorAction SilentlyContinue
if (Test-Path -LiteralPath $legacyDir) { Step "Removing $legacyDir"; Remove-Item -LiteralPath $legacyDir -Recurse -Force }

$admin = ''
if (Test-Path -LiteralPath $dest) {
    $admin += @"
`$exe = $(Quote $exe)
Get-Process Dial -ErrorAction SilentlyContinue | Where-Object { `$_.Path -eq `$exe } | ForEach-Object {
    Say "stopping Dial (pid `$(`$_.Id))"; `$_.Kill(); [void]`$_.WaitForExit(5000)
}
Remove-Item -LiteralPath $(Quote $dest) -Recurse -Force
Say "removed $dest"

"@
}
if ($RemoveCert) {
    $admin += @"
foreach (`$name in 'Root', 'TrustedPublisher') {
    `$st = [Security.Cryptography.X509Certificates.X509Store]::new(`$name, 'LocalMachine')
    `$st.Open('ReadWrite')
    try {
        `$found = @(`$st.Certificates | Where-Object Subject -eq $(Quote $CertSubject))
        foreach (`$c in `$found) { `$st.Remove(`$c); Say "certificate `$(`$c.Thumbprint) removed from LocalMachine\`$name" }
        if (-not `$found) { Say "no Dial certificate in LocalMachine\`$name" }
    } finally { `$st.Close() }
}
"@
}
if ($admin) { Invoke-Elevated $admin $(if ($RemoveCert) { 'remove Dial and its certificate' } else { "remove $dest" }) }

if ($RemoveCert) {
    $mine = @(Get-ChildItem Cert:\CurrentUser\My | Where-Object Subject -eq $CertSubject)
    foreach ($c in $mine) { Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($c.Thumbprint)" -DeleteKey; Step "Removed signing certificate $($c.Thumbprint) from Cert:\CurrentUser\My" }
}
if ($Purge) { Remove-Item (Join-Path $env:APPDATA 'Dial') -Recurse -Force -ErrorAction SilentlyContinue; Step "Removed the settings in $env:APPDATA\Dial" }
Write-Host 'Dial removed.' -ForegroundColor Green
