param([switch]$SuppressTokenOutput)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Set-Location $repo

$envFile = Join-Path $repo '.env'
$key = $null
if (Test-Path -LiteralPath $envFile) {
    $keyLine = Get-Content -LiteralPath $envFile | Where-Object { $_ -match '^JWT_SIGNING_KEY=' } | Select-Object -First 1
    if ($keyLine) { $key = $keyLine.Substring('JWT_SIGNING_KEY='.Length) }
}
if (-not $key) {
    $randomBytes = New-Object byte[] 48
    $randomGenerator = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $randomGenerator.GetBytes($randomBytes) }
    finally { $randomGenerator.Dispose() }
    $key = [Convert]::ToBase64String($randomBytes)
    [IO.File]::WriteAllText($envFile, "JWT_SIGNING_KEY=$key`n", [Text.UTF8Encoding]::new($false))
}
if ([Text.Encoding]::UTF8.GetByteCount($key) -lt 32) { throw 'The local .env JWT_SIGNING_KEY must contain at least 32 UTF-8 bytes.' }

$env:JWT_SIGNING_KEY = $key
$env:Jwt__SigningKey = $key
$env:Jwt__Issuer = 'scm-4059.local'
$env:Jwt__Audience = 'scm-4059-rental-api'

Write-Output 'Building the solution...'
& dotnet build (Join-Path $repo 'SCM-4059.slnx') --configuration Release
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE" }

Write-Output 'Building and starting the two local Docker services...'
& docker compose up --build -d
if ($LASTEXITCODE -ne 0) { throw "docker compose failed with exit code $LASTEXITCODE" }

$deadline = [DateTime]::UtcNow.AddSeconds(60)
do {
    try { $health = Invoke-RestMethod 'http://127.0.0.1:5001/health' -TimeoutSec 2; break }
    catch {
        if ([DateTime]::UtcNow -gt $deadline) { throw 'Rental service did not become ready on port 5001.' }
        Start-Sleep -Milliseconds 500
    }
} while ($true)
Write-Output "Rental health: $($health | ConvertTo-Json -Compress)"

$env:TEST_BASE_URL = 'http://127.0.0.1:5001'
$env:TEST_GRPC_URL = 'http://127.0.0.1:5002'
$testDll = Join-Path $repo 'tests/ApiTestClient/bin/Release/net10.0/ApiTestClient.dll'
& dotnet $testDll integration
if ($LASTEXITCODE -ne 0) { throw "Docker integration checks failed with exit code $LASTEXITCODE" }

$tokenScript = Join-Path $repo 'scripts/issue-token.ps1'
$userToken = (& $tokenScript -Role user -Subject heba-demo | Out-String).Trim()
if (-not $?) { throw 'Could not generate the user demo token.' }
$adminToken = (& $tokenScript -Role admin -Subject heba-admin-demo | Out-String).Trim()
if (-not $?) { throw 'Could not generate the admin demo token.' }
foreach ($token in @($userToken, $adminToken)) {
    if ($token.Length -lt 100 -or $token.Split('.').Count -ne 3) { throw 'Token generation did not return a valid JWT.' }
}

if ($SuppressTokenOutput) {
    Write-Output 'Fresh 60-minute Postman tokens were generated and suppressed.'
} else {
    Write-Output ''
    Write-Output 'Copy the following values into the SCM-4059 Local Postman environment. These tokens expire in 60 minutes.'
    Write-Output "USER_TOKEN=$userToken"
    Write-Output "ADMIN_TOKEN=$adminToken"
    Write-Output ''
}
Write-Output 'Services are ready at http://localhost:5001 (REST/SOAP/WebSocket) and localhost:5002 (gRPC).'
Write-Output 'The JWT signing key is stored in the ignored local .env file and is not committed.'
