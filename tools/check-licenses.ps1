<#
Checks the license of every NuGet package of the backend solution.
Arguments are passed to the program as they are, for example: .\tools\check-licenses.ps1 --self-test
Exit codes: 0 all pass, 1 a package fails, 2 the tool could not do its job.
#>
$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent $PSScriptRoot

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Error 'dotnet was not found. Install the .NET 10 SDK.'
    exit 2
}

Push-Location $RepoRoot
try {
    & dotnet run tools/check-licenses.cs -- @args
    exit $LASTEXITCODE
}
finally {
    Pop-Location
}
