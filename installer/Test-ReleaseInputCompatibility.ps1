#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PayloadDirectory,
    [Parameter(Mandatory)][string]$OutputPath,
    [string]$DotNetPath = 'dotnet'
)
$ErrorActionPreference = 'Stop'
$payload = (Resolve-Path -LiteralPath $PayloadDirectory).Path
$report = [IO.Path]::GetFullPath($OutputPath)
if (Test-Path -LiteralPath $report) { throw 'Use a new release input compatibility report.' }
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$runner = $report + '.runner'
if (Test-Path -LiteralPath $runner) { throw 'Use a new compatibility runner directory.' }
New-Item -ItemType Directory -Path $runner -Force | Out-Null
$dotnet = (Get-Command $DotNetPath -ErrorAction Stop).Source
$project = Join-Path $repo 'probes/ReleaseInputCheck/ReleaseInputCheck.csproj'
$binary = Join-Path $runner 'bin'
$intermediate = (Join-Path $runner 'obj') + [IO.Path]::DirectorySeparatorChar
& $dotnet build $project -c Release -o $binary --configfile (Join-Path $repo 'probes/FloatingHotbar/NuGet.Config') `
    ('-p:BaseIntermediateOutputPath=' + $intermediate) -p:UseSharedCompilation=false
if ($LASTEXITCODE -ne 0) { throw 'Could not build the isolated release input checker.' }
& $dotnet (Join-Path $binary 'ReleaseInputCheck.dll') $payload $report
if ($LASTEXITCODE -ne 0) { throw "Packaged input compatibility failed. See $report" }
