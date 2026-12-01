<#
Creates the five projects of a backend module and wires the module into the Host.
Usage: .\tools\new-module.ps1 -Name Identity
Exit code: 0 done, 1 refused or failed. Nothing is overwritten.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Name
)

$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent $PSScriptRoot
$Backend = Join-Path $RepoRoot 'src/backend'
$ModuleDir = Join-Path $Backend "src/Modules/$Name"
$HostDir = Join-Path $Backend 'src/Host'
$HostProject = Join-Path $HostDir 'Host.csproj'
$ModulesFile = Join-Path $HostDir 'Modules.cs'
$UsingsMarker = '// <modules:usings>'
$RegisterMarker = '// <modules:register>'
$Utf8NoBom = New-Object System.Text.UTF8Encoding($false)

function Stop-Script([string]$Message) {
    Write-Host "ERROR: $Message"
    exit 1
}

function Write-LfFile([string]$Path, [string]$Text) {
    $lf = ($Text -replace "`r`n", "`n").TrimEnd("`n") + "`n"
    [System.IO.File]::WriteAllText($Path, $lf, $Utf8NoBom)
}

function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) {
        Stop-Script "dotnet $($args -join ' ') failed."
    }
}

function New-Csproj([string[]]$References, [bool]$AspNet) {
    $lines = @('<Project Sdk="Microsoft.NET.Sdk">')
    if ($AspNet) {
        $lines += '  <ItemGroup>'
        $lines += '    <FrameworkReference Include="Microsoft.AspNetCore.App" />'
        $lines += '  </ItemGroup>'
    }
    if ($References.Count -gt 0) {
        $lines += '  <ItemGroup>'
        foreach ($ref in $References) {
            $lines += "    <ProjectReference Include=`"$ref`" />"
        }
        $lines += '  </ItemGroup>'
    }
    $lines += '</Project>'
    return $lines -join "`n"
}

if ($Name -cnotmatch '^[A-Z][A-Za-z0-9]*$') {
    Stop-Script "invalid name '$Name'. Use PascalCase letters and digits, starting with a capital letter."
}
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Stop-Script 'dotnet is not installed.'
}
if (Test-Path -LiteralPath $ModuleDir) {
    Stop-Script "module '$Name' already exists at src/backend/src/Modules/$Name. Nothing was changed."
}
foreach ($file in $HostProject, $ModulesFile, (Join-Path $Backend 'Laundry.slnx')) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
        Stop-Script "missing file: $file"
    }
}

# Read Modules.cs first, so a missing marker stops the script before anything is written.
$modulesText = [System.IO.File]::ReadAllText($ModulesFile) -replace "`r`n", "`n"
$usingsPattern = '(?m)^([ \t]*)' + [regex]::Escape($UsingsMarker)
$registerPattern = '(?m)^([ \t]*)' + [regex]::Escape($RegisterMarker)
if ($modulesText -notmatch $usingsPattern -or $modulesText -notmatch $registerPattern) {
    Stop-Script "src/Host/Modules.cs must contain the lines '$UsingsMarker' and '$RegisterMarker'."
}

$bb = '../../../BuildingBlocks'
$layers = [ordered]@{
    Contracts      = @()
    Domain         = @("$bb/Domain/Laundry.BuildingBlocks.Domain.csproj")
    Application    = @(
        "../$Name.Domain/Laundry.$Name.Domain.csproj",
        "../$Name.Contracts/Laundry.$Name.Contracts.csproj",
        "$bb/Domain/Laundry.BuildingBlocks.Domain.csproj")
    Infrastructure = @(
        "../$Name.Application/Laundry.$Name.Application.csproj",
        "../$Name.Domain/Laundry.$Name.Domain.csproj")
    Api            = @(
        "../$Name.Application/Laundry.$Name.Application.csproj",
        "../$Name.Contracts/Laundry.$Name.Contracts.csproj",
        "../$Name.Infrastructure/Laundry.$Name.Infrastructure.csproj",
        "$bb/Api/Laundry.BuildingBlocks.Api.csproj")
}

$projects = @()
foreach ($layer in $layers.Keys) {
    $dir = Join-Path $ModuleDir "$Name.$layer"
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $csproj = Join-Path $dir "Laundry.$Name.$layer.csproj"
    Write-LfFile $csproj (New-Csproj $layers[$layer] ($layer -eq 'Api'))
    $projects += "src/Modules/$Name/$Name.$layer/Laundry.$Name.$layer.csproj"
}

$moduleClass = @"
using Laundry.BuildingBlocks.Api;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Laundry.$Name.Api;

public static class ${Name}Module
{
    public static IServiceCollection Add${Name}Module(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddEndpoints(typeof(${Name}Module).Assembly);
        return services;
    }
}
"@
Write-LfFile (Join-Path $ModuleDir "$Name.Api/${Name}Module.cs") $moduleClass

Push-Location $Backend
try {
    Invoke-Dotnet sln Laundry.slnx add --solution-folder "src/Modules/$Name" @projects
    Invoke-Dotnet add src/Host/Host.csproj reference "src/Modules/$Name/$Name.Api/Laundry.$Name.Api.csproj"
}
finally {
    Pop-Location
}

# dotnet writes CRLF and backslashes on Windows. Put LF and forward slashes back.
$refPattern = '(?m)^(\s*<ProjectReference Include=")([^"]*)(")'
$hostText = [System.IO.File]::ReadAllText($HostProject)
$hostText = [regex]::Replace($hostText, $refPattern, { param($m) $m.Groups[1].Value + $m.Groups[2].Value.Replace('\', '/') + $m.Groups[3].Value })
Write-LfFile $HostProject $hostText
$slnx = Join-Path $Backend 'Laundry.slnx'
Write-LfFile $slnx ([System.IO.File]::ReadAllText($slnx))

$modulesText = [regex]::Replace($modulesText, $usingsPattern, "`${1}using Laundry.$Name.Api;`n`${1}$UsingsMarker", 'None')
$modulesText = [regex]::Replace($modulesText, $registerPattern, "`${1}services.Add${Name}Module(configuration);`n`${1}$RegisterMarker", 'None')
Write-LfFile $ModulesFile $modulesText

Write-Host "Module '$Name' created in src/backend/src/Modules/$Name and added to the Host."
