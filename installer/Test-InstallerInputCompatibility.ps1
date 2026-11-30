#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SupportedPayloadDirectory,
    [Parameter(Mandatory)][string]$SupportedReadinessPath,
    [Parameter(Mandatory)][string]$UnsupportedPayloadDirectory,
    [Parameter(Mandatory)][string]$UnsupportedReadinessPath,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$MissingIconsPayloadDirectory,
    [string]$MissingIconsReadinessPath,
    [string]$RestrictedReadersPayloadDirectory,
    [string]$RestrictedReadersReadinessPath,
    [string]$DotNetPath = 'dotnet'
)
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($MissingIconsPayloadDirectory) -ne [string]::IsNullOrWhiteSpace($MissingIconsReadinessPath)) {
    throw 'Provide both missing-icons payload and readiness paths, or neither.'
}
if ([string]::IsNullOrWhiteSpace($RestrictedReadersPayloadDirectory) -ne [string]::IsNullOrWhiteSpace($RestrictedReadersReadinessPath)) {
    throw 'Provide both restricted-readers payload and readiness paths, or neither.'
}
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw 'Use a new installer input fixture directory.' }
New-Item -ItemType Directory -Path $output | Out-Null
$results = [Collections.Generic.List[object]]::new()
$cases = @(@{ name = 'old-folder-restriction'; payload = $UnsupportedPayloadDirectory; readiness = $UnsupportedReadinessPath })
if (![string]::IsNullOrWhiteSpace($MissingIconsPayloadDirectory)) {
    $cases += @{ name = 'missing-built-in-icons'; payload = $MissingIconsPayloadDirectory; readiness = $MissingIconsReadinessPath }
}
if (![string]::IsNullOrWhiteSpace($RestrictedReadersPayloadDirectory)) {
    $cases += @{ name = 'restricted-readers'; payload = $RestrictedReadersPayloadDirectory; readiness = $RestrictedReadersReadinessPath }
}
$cases += @{ name = 'supported'; payload = $SupportedPayloadDirectory; readiness = $SupportedReadinessPath }
foreach ($case in $cases) {
    $name = $case.name
    $supported = $name -eq 'supported'
    $directory = Join-Path $output $name
    New-Item -ItemType Directory -Path $directory | Out-Null
    $probe = Join-Path $directory 'compiler-probe.ps1'
    @'
$ErrorActionPreference = 'Stop'
'reached' | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'compiler-reached.txt')
throw 'INPUT_COMPATIBILITY_FIXTURE_COMPILER_REACHED'
'@ | Set-Content -LiteralPath $probe -Encoding utf8NoBOM
    $arguments = @{
        Unsigned = $true
        PayloadDirectory = $case.payload
        ReadinessPath = $case.readiness
        IsccPath = $probe
        OutputDirectory = Join-Path $directory 'setup'
        DotNetPath = $DotNetPath
    }
    $failure = $null
    try {
        & (Join-Path $PSScriptRoot 'Build-Installer.ps1') @arguments *> (Join-Path $directory 'build.log')
    } catch { $failure = $_.Exception.Message }
    $compilerReached = Test-Path -LiteralPath (Join-Path $directory 'compiler-reached.txt')
    $reports = @(Get-ChildItem -LiteralPath $arguments.OutputDirectory -Filter 'input-compatibility-*.json' -File)
    if ($reports.Count -ne 1) { throw "Expected a compatibility report for $name. Failure: $failure" }
    $report = Get-Content -LiteralPath $reports[0].FullName -Raw | ConvertFrom-Json
    if ($supported) {
        if (!$compilerReached -or !$report.passed -or $failure -cne 'INPUT_COMPATIBILITY_FIXTURE_COMPILER_REACHED') {
            throw "Supported custom-folder payload did not reach the compiler after a passing check. Failure: $failure"
        }
    } elseif ($compilerReached -or $report.passed -or $failure -notlike 'Packaged input compatibility failed.*') {
        throw "The $name payload was not rejected before compilation. Failure: $failure"
    }
    if ($name -eq 'old-folder-restriction' -and @($report.checks | Where-Object {
        $_.name -eq 'Custom Live folder 1 supports the native sender.' -and $_.passed -ceq $false
    }).Count -ne 1) {
        throw 'The old payload must demonstrate failure of the custom-folder sender check.'
    }
    if ($name -eq 'missing-built-in-icons') {
        if ($report.error -or @($report.checks | Where-Object { $_.passed -ceq $false -and $_.name -eq 'The release embeds its EQ icon pack.' }).Count -ne 1) {
            throw 'The icon-free payload must demonstrate rejection of its missing icon pack.'
        }
    }
    if ($name -eq 'restricted-readers') {
        $opened = @($report.checks | Where-Object { $_.name -like 'Production * default reader opens and reads custom-folder fixture *' })
        $otherFailures = @($report.checks | Where-Object { !$_.passed -and $_.name -notlike 'Production *' })
        if ($report.error -or $opened.Count -ne 6 -or @($opened | Where-Object passed).Count -ne 0 -or $otherFailures.Count -ne 0) {
            throw 'The restricted-reader payload must pass sender/icon checks and fail actual custom-folder reader opens.'
        }
    }
    if (@(Get-ChildItem -LiteralPath $arguments.OutputDirectory -Filter '*Setup.exe' -File).Count) {
        throw 'The input fixture must not create an installer.'
    }
    $results.Add([ordered]@{ scenario = $name; passed = $true; compatibilityPassed = $report.passed; compilerReached = $compilerReached })
}
[ordered]@{ passed = $true; checks = $results; installerCreated = $false; installerLaunched = $false; gameplayInput = $false } |
    ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $output 'results.json') -Encoding utf8NoBOM
Write-Output 'PASS: incompatible payloads blocked before compilation; supported payload reached the compiler probe. No installer created or launched.'
