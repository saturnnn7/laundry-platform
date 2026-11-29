<#
Tests the mTLS and ACL rules of the broker started by docker compose.
Exit code: 0 all passed, 1 a case failed, 2 the test could not run.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
# Exit codes of native commands are checked by hand.
$PSNativeCommandUseErrorActionPreference = $false

$RepoRoot = Split-Path -Parent $PSScriptRoot
$Compose = Join-Path $RepoRoot 'infra/compose/compose.yaml'
$Certs = Join-Path $RepoRoot 'certs'
$Script = Join-Path $PSScriptRoot 'test-broker-acl.sh'
$Network = 'laundry_default'
$StartHint = 'docker compose -f infra/compose/compose.yaml up -d --wait'

function Stop-Test([string]$Message) {
    Write-Host "ERROR: $Message"
    exit 2
}

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    Stop-Test 'docker is not installed.'
}
docker info *> $null
if ($LASTEXITCODE -ne 0) {
    Stop-Test 'docker does not answer. Start Docker Desktop and run the test again.'
}

$running = docker compose -f $Compose ps --status running --services
if ($LASTEXITCODE -ne 0 -or $running -notcontains 'mosquitto') {
    Stop-Test "the broker is not running. Run: $StartHint"
}

$missing = 'ca.crt', 'backend.crt', 'sim-0001.crt', 'sim-0002.crt' |
    Where-Object { -not (Test-Path -LiteralPath (Join-Path $Certs $_) -PathType Leaf) }
if ($missing) {
    Stop-Test "missing in certs/: $($missing -join ', '). Run: .\tools\gen-certs.ps1"
}

docker network inspect $Network *> $null
if ($LASTEXITCODE -ne 0) {
    Stop-Test "network $Network does not exist. Run: $StartHint"
}

$image = docker compose -f $Compose config --images | Where-Object { $_ -like 'eclipse-mosquitto:*' }
if (-not $image) {
    Stop-Test 'no eclipse-mosquitto image in the compose file.'
}

# Certificates of a second CA. They live outside the repo and only for this run.
$rogue = Join-Path ([System.IO.Path]::GetTempPath()) "laundry-rogue-$([guid]::NewGuid().ToString('N'))"
$code = 2
try {
    $output = & (Join-Path $PSScriptRoot 'gen-certs.ps1') -OutDir $rogue -Devices 1 2>&1
    if ($LASTEXITCODE -ne 0) {
        $output | ForEach-Object { Write-Host $_ }
        Stop-Test 'could not create the certificates of the second CA.'
    }

    docker run --rm --network $Network --entrypoint sh `
        -v "${Certs}:/certs:ro" `
        -v "${rogue}:/rogue:ro" `
        -v "${Script}:/test-broker-acl.sh:ro" `
        $image /test-broker-acl.sh
    $code = $LASTEXITCODE
}
finally {
    if (Test-Path -LiteralPath $rogue) {
        Remove-Item -LiteralPath $rogue -Recurse -Force
    }
}
exit $code
