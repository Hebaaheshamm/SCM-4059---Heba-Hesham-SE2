param(
    [ValidateSet('user', 'admin')][string]$Role = 'user',
    [string]$Subject = 'demo-user',
    [int]$LifetimeMinutes = 60,
    [switch]$Expired,
    [string]$TokenIssuer,
    [string]$TokenAudience
)
$ErrorActionPreference = 'Stop'
$key = if ($env:Jwt__SigningKey) { $env:Jwt__SigningKey } else { $env:JWT_SIGNING_KEY }
if (-not $key -or [Text.Encoding]::UTF8.GetByteCount($key) -lt 32) {
    throw 'Set Jwt__SigningKey (or JWT_SIGNING_KEY) to a runtime secret of at least 32 UTF-8 bytes.'
}
$issuer = if ($TokenIssuer) { $TokenIssuer } elseif ($env:Jwt__Issuer) { $env:Jwt__Issuer } else { 'scm-4059.local' }
$audience = if ($TokenAudience) { $TokenAudience } elseif ($env:Jwt__Audience) { $env:Jwt__Audience } else { 'scm-4059-rental-api' }
$now = [DateTimeOffset]::UtcNow
$expires = if ($Expired) { $now.AddMinutes(-5) } else { $now.AddMinutes($LifetimeMinutes) }
function ConvertTo-Base64Url([byte[]]$Bytes) {
    [Convert]::ToBase64String($Bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
}
$header = ConvertTo-Base64Url ([Text.Encoding]::UTF8.GetBytes('{"alg":"HS256","typ":"JWT"}'))
$payloadObject = [ordered]@{
    sub = $Subject
    role = $Role
    iss = $issuer
    aud = $audience
    nbf = $now.AddMinutes(-1).ToUnixTimeSeconds()
    exp = $expires.ToUnixTimeSeconds()
}
$payloadJson = $payloadObject | ConvertTo-Json -Compress
$payload = ConvertTo-Base64Url ([Text.Encoding]::UTF8.GetBytes($payloadJson))
$signingInput = "$header.$payload"
$hmac = [Security.Cryptography.HMACSHA256]::new([Text.Encoding]::UTF8.GetBytes($key))
try { $signature = ConvertTo-Base64Url ($hmac.ComputeHash([Text.Encoding]::ASCII.GetBytes($signingInput))) }
finally { $hmac.Dispose() }
Write-Output "$signingInput.$signature"*** Add File: C:/Users/heba hesham/Documents/Codex/2026-12-18/new-chat/outputs/SCM-4059/scripts/test.ps1
param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$logDir = Join-Path $repo 'evidence/logs'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$logPath = Join-Path $logDir 'local-integration.log'
Start-Transcript -Path $logPath -Force | Out-Null
$serviceB = $null
$serviceA = $null
$serviceAFailure = $null
$savedEnv = @{}
$envNames = @('Jwt__SigningKey','Jwt__Issuer','Jwt__Audience','Availability__Address','Http__Port','Grpc__Port','TEST_BASE_URL','TEST_GRPC_URL','DOTNET_ENVIRONMENT')
foreach ($name in $envNames) { $savedEnv[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
try {
    $solution = Join-Path $repo 'SCM-4059.slnx'
    & dotnet build $solution --configuration $Configuration
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE" }

    if (-not $env:Jwt__SigningKey -and -not $env:JWT_SIGNING_KEY) {
        $env:Jwt__SigningKey = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))
    } elseif (-not $env:Jwt__SigningKey) { $env:Jwt__SigningKey = $env:JWT_SIGNING_KEY }
    $env:Jwt__Issuer = if ($env:Jwt__Issuer) { $env:Jwt__Issuer } else { 'scm-4059.local' }
    $env:Jwt__Audience = if ($env:Jwt__Audience) { $env:Jwt__Audience } else { 'scm-4059-rental-api' }
    $env:DOTNET_ENVIRONMENT = 'Development'
    $env:Grpc__Port = '5002'
    $env:Availability__Address = 'http://127.0.0.1:5002'
    $env:Http__Port = '5001'

    $bDll = Join-Path $repo "src/Availability.Service/bin/$Configuration/net10.0/Availability.Service.dll"
    $aDll = Join-Path $repo "src/Rental.Service/bin/$Configuration/net10.0/Rental.Service.dll"
    $testDll = Join-Path $repo "tests/ApiTestClient/bin/$Configuration/net10.0/ApiTestClient.dll"
    $serviceB = Start-Process -FilePath 'dotnet' -ArgumentList @($bDll) -WorkingDirectory $repo -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $logDir 'availability-service.log') -RedirectStandardError (Join-Path $logDir 'availability-service.err.log')
    Start-Sleep -Seconds 2
    $serviceA = Start-Process -FilePath 'dotnet' -ArgumentList @($aDll) -WorkingDirectory $repo -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $logDir 'rental-service.log') -RedirectStandardError (Join-Path $logDir 'rental-service.err.log')
    $deadline = [DateTime]::UtcNow.AddSeconds(40)
    do {
        Start-Sleep -Milliseconds 500
        try { $health = Invoke-RestMethod 'http://127.0.0.1:5001/health' -TimeoutSec 2; break }
        catch { if ([DateTime]::UtcNow -gt $deadline) { throw 'Rental service did not become ready on port 5001.' } }
    } while ($true)
    Write-Output "Service health: $($health | ConvertTo-Json -Compress)"

    $env:TEST_BASE_URL = 'http://127.0.0.1:5001'
    $env:TEST_GRPC_URL = 'http://127.0.0.1:5002'
    & dotnet $testDll integration
    if ($LASTEXITCODE -ne 0) { throw "API integration checks failed with exit code $LASTEXITCODE" }

    Stop-Process -Id $serviceA.Id -Force -ErrorAction SilentlyContinue
    $serviceA = $null
    $env:Http__Port = '5101'
    $env:Availability__Address = 'http://127.0.0.1:5999'
    $serviceAFailure = Start-Process -FilePath 'dotnet' -ArgumentList @($aDll) -WorkingDirectory $repo -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $logDir 'rental-failure-service.log') -RedirectStandardError (Join-Path $logDir 'rental-failure-service.err.log')
    $deadline = [DateTime]::UtcNow.AddSeconds(40)
    do {
        Start-Sleep -Milliseconds 500
        try { Invoke-RestMethod 'http://127.0.0.1:5101/health' -TimeoutSec 2 | Out-Null; break }
        catch { if ([DateTime]::UtcNow -gt $deadline) { throw 'Failure-mode rental service did not become ready on port 5101.' } }
    } while ($true)
    $env:TEST_BASE_URL = 'http://127.0.0.1:5101'
    & dotnet $testDll failure
    if ($LASTEXITCODE -ne 0) { throw "gRPC-failure checks failed with exit code $LASTEXITCODE" }
    Write-Output 'RESULT: build and all local REST, gRPC, SOAP, WebSocket, JWT, and role checks passed.'
}
finally {
    foreach ($process in @($serviceA, $serviceAFailure, $serviceB)) {
        if ($null -ne $process) { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
    }
    foreach ($name in $envNames) {
        [Environment]::SetEnvironmentVariable($name, $savedEnv[$name], 'Process')
    }
    Stop-Transcript | Out-Null
}
