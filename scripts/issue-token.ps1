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
Write-Output "$signingInput.$signature"
