#Requires -Version 7.0
param(
    [Parameter(Mandatory)] [string] $OutputRoot,
    [ValidateSet('fdd-jit', 'scd-jit', 'native-aot')] [string[]] $Deployment = @('fdd-jit', 'scd-jit', 'native-aot'),
    [string] $PackageCache,
    [switch] $UseEnvironmentLinker
)

$ErrorActionPreference = 'Stop'
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
if (Test-Path -LiteralPath $OutputRoot) {
    throw "Choose a new output directory: $OutputRoot"
}
New-Item -ItemType Directory -Path $OutputRoot | Out-Null
if ($PackageCache) {
    $env:NUGET_PACKAGES = [IO.Path]::GetFullPath($PackageCache)
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

Push-Location $PSScriptRoot
try {
    $sdk = dotnet --version
    if ($LASTEXITCODE -or $sdk -ne '11.0.101') {
        throw 'Install the SDK from global.json before running this experiment.'
    }

    foreach ($mode in $Deployment) {
        $selfContained = ($mode -ne 'fdd-jit').ToString().ToLowerInvariant()
        $aot = ($mode -eq 'native-aot').ToString().ToLowerInvariant()
        $destination = Join-Path $OutputRoot $mode
        $publishArgs = @('publish', 'src/DeploymentProbe.csproj', '-c', 'Release', '-f', 'net11.0',
            '-r', 'win-x64', '--output', $destination, '--artifacts-path', (Join-Path $OutputRoot "$mode-obj"),
            '--nologo', '--disable-build-servers', '-m:1', '-p:UseSharedCompilation=false',
            "-p:UseAppHost=$selfContained", "-p:SelfContained=$selfContained", "-p:PublishAot=$aot",
            '-p:PublishReadyToRun=false', '-p:PublishSingleFile=false', '-p:IlcInstructionSet=avx512')
        if ($mode -eq 'native-aot' -and $UseEnvironmentLinker) {
            Get-Command link.exe -CommandType Application -ErrorAction Stop | Out-Null
            if (!$env:LIB) { throw 'Set LIB to the MSVC and Windows SDK x64 library directories.' }
            $publishArgs += '-p:IlcUseEnvironmentalTools=true'
        }

        $timer = [Diagnostics.Stopwatch]::StartNew()
        & dotnet @publishArgs 2>&1 | Tee-Object -FilePath (Join-Path $OutputRoot "$mode.log") | Out-Host
        $exitCode = $LASTEXITCODE
        $timer.Stop()
        [ordered]@{
            sdk = $sdk
            deployment = $mode
            exitCode = $exitCode
            seconds = $timer.Elapsed.TotalSeconds
            arguments = $publishArgs
        } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $OutputRoot "$mode.json") -Encoding utf8NoBOM
        if ($exitCode -ne 0) {
            throw "Publish failed for $mode with exit code $exitCode."
        }
    }
}
finally {
    Pop-Location
}
