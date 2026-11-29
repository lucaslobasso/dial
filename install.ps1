<#
.SYNOPSIS
  Builds Dial from source (Native AOT), signs it, installs it to %ProgramFiles%\Dial, starts it with Windows and
  starts it now.
.DESCRIPTION
  Dial's manifest asks for uiAccess, so its OSD can draw above fullscreen games. Windows only grants that to an exe
  that is Authenticode-signed with a certificate chaining to a trusted root and that runs from a secure folder.
  So the install:
    1. builds as you (dotnet publish);
    2. creates (once) a local code-signing certificate "CN=Dial Local Code Signing" in Cert:\CurrentUser\My
       (private key non-exportable, valid 10 years) and signs the exe with it, as you;
    3. asks for admin rights ONCE (UAC) to trust the public certificate (LocalMachine\Root + TrustedPublisher, only
       if not there yet), stop the installed Dial and copy the signed exe to %ProgramFiles%\Dial\Dial.exe;
    4. checks the installed signature is Valid, removes the old %LOCALAPPDATA%\Dial copy (0.3.4 and older), sets the
       Run key and the Start menu shortcut, and starts Dial.
  The settings stay in %APPDATA%\Dial. uninstall.ps1 -RemoveCert removes the certificate again.
.PARAMETER NoAutostart
  Don't add the HKCU Run entry.
.NOTES
  Needs the .NET 11 SDK and the Visual Studio "Desktop development with C++" workload (MSVC linker + Windows SDK)
  for Native AOT. Run from the repo root: .\install.ps1
  The pad itself is set up once with (a uiAccess exe must be started with Start-Process, never with &):
    (Start-Process "$env:ProgramFiles\Dial\Dial.exe" '--pad', 'apply' -Wait -PassThru).ExitCode   (makes a backup first)
#>
param([switch]$NoAutostart)
$ErrorActionPreference = 'Stop'
$RunKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$CertSubject = 'CN=Dial Local Code Signing'
$dest = Join-Path $env:ProgramFiles 'Dial'
$exe = Join-Path $dest 'Dial.exe'
$legacyDir = Join-Path $env:LOCALAPPDATA 'Dial'
$legacyExe = Join-Path $legacyDir 'Dial.exe'

function Step([string]$m) { Write-Host "==> $m" -ForegroundColor Cyan }
function Quote([string]$s) { "'" + ($s -replace "'", "''") + "'" }   # PowerShell single-quoted literal

# Runs $Script in an elevated, hidden PowerShell (one UAC prompt). The script goes in -EncodedCommand (no temp script
# a non-admin process could swap); its errors and status lines come back through a log file. Throws on failure.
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
    if ($p.ExitCode -ne 0) { throw "The admin step failed (exit $($p.ExitCode)). Nothing was started." }
}

# ---- 1. build (as you) ----
$out = Join-Path ([IO.Path]::GetTempPath()) 'dial-publish'
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
Step 'Building (Native AOT)...'
dotnet publish (Join-Path $PSScriptRoot 'src\Dial.csproj') -c Release -o $out --nologo | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'Build failed. Native AOT needs the VS "Desktop development with C++" workload.' }
$built = Join-Path $out 'Dial.exe'

# ---- 2. signing certificate + signature (as you: the private key lives in your store) ----
$cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
    Where-Object { $_.Subject -eq $CertSubject -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date).AddDays(30) } |
    Sort-Object NotAfter -Descending | Select-Object -First 1
