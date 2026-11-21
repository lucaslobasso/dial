<#
.SYNOPSIS
  Stops Dial and removes the autostart entry, the Start menu shortcut and the exe.
  The pad keeps sending F13-F20; put the old keymap back with Dial.exe --pad restore <backup> before uninstalling
  if you want it (backups are in %APPDATA%\Dial\pad-backup-*.json).
.PARAMETER Purge
  Also delete the settings (%APPDATA%\Dial: config, log, pad backups).
#>
param([switch]$Purge)
$exe = Join-Path $env:LOCALAPPDATA 'Dial\Dial.exe'
Get-Process Dial -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | Stop-Process -Force
Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name Dial -ErrorAction SilentlyContinue
Remove-Item (Join-Path ([Environment]::GetFolderPath('Programs')) 'Dial.lnk') -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $env:LOCALAPPDATA 'Dial') -Recurse -Force -ErrorAction SilentlyContinue
if ($Purge) { Remove-Item (Join-Path $env:APPDATA 'Dial') -Recurse -Force -ErrorAction SilentlyContinue }
Write-Host 'Dial removed.' -ForegroundColor Green
