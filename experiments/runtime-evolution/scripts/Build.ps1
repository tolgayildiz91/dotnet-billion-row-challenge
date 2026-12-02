[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    if ((dotnet --version) -ne '11.0.100') { throw 'The pinned .NET SDK 11.0.100 is required.' }
    foreach ($project in 'src/DatasetGenerator', 'src/Experiment') {
        dotnet build $project -c Release --nologo --disable-build-servers -m:1 -p:UseSharedCompilation=false
        if ($LASTEXITCODE -ne 0) { throw "Build failed for $project." }
    }
}
finally {
    Pop-Location
}
