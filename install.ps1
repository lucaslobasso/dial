<#
.SYNOPSIS
  Builds Dial from source (Native AOT), installs it to %LOCALAPPDATA%\Dial, starts it with Windows and starts it now.
.PARAMETER NoAutostart
  Don't add the HKCU Run entry.
.NOTES
  Needs the .NET 11 SDK and the Visual Studio "Desktop development with C++" workload (MSVC linker + Windows SDK)
  for Native AOT. Run from the repo root: .\install.ps1
  The pad itself is set up once with: & "$env:LOCALAPPDATA\Dial\Dial.exe" --pad apply   (makes a backup first)
#>
param([switch]$NoAutostart)
$ErrorActionPreference = 'Stop'
$RunKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$dest = Join-Path $env:LOCALAPPDATA 'Dial'
$exe = Join-Path $dest 'Dial.exe'

$out = Join-Path ([IO.Path]::GetTempPath()) 'dial-publish'
Write-Host 'Building (Native AOT)...'
dotnet publish (Join-Path $PSScriptRoot 'src\Dial.csproj') -c Release -o $out --nologo | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'Build failed. Native AOT needs the VS "Desktop development with C++" workload.' }

# only the installed copy; a test copy started from elsewhere keeps running
Get-Process Dial -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | Stop-Process -Force
Start-Sleep -Milliseconds 300
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item (Join-Path $out 'Dial.exe') $exe -Force
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue

# Start menu shortcut: launching it again opens the settings page of the running copy
$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Dial.lnk'
$sh = New-Object -ComObject WScript.Shell
$s = $sh.CreateShortcut($lnk); $s.TargetPath = $exe; $s.Arguments = '--settings'; $s.Description = 'Dial settings'; $s.Save()

if ($NoAutostart) { Remove-ItemProperty $RunKey -Name Dial -ErrorAction SilentlyContinue }
else { Set-ItemProperty $RunKey -Name Dial -Value "`"$exe`"" }
Start-Process $exe
$size = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host "Installed $exe ($size MB) and started it (tray icon; settings at http://127.0.0.1:7350/)." -ForegroundColor Green
