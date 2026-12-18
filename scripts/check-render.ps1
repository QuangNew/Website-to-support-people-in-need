# Read-only production checks. No logins, email delivery or payment creation.
[CmdletBinding()]
param([switch]$CheckMail)
$ErrorActionPreference = 'Stop'
$base = 'https://reliefconnect-api-jgiu.onrender.com'
$origin = 'https://hotrocuutro.site'
function Test-ReliefResponse([string]$Path, [int]$Expected, [string]$Method = 'GET') {
    $headers = @{Origin=$origin}
    if ($Method -eq 'OPTIONS') {
        $headers['Access-Control-Request-Method']='POST'
        $headers['Access-Control-Request-Headers']='authorization,content-type'
    }
    $response = Invoke-WebRequest "$base$Path" -Method $Method -Headers $headers -SkipHttpErrorCheck -TimeoutSec 120 -MaximumRedirection 0
    if ($response.StatusCode -ne $Expected -or $response.Headers['Access-Control-Allow-Origin'] -notcontains $origin -or
        $response.Headers['Access-Control-Allow-Credentials'] -notcontains 'true') {
        throw "$Path returned $($response.StatusCode) or CORS mismatch"
    }
    if ($Expected -eq 200 -and $response.Headers['Content-Type'] -notmatch 'application/json') {
        throw "$Path did not return JSON"
    }
    Write-Host "OK $Method $Path ($Expected)"
}
foreach ($path in '/health','/api/map/pings','/api/zone','/api/supply','/api/social/posts?page=1&pageSize=1','/api/donation/history') {
    Test-ReliefResponse $path 200
}
Test-ReliefResponse '/api/auth/me' 401
Test-ReliefResponse '/api/auth/login' 204 'OPTIONS'
foreach ($hub in 'sos-alerts','direct-messages','notifications') {
    Test-ReliefResponse "/hubs/$hub/negotiate?negotiateVersion=1" 401 'POST'
}
if ($CheckMail) {
    # The probe authenticates to Gmail without sending any message.
    $key = az staticwebapp appsettings list -n reliefconnect-web -g reliefconnect-rg --only-show-errors --query properties.RC_RELAY_KEY -o tsv
    if ($LASTEXITCODE -ne 0 -or $key.Length -lt 40) { throw 'Relay settings unavailable' }
    $probe = Invoke-WebRequest "$origin/api/otp" -Method Post -Headers @{'X-Relay-Key'=$key} -Body '{"kind":"check"}' -ContentType 'application/json' -SkipHttpErrorCheck -MaximumRedirection 0 -TimeoutSec 45
    if ($probe.StatusCode -ne 204) { throw "SMTP check failed ($($probe.StatusCode)). Keep the previous backend." }
    Write-Host 'OK SMTP login. Delivery still requires a mailbox test.'
}
