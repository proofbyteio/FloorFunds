#Requires -Version 7.0
<#
.SYNOPSIS
  Make a Super Admin who signs in with a user name, a password and an authenticator code (local run).
.DESCRIPTION
  Runs the login service's one-time server command as the database owner. It prints a temporary
  password once; it is stored only as a hash and stops working after 24 hours. At the first sign-in
  the person sets their own password and adds the account to an authenticator app on their phone.
  Use with scripts/local/start.ps1 -DbLogin.
.PARAMETER Username
  3 to 64 characters: lower-case letters, numbers, and . _ @ -
.PARAMETER Additional
  Make another Super Admin when one with a password already exists.
.PARAMETER Reset
  Give an existing Super Admin a new temporary password and remove their authenticator.
#>
param(
  [Parameter(Mandatory)][string]$Username,
  [switch]$Additional,
  [switch]$Reset
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
Set-Location $Root
$LocalDir = if ($env:FF_LOCAL_DIR) { $env:FF_LOCAL_DIR } else { Join-Path $Root '.local-run' }
$Secrets = Join-Path $LocalDir 'secrets.env'
if (-not (Test-Path -LiteralPath $Secrets)) { Write-Error "missing $Secrets — run scripts/local/init-db.ps1 first"; exit 2 }
if ($Additional -and $Reset) { Write-Error 'use -Additional or -Reset, not both'; exit 2 }

# Only the owner's connection string is taken from the secrets file; nothing else is needed here.
$line = Get-Content -LiteralPath $Secrets | Where-Object { $_ -match '^CONNECTION_STRING=' } | Select-Object -First 1
if (-not $line) { Write-Error "CONNECTION_STRING is not in $Secrets"; exit 2 }
$env:CONNECTION_STRING = $line.Split('=', 2)[1].Trim("'")

# The address must be the one the login service runs with: start.ps1 -DbLogin uses the shell's port.
$ShellPort = if ($env:FF_SHELL_PORT) { [int]$env:FF_SHELL_PORT } else { 5099 }
$env:Login__Issuer = "http://127.0.0.1:${ShellPort}/login"

# While the login service is running its files are locked and a build fails, so the build it runs
# from is used as it is. start.ps1 built it moments before.
$Dll = Join-Path $Root 'src\Login.Service\bin\Debug\net10.0\Login.Service.dll'
$Running = @(Get-Process -Name 'Login.Service' -ErrorAction SilentlyContinue).Count -gt 0
if (-not ($Running -and (Test-Path -LiteralPath $Dll))) {
  dotnet build src/Login.Service/Login.Service.csproj -v q --nologo
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
$command = if ($Reset) { 'reset-super-admin' } else { 'create-super-admin' }
$extra = if ($Additional) { @('--additional') } else { @() }
dotnet run --project src/Login.Service/Login.Service.csproj --no-build -- $command --username $Username @extra
exit $LASTEXITCODE
