<#
Generates the local MQTT certificates (CA, broker, backend, devices) with
openssl in a throwaway container. Output goes to -OutDir (default: certs
in the repo root).
#>
[CmdletBinding()]
param(
    [string]$OutDir = 'certs',
    [ValidateRange(1, 9999)]
    [int]$Devices = 5,
    [ValidatePattern('^[A-Za-z0-9.-]+$')]
    [string]$ExtraDns
)

$ErrorActionPreference = 'Stop'

$Image = 'alpine/openssl:3.5.4'
$RepoRoot = Split-Path -Parent $PSScriptRoot

if (-not [System.IO.Path]::IsPathRooted($OutDir)) {
    $OutDir = Join-Path $RepoRoot $OutDir
}
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = (Resolve-Path -LiteralPath $OutDir).Path
$Script = Join-Path $PSScriptRoot 'gen-certs.sh'

$dockerArgs = @(
    'run', '--rm',
    '--entrypoint', 'sh',
    '-v', "${OutDir}:/certs",
    '-v', "${Script}:/gen-certs.sh:ro",
    '-e', 'OUT_DIR=/certs',
    '-e', "DEVICES=$Devices"
)
if ($ExtraDns) {
    $dockerArgs += @('-e', "EXTRA_DNS=$ExtraDns")
}
$dockerArgs += @($Image, '/gen-certs.sh')

& docker @dockerArgs
exit $LASTEXITCODE
