param(
    [string]$Namespace = 'scm-4059',
    [int]$RentalPort = 5101,
    [int]$AvailabilityPort = 5102
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Push-Location $repo
$logDir = Join-Path $repo 'evidence/logs'
$forwardA = $null
$forwardB = $null
$savedEnv = @{}
$envNames = @('Jwt__SigningKey','Jwt__Issuer','Jwt__Audience','TEST_BASE_URL','TEST_GRPC_URL')
foreach ($name in $envNames) { $savedEnv[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
try {
    $key = if ($env:JWT_SIGNING_KEY) { $env:JWT_SIGNING_KEY } else { [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48)) }
    $env:JWT_SIGNING_KEY = $key
    $env:Jwt__SigningKey = $key
    $env:Jwt__Issuer = 'scm-4059.local'
    $env:Jwt__Audience = 'scm-4059-rental-api'

    $secret = @{
        apiVersion = 'v1'; kind = 'Secret'
        metadata = @{ name = 'scm-4059-jwt'; namespace = $Namespace }
        type = 'Opaque'
        stringData = @{ 'Jwt__SigningKey' = $key; 'Jwt__Issuer' = $env:Jwt__Issuer; 'Jwt__Audience' = $env:Jwt__Audience }
    } | ConvertTo-Json -Depth 8
    $secret | & kubectl apply -f - | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not apply the local runtime JWT Secret.' }
    & kubectl -n $Namespace rollout restart deployment/rental | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not restart Rental after updating its runtime key.' }
    & kubectl -n $Namespace rollout status deployment/rental --timeout=180s
    if ($LASTEXITCODE -ne 0) { throw 'Rental did not become ready after the key update.' }

    $env:TEST_BASE_URL = "http://127.0.0.1:$RentalPort"
    $env:TEST_GRPC_URL = "http://127.0.0.1:$AvailabilityPort"
    $kubectlPath = (Get-Command kubectl).Source
    $forwardA = Start-Process -FilePath $kubectlPath -ArgumentList @('-n',$Namespace,'port-forward','svc/rental',"$RentalPort`:8080") -WorkingDirectory $repo -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $logDir 'rental-port-forward.log') -RedirectStandardError (Join-Path $logDir 'rental-port-forward.err.log')
    $forwardB = Start-Process -FilePath $kubectlPath -ArgumentList @('-n',$Namespace,'port-forward','svc/availability',"$AvailabilityPort`:8080") -WorkingDirectory $repo -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $logDir 'availability-port-forward.log') -RedirectStandardError (Join-Path $logDir 'availability-port-forward.err.log')

    $deadline = [DateTime]::UtcNow.AddSeconds(40)
    do {
        Start-Sleep -Milliseconds 500
        try { Invoke-RestMethod "$($env:TEST_BASE_URL)/health" -TimeoutSec 2 | Out-Null; break }
        catch { if ([DateTime]::UtcNow -gt $deadline) { throw 'Rental did not answer through local port-forwarding.' } }
    } while ($true)

    $client = Join-Path $repo 'tests/ApiTestClient/bin/Release/net10.0/ApiTestClient.dll'
    & dotnet $client integration | Tee-Object -FilePath (Join-Path $logDir 'kubernetes-integration.log')
    if ($LASTEXITCODE -ne 0) { throw "Kubernetes integration checks failed with exit code $LASTEXITCODE" }
    & kubectl -n $Namespace get deployments,pods,services
}
finally {
    foreach ($process in @($forwardA, $forwardB)) {
        if ($null -ne $process) { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
    }
    foreach ($name in $envNames) { [Environment]::SetEnvironmentVariable($name, $savedEnv[$name], 'Process') }
    Pop-Location
}