if ($cert) { Step "Signing certificate: reusing $($cert.Thumbprint) (valid until $($cert.NotAfter.ToString('yyyy-MM-dd')))" }
else {
    Step "Creating the signing certificate '$CertSubject' in Cert:\CurrentUser\My (non-exportable key, 10 years)"
    $new = New-SelfSignedCertificate -Type CodeSigningCert -Subject $CertSubject -CertStoreLocation Cert:\CurrentUser\My `
        -KeyExportPolicy NonExportable -KeyUsage DigitalSignature -NotAfter (Get-Date).AddYears(10)
    $cert = Get-Item "Cert:\CurrentUser\My\$($new.Thumbprint)"
}
Step 'Signing Dial.exe (SHA256)'
# Before the root is trusted the status is UnknownError ("root not trusted"), but the file is signed all the same.
$sig = Set-AuthenticodeSignature -FilePath $built -Certificate $cert -HashAlgorithm SHA256
if (-not $sig.SignerCertificate -or $sig.SignerCertificate.Thumbprint -ne $cert.Thumbprint -or $sig.Status -eq 'NotSigned') {
    throw "Signing failed: $($sig.Status) $($sig.StatusMessage)"
}
$hash = (Get-FileHash -LiteralPath $built -Algorithm SHA256).Hash
$certB64 = [Convert]::ToBase64String($cert.RawData)   # public part only, no private key

# ---- 3. one elevated step: trust the cert, stop the installed copy, copy the exe ----
$admin = @"
`$cert = [Security.Cryptography.X509Certificates.X509Certificate2]::new([Convert]::FromBase64String('$certB64'))
if (`$cert.Thumbprint -ne '$($cert.Thumbprint)') { throw 'certificate thumbprint mismatch' }
foreach (`$name in 'Root', 'TrustedPublisher') {
    `$st = [Security.Cryptography.X509Certificates.X509Store]::new(`$name, 'LocalMachine')
    `$st.Open('ReadWrite')
    try {
        if (`$st.Certificates | Where-Object Thumbprint -eq `$cert.Thumbprint) { Say "certificate already in LocalMachine\`$name" }
        else { `$st.Add(`$cert); Say "certificate added to LocalMachine\`$name" }
    } finally { `$st.Close() }
}
`$exe = $(Quote $exe)
Get-Process Dial -ErrorAction SilentlyContinue | Where-Object { `$_.Path -eq `$exe } | ForEach-Object {
    Say "stopping the installed Dial (pid `$(`$_.Id))"; `$_.Kill(); [void]`$_.WaitForExit(5000)
}
New-Item -ItemType Directory -Force (Split-Path -Parent `$exe) | Out-Null
Copy-Item -LiteralPath $(Quote $built) -Destination `$exe -Force
if ((Get-FileHash -LiteralPath `$exe -Algorithm SHA256).Hash -ne '$hash') {
    Remove-Item -LiteralPath `$exe -Force; throw 'the copied exe is not the one that was signed'
}
Say "copied to `$exe"
"@
Invoke-Elevated $admin "trust the Dial signing certificate and install to $dest"
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue

$check = Get-AuthenticodeSignature -LiteralPath $exe
if ($check.Status -ne 'Valid' -or $check.SignerCertificate.Thumbprint -ne $cert.Thumbprint) {
    throw "The installed $exe is not validly signed ($($check.Status): $($check.StatusMessage)). Windows will refuse to start a uiAccess exe like that."
}
Step "Signature on $exe is Valid"

# ---- 4. migrate from %LOCALAPPDATA%\Dial (0.3.4 and older), autostart, shortcut, start ----
$old = @(Get-Process Dial -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $legacyExe })
if ($old) { Step "Stopping the old copy in $legacyDir"; $old | Stop-Process -Force; $old | Wait-Process -Timeout 5 -ErrorAction SilentlyContinue }
if (Test-Path -LiteralPath $legacyExe) {
    # a killed process keeps its image locked for a moment after it is gone from the process list: retry
    for ($i = 1; ; $i++) {
        try { Remove-Item -LiteralPath $legacyExe -Force; break }
        catch { if ($i -ge 20) { throw }; Start-Sleep -Milliseconds 250 }
    }
    Step "Removed the old $legacyExe (settings stay in $env:APPDATA\Dial)"
    if (-not (Get-ChildItem -LiteralPath $legacyDir -Force)) { Remove-Item -LiteralPath $legacyDir -Force }
}

# Start menu shortcut: launching it again opens the settings page of the running copy
$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Dial.lnk'
$sh = New-Object -ComObject WScript.Shell
$s = $sh.CreateShortcut($lnk); $s.TargetPath = $exe; $s.Arguments = '--settings'; $s.Description = 'Dial settings'; $s.Save()

if ($NoAutostart) { Remove-ItemProperty $RunKey -Name Dial -ErrorAction SilentlyContinue }
else { Set-ItemProperty $RunKey -Name Dial -Value "`"$exe`"" }

# ShellExecute (Start-Process), never CreateProcess (`& $exe`): a uiAccess exe started with CreateProcess from a
# normal process fails with ERROR_ELEVATION_REQUIRED (740).
Start-Process -FilePath $exe
$size = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host "Installed $exe ($size MB, signed, uiAccess) and started it (tray icon; settings at http://127.0.0.1:7350/)." -ForegroundColor Green
