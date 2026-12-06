#Requires -Version 7.0
<#
.SYNOPSIS
  Start stand-in, Auth.Issuer, Admin.Api, and the admin shell on 127.0.0.1 (Windows).
.PARAMETER DbLogin
  Run the database sign-in (src/Login.Service) in place of the stand-in. People sign in with a user
  name, a password and an authenticator code. Make the first Super Admin with
  scripts/local/create-super-admin.ps1. The review fixture users do not exist in this mode.
#>
param([switch]$DbLogin)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
Set-Location $Root
$LocalDir = if ($env:FF_LOCAL_DIR) { $env:FF_LOCAL_DIR } else { Join-Path $Root '.local-run' }
$Secrets = Join-Path $LocalDir 'secrets.env'
if (-not (Test-Path -LiteralPath $Secrets)) { Write-Error "missing $Secrets — run scripts/local/init-db.ps1 first"; exit 2 }

Get-Content -LiteralPath $Secrets | ForEach-Object {
  if ($_ -match "^\s*#" -or $_ -notmatch '=') { return }
  $k, $v = $_.Split('=', 2)
  $v = $v.Trim("'")
  Set-Item -Path "Env:$k" -Value $v
}

if (($env:ASPNETCORE_ENVIRONMENT ?? 'Development') -ne 'Development') {
  Write-Error 'refused: ASPNETCORE_ENVIRONMENT must be Development'; exit 2
}
$env:ASPNETCORE_ENVIRONMENT = 'Development'

$ShellPort = if ($env:FF_SHELL_PORT) { [int]$env:FF_SHELL_PORT } else { 5099 }
$StandinPort = if ($env:FF_STANDIN_PORT) { [int]$env:FF_STANDIN_PORT } else { 18280 }
$TokenPort = if ($env:FF_STANDIN_TOKEN_PORT) { [int]$env:FF_STANDIN_TOKEN_PORT } else { $StandinPort + 1 }
$ApiPort = if ($env:FF_API_PORT) { [int]$env:FF_API_PORT } else { 18290 }
$IssuerPort = if ($env:FF_ISSUER_PORT) { [int]$env:FF_ISSUER_PORT } else { 18291 }
$ControlPort = $StandinPort + 2
$LoginPort = if ($env:FF_LOGIN_PORT) { [int]$env:FF_LOGIN_PORT } else { 18480 }
$LoginTokenPort = $LoginPort + 1
$LoginDir = Join-Path $LocalDir 'login'
$LoginIssuer = "http://127.0.0.1:${ShellPort}/login"

$env:ADMIN_DEV_SHELL = '1'
$env:ADMIN_DEV_SHELL_REDIRECT = "http://127.0.0.1:${ShellPort}/signin-oidc"
$env:ADMIN_SHELL_PORT = "$ShellPort"
$env:STANDIN_ALLOW = '1'
$env:STANDIN_PORT_BASE = "$StandinPort"
$env:STANDIN_STATE_DIR = (Join-Path $LocalDir 'standin-state')
# DEC-341: templates from login-hub; ThemeRoot = Dir/../theme → ui/theme (also copied into build output).
$env:STANDIN_UI_DIR = (Join-Path $Root 'ui\login-hub')
$env:StandIn__Issuer = "http://127.0.0.1:${ShellPort}/standin"
$env:StandIn__AllowlistJson = (Join-Path $LocalDir 'allowlist.json')
$env:StandIn__Fixtures = (Join-Path $Root 'scripts\local\review-fixtures.json')
$env:ADMIN_API_ORIGIN = "http://127.0.0.1:${ApiPort}"
# Same as start.sh — server.mjs reads these (defaults 18080/18081 otherwise).
$env:STANDIN_FRONT_ORIGIN = "http://127.0.0.1:${StandinPort}"
$env:STANDIN_TOKEN_URL = "http://127.0.0.1:${TokenPort}/standin/connect/token"
New-Item -ItemType Directory -Force -Path $env:STANDIN_STATE_DIR | Out-Null
'{"entries":[{"value":"127.0.0.1/32"},{"value":"::1/128"}]}' | Set-Content -LiteralPath $env:StandIn__AllowlistJson -Encoding utf8

$super = if ($env:FF_PG_SUPERUSER) { $env:FF_PG_SUPERUSER } else { 'postgres' }
if (-not $DbLogin) { & psql -h $env:FF_DB_HOST -p $env:FF_DB_PORT -U $super -d $env:FF_DB_NAME -v ON_ERROR_STOP=1 -v "iss=$($env:StandIn__Issuer)" -f (Join-Path $Root 'scripts\local\review-seed.sql') | Out-Null }

