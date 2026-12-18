param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$logDir = Join-Path $repo 'evidence/logs'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$commit = (& git -C $repo rev-parse --short HEAD).Trim()
if ($LASTEXITCODE -ne 0 -or -not $commit) { throw 'Commit this checkout before running the pipeline.' }
$logPath = Join-Path $logDir "pipeline-$commit.log"
try {
    if (-not $env:Jwt__SigningKey -and -not $env:JWT_SIGNING_KEY) {
        $env:Jwt__SigningKey = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))
    } elseif (-not $env:Jwt__SigningKey) { $env:Jwt__SigningKey = $env:JWT_SIGNING_KEY }

    & (Join-Path $PSScriptRoot 'test.ps1') -Configuration $Configuration -NoTranscript 2>&1 | Tee-Object -FilePath $logPath -Append
    if ($LASTEXITCODE -ne 0) { throw 'Test stage failed. Images were not built or deployed.' }

    $tag = "1.0.$commit"
    $rentalImage = "scm-4059-rental:$tag"
    $availabilityImage = "scm-4059-availability:$tag"
    "Building $rentalImage" | Tee-Object -FilePath $logPath -Append
    & docker build --file (Join-Path $repo 'src/Rental.Service/Dockerfile') --tag $rentalImage $repo 2>&1 | Tee-Object -FilePath $logPath -Append
    if ($LASTEXITCODE -ne 0) { throw 'Rental image build failed.' }
    "Building $availabilityImage" | Tee-Object -FilePath $logPath -Append
    & docker build --file (Join-Path $repo 'src/Availability.Service/Dockerfile') --tag $availabilityImage $repo 2>&1 | Tee-Object -FilePath $logPath -Append
    if ($LASTEXITCODE -ne 0) { throw 'Availability image build failed.' }

    $context = (& kubectl config current-context 2>$null).Trim()
    if ($LASTEXITCODE -ne 0 -or -not $context) { throw 'No Kubernetes context is configured. Images were built, but deployment cannot continue.' }
    "Using Kubernetes context $context" | Tee-Object -FilePath $logPath -Append
    if ($context -match '^kind-') {
        if (-not (Get-Command kind -ErrorAction SilentlyContinue)) { throw 'This is a kind context but the kind executable is not installed.' }
        & kind load docker-image $rentalImage $availabilityImage --name ($context -replace '^kind-', '') 2>&1 | Tee-Object -FilePath $logPath -Append
        if ($LASTEXITCODE -ne 0) { throw 'Loading images into kind failed.' }
    }

    & kubectl apply -f (Join-Path $repo 'deploy/k8s/namespace.yaml') 2>&1 | Tee-Object -FilePath $logPath -Append
    if ($LASTEXITCODE -ne 0) { throw 'Namespace apply failed.' }
    $key = $env:Jwt__SigningKey
    if ([string]::IsNullOrWhiteSpace($key) -or [Text.Encoding]::UTF8.GetByteCount($key) -lt 32) { throw 'Runtime JWT key is missing or too short.' }
    $secret = @{
        apiVersion = 'v1'; kind = 'Secret'
        metadata = @{ name = 'scm-4059-jwt'; namespace = 'scm-4059' }
        type = 'Opaque'
        stringData = @{ 'Jwt__SigningKey' = $key; 'Jwt__Issuer' = 'scm-4059.local'; 'Jwt__Audience' = 'scm-4059-rental-api' }
    } | ConvertTo-Json -Depth 8
    $secret | & kubectl apply -f - 2>&1 | Tee-Object -FilePath $logPath -Append
    if ($LASTEXITCODE -ne 0) { throw 'Kubernetes Secret apply failed.' }
    & kubectl apply -f (Join-Path $repo 'deploy/k8s/availability.yaml') 2>&1 | Tee-Object -FilePath $logPath -Append
    if ($LASTEXITCODE -ne 0) { throw 'Availability deployment apply failed.' }
    & kubectl apply -f (Join-Path $repo 'deploy/k8s/rental.yaml') 2>&1 | Tee-Object -FilePath $logPath -Append
    if ($LASTEXITCODE -ne 0) { throw 'Rental deployment apply failed.' }
    & kubectl -n scm-4059 set image deployment/rental rental=$rentalImage 2>&1 | Tee-Object -FilePath $logPath -Append
    if ($LASTEXITCODE -ne 0) { throw 'Rental image update failed.' }
    & kubectl -n scm-4059 set image deployment/availability availability=$availabilityImage 2>&1 | Tee-Object -FilePath $logPath -Append
    if ($LASTEXITCODE -ne 0) { throw 'Availability image update failed.' }
    & kubectl -n scm-4059 rollout status deployment/availability --timeout=180s 2>&1 | Tee-Object -FilePath $logPath -Append
    if ($LASTEXITCODE -ne 0) { throw 'Availability rollout failed.' }
    & kubectl -n scm-4059 rollout status deployment/rental --timeout=180s 2>&1 | Tee-Object -FilePath $logPath -Append
    if ($LASTEXITCODE -ne 0) { throw 'Rental rollout failed.' }
    & kubectl -n scm-4059 get deployments,pods,services 2>&1 | Tee-Object -FilePath $logPath -Append
    "RESULT: pipeline passed for commit $commit with image tag $tag." | Tee-Object -FilePath $logPath -Append
}
finally { }
