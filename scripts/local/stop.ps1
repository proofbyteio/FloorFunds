#Requires -Version 7.0
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Continue'
$Root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$LocalDir = if ($env:FF_LOCAL_DIR) { $env:FF_LOCAL_DIR } else { Join-Path $Root '.local-run' }

function Stop-LocalPid([string]$Name, [string]$File) {
  $path = Join-Path $LocalDir $File
  if (-not (Test-Path $path)) { return }
  $procId = (Get-Content $path -Raw).Trim()
  if ($procId -and (Get-Process -Id $procId -ErrorAction SilentlyContinue)) {
    Stop-Process -Id $procId -Force -ErrorAction SilentlyContinue
    Write-Host "stopped $Name pid=$procId"
  }
  Remove-Item $path -Force -ErrorAction SilentlyContinue
}

Stop-LocalPid 'admin-api' 'admin-api.pid'
Stop-LocalPid 'issuer' 'issuer.pid'
Stop-LocalPid 'stand-in' 'standin.pid'
Stop-LocalPid 'login service' 'login.pid'
Stop-LocalPid 'shell' 'shell.pid'

# start.ps1 runs the admin shell in the foreground and writes no pid file, so a shell whose window
# was closed, or that was started from another window, is found by its port instead. Only a node
# process running the admin shell's server.mjs is stopped; anything else on the port is left alone.
function Stop-LocalShell {
  $port = if ($env:FF_SHELL_PORT) { $env:FF_SHELL_PORT } else { '5099' }
  $portsFile = Join-Path $LocalDir 'ports.env'
  if (Test-Path $portsFile) {
    $line = Get-Content $portsFile | Where-Object { $_ -match '^SHELL_PORT=(\d+)\s*$' } | Select-Object -First 1
    if ($line) { $port = ($line -split '=', 2)[1].Trim() }
  }
  $owners = @(Get-NetTCPConnection -LocalPort ([int]$port) -State Listen -ErrorAction SilentlyContinue |
    Select-Object -ExpandProperty OwningProcess -Unique)
  foreach ($procId in $owners) {
    $proc = Get-CimInstance Win32_Process -Filter "ProcessId=$procId" -ErrorAction SilentlyContinue
    if (-not $proc) { continue }
    $cmd = "$($proc.CommandLine)" -replace '\\', '/'
    if ($proc.Name -ieq 'node.exe' -and $cmd -match 'ui/admin-shell/server\.mjs') {
      Stop-Process -Id $procId -Force -ErrorAction SilentlyContinue
      Write-Host "stopped shell pid=$procId (port $port)"
    } else {
      Write-Host "port $port is held by $($proc.Name) pid=$procId, which is not the admin shell; left running"
    }
  }
}
Stop-LocalShell
Write-Host 'local-run services stopped (DB left running).'