function Test-PortFree([int]$Port, [string]$Name) {
  $inUse = Get-NetTCPConnection -LocalPort $Port -ErrorAction SilentlyContinue | Where-Object { $_.State -eq 'Listen' }
  if ($inUse) { Write-Error "port $Port in use ($Name)"; exit 2 }
}
if ($DbLogin) {
  Test-PortFree $LoginPort 'login service'
  Test-PortFree $LoginTokenPort 'login service token'
} else {
  Test-PortFree $StandinPort 'stand-in'
  Test-PortFree $TokenPort 'stand-in token'
  Test-PortFree $ControlPort 'stand-in control'
}
Test-PortFree $ApiPort 'admin API'
Test-PortFree $IssuerPort 'issuer'
Test-PortFree $ShellPort 'admin shell'
# Re-export after port checks (mirrors start.sh).
$env:STANDIN_FRONT_ORIGIN = "http://127.0.0.1:${StandinPort}"
$env:STANDIN_TOKEN_URL = "http://127.0.0.1:${TokenPort}/standin/connect/token"
$env:ADMIN_API_ORIGIN = "http://127.0.0.1:${ApiPort}"

if ($DbLogin) { dotnet build src/Login.Service/Login.Service.csproj -v q --nologo }
else { dotnet build src/Login.StandIn/Login.StandIn.csproj -p:IncludeStandIn=true -v q --nologo }
dotnet build src/Auth.Issuer/Auth.Issuer.csproj -v q --nologo
dotnet build src/Admin.Api/Admin.Api.csproj -v q --nologo

if ($DbLogin) {
  # The login service's own files: the key that protects authenticator secrets, the key tokens are
  # signed with, and the secret the admin shell presents. Made once and kept, so sign-ins and
  # enrolled authenticators survive a restart. Deleting data.key makes every authenticator unreadable.
  New-Item -ItemType Directory -Force -Path $LoginDir | Out-Null
  $dataKey = Join-Path $LoginDir 'data.key'
  $clientSecret = Join-Path $LoginDir 'shell-client.secret'
  foreach ($f in $dataKey, $clientSecret) {
    if (-not (Test-Path -LiteralPath $f)) {
      # The data key is base64. The client secret is hex, so it reads the same in a Basic header with or without form encoding.
      $bytes = [System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
      $(if ($f -eq $dataKey) { [Convert]::ToBase64String($bytes) } else { [Convert]::ToHexString($bytes).ToLowerInvariant() }) | Set-Content -LiteralPath $f -NoNewline -Encoding ascii
      icacls $f /inheritance:r /grant:r "$($env:USERNAME):(R,W)" | Out-Null
    }
  }
  $env:LOGIN_DATA_KEY = (Get-Content -LiteralPath $dataKey -Raw).Trim()
  $env:Login__Issuer = $LoginIssuer
  $env:Login__FrontPort = "$LoginPort"
  $env:Login__BackPort = "$LoginTokenPort"
  $env:Login__SigningKeyPath = (Join-Path $LoginDir 'signing-key.pem')
  $env:Login__JwksPath = (Join-Path $LocalDir 'jwks.json')
  $env:Login__ClientSecretPath = $clientSecret
  $env:Login__RedirectUri = "http://127.0.0.1:${ShellPort}/signin-oidc"
  $env:Login__StartUri = "http://127.0.0.1:${ShellPort}/"
  # The name shown beside the logo on the sign-in pages (the Admin API reads its own from appsettings.json).
  if (-not $env:Branding__ProductName) { $env:Branding__ProductName = 'FloorFunds' }
  # Sign in with Microsoft is on when the app registration is named in two files beside the keys:
  # entra-client.id (the Application (client) ID) and entra-client.secret (a client secret value).
  $entraId = Join-Path $LoginDir 'entra-client.id'
  $entraSecret = Join-Path $LoginDir 'entra-client.secret'
  if ((Test-Path -LiteralPath $entraId) -and (Test-Path -LiteralPath $entraSecret)) {
    $env:Login__Entra__ClientId = (Get-Content -LiteralPath $entraId -Raw).Trim()
    $env:Login__Entra__ClientSecretPath = $entraSecret
  } else {
    Remove-Item Env:Login__Entra__ClientId, Env:Login__Entra__ClientSecretPath -ErrorAction SilentlyContinue
  }
  # The admin shell hands off to the login service instead of the stand-in.
  $env:ADMIN_SHELL_LOGIN_PATH = '/login'
  $env:ADMIN_SHELL_CLIENT_ID = 'admin_shell'
  $env:ADMIN_DEV_SHELL_SECRET_PATH = $clientSecret
  $env:STANDIN_FRONT_ORIGIN = "http://127.0.0.1:${LoginPort}"
  $env:STANDIN_TOKEN_URL = "http://127.0.0.1:${LoginTokenPort}/login/connect/token"
  Remove-Item -LiteralPath $env:Login__JwksPath -Force -ErrorAction SilentlyContinue
  $login = Start-Process -PassThru -WindowStyle Hidden -FilePath dotnet -ArgumentList @('run','--project','src/Login.Service/Login.Service.csproj','--no-build') -RedirectStandardOutput (Join-Path $LocalDir 'login.log') -RedirectStandardError (Join-Path $LocalDir 'login.err.log')
  $login.Id | Set-Content (Join-Path $LocalDir 'login.pid')
  for ($i = 0; $i -lt 40 -and -not (Test-Path -LiteralPath $env:Login__JwksPath); $i++) { Start-Sleep -Milliseconds 500 }
  if (-not (Test-Path -LiteralPath $env:Login__JwksPath)) { Write-Error "the login service did not start — see $(Join-Path $LocalDir 'login.err.log')"; exit 2 }
  $SignInIssuer = $LoginIssuer
} else {
  $standin = Start-Process -PassThru -WindowStyle Hidden -FilePath dotnet -ArgumentList @('run','--project','src/Login.StandIn/Login.StandIn.csproj','--no-build','-p:IncludeStandIn=true') -RedirectStandardOutput (Join-Path $LocalDir 'standin.log') -RedirectStandardError (Join-Path $LocalDir 'standin.err.log')
  $standin.Id | Set-Content (Join-Path $LocalDir 'standin.pid')
  Start-Sleep -Seconds 2
  Invoke-WebRequest -Uri "http://127.0.0.1:${StandinPort}/standin/.well-known/jwks" -OutFile (Join-Path $LocalDir 'jwks.json') | Out-Null

  $secretsSrc = Join-Path $env:STANDIN_STATE_DIR "standin-${StandinPort}\fixture-secrets.json"
  if (Test-Path $secretsSrc) {
    Copy-Item $secretsSrc (Join-Path $LocalDir 'standin-passwords.json') -Force
    icacls (Join-Path $LocalDir 'standin-passwords.json') /inheritance:r /grant:r "$($env:USERNAME):(R,W)" | Out-Null
  }
  $SignInIssuer = $env:StandIn__Issuer
}

$env:Entra__Authority = 'https://login.microsoftonline.com'
$env:Entra__ClientId = '00000000-0000-0000-0000-000000000001'
$env:Entra__SecretRef = 'arn:aws:secretsmanager:us-west-2:000000000000:secret:FAKE-test-only/local-run-AbCdEf'
$env:SecretRef__AllowedAccountIds = '000000000000'
$env:SecretRef__AllowedRegions = 'us-west-2'
$env:BackofficeAuth__Issuer = $SignInIssuer
$env:BackofficeAuth__IssuerUrl = "http://127.0.0.1:${IssuerPort}"
$env:ISSUER_URL = "http://127.0.0.1:${IssuerPort}"
$env:Urls = "http://127.0.0.1:${ApiPort}"
$env:ISSUER_ISS = $SignInIssuer
$env:ISSUER_JWKS = (Join-Path $LocalDir 'jwks.json')

$issuer = Start-Process -PassThru -WindowStyle Hidden -FilePath dotnet -ArgumentList @('run','--project','src/Auth.Issuer/Auth.Issuer.csproj','--no-build','--',"http://127.0.0.1:${IssuerPort}") -RedirectStandardOutput (Join-Path $LocalDir 'issuer.log') -RedirectStandardError (Join-Path $LocalDir 'issuer.err.log')
$issuer.Id | Set-Content (Join-Path $LocalDir 'issuer.pid')
Start-Sleep -Seconds 2

$api = Start-Process -PassThru -WindowStyle Hidden -FilePath dotnet -ArgumentList @('run','--project','src/Admin.Api/Admin.Api.csproj','--no-build') -RedirectStandardOutput (Join-Path $LocalDir 'admin-api.log') -RedirectStandardError (Join-Path $LocalDir 'admin-api.err.log')
$api.Id | Set-Content (Join-Path $LocalDir 'admin-api.pid')
Start-Sleep -Seconds 2

@(
  "SHELL_PORT=$ShellPort"
  "STANDIN_PORT=$StandinPort"
  "STANDIN_TOKEN_PORT=$TokenPort"
  "API_PORT=$ApiPort"
  "ISSUER_PORT=$IssuerPort"
  "ADMIN_SHELL_URL=http://127.0.0.1:${ShellPort}/"
  "STANDIN_ADMIN_URL=http://127.0.0.1:${ShellPort}/standin/admin"
  "SIGN_IN=$(if ($DbLogin) { 'database' } else { 'stand-in' })"
) | Set-Content (Join-Path $LocalDir 'ports.env') -Encoding utf8

if ($DbLogin) {
  Write-Host "Services up — shell http://127.0.0.1:${ShellPort}/  sign-in: database (user name, password, authenticator code)"
  Write-Host "First time: run scripts/local/create-super-admin.ps1 -Username <name> in another window to make the Super Admin."
} else {
  Write-Host "Services up — shell http://127.0.0.1:${ShellPort}/  admin http://127.0.0.1:${ShellPort}/standin/admin"
  Write-Host "Usernames: local_sa local_pa local_ca local_la local_la_one. Passwords in $LocalDir (ACL restricted). TOTP: scripts/local/totp.ps1 <user>"
}
Write-Host "Starting admin shell (foreground). Ctrl+C stops the shell — run scripts/local/stop.ps1 for the rest."
node ui/admin-shell/server.mjs
