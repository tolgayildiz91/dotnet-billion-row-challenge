[CmdletBinding()]
param([Parameter(Mandatory)][string]$LogDirectory, [switch]$NativeAot,
    [ValidateSet('net7','net8','net9','net10','net11')][string[]]$NativeTargets = @('net7','net8','net9','net10','net11'))
$ErrorActionPreference = 'Stop'
$workspace = Split-Path $PSScriptRoot -Parent
$logs = [IO.Path]::GetFullPath($LogDirectory, (Get-Location).ProviderPath)
New-Item -ItemType Directory -Path $logs -Force | Out-Null
$previousPackages = $env:NUGET_PACKAGES
$previousHttpCache = $env:NUGET_HTTP_CACHE_PATH
$previousPluginCache = $env:NUGET_PLUGINS_CACHE_PATH
$previousScratch = $env:NUGET_SCRATCH
$previousPath = $env:PATH
$previousLib = $env:LIB
$env:NUGET_PACKAGES = Join-Path $logs 'nuget-packages'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $logs 'nuget-http'
$env:NUGET_PLUGINS_CACHE_PATH = Join-Path $logs 'nuget-plugins'
$env:NUGET_SCRATCH = Join-Path $logs 'nuget-scratch'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'

function Find-InstalledNativeTools {
    $studio = Join-Path $env:ProgramFiles 'Microsoft Visual Studio'
    $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/Lib'
    if (!(Test-Path $studio) -or !(Test-Path $kits)) { return }
    $sdk = Get-ChildItem -LiteralPath $kits -Directory | Where-Object {
        (Test-Path (Join-Path $_.FullName 'um/x64/kernel32.lib')) -and (Test-Path (Join-Path $_.FullName 'ucrt/x64/ucrt.lib'))
    } | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (!$sdk) { return }
    foreach ($release in (Get-ChildItem -LiteralPath $studio -Directory | Sort-Object Name -Descending)) {
        foreach ($edition in (Get-ChildItem -LiteralPath $release.FullName -Directory | Sort-Object Name)) {
            $toolsRoot = Join-Path $edition.FullName 'VC/Tools/MSVC'
            if (!(Test-Path $toolsRoot)) { continue }
            foreach ($tool in (Get-ChildItem -LiteralPath $toolsRoot -Directory | Sort-Object { [version]$_.Name } -Descending)) {
                $bin = Join-Path $tool.FullName 'bin/Hostx64/x64'
                if (!(Test-Path (Join-Path $bin 'link.exe'))) { continue }
                foreach ($layout in 'lib/x64', 'lib/onecore/x64') {
                    $library = Join-Path $tool.FullName $layout
                    if (Test-Path (Join-Path $library 'msvcrt.lib')) {
                        return [pscustomobject]@{
                            link = $bin
                            lib = @($library, (Join-Path $sdk.FullName 'um/x64'), (Join-Path $sdk.FullName 'ucrt/x64'))
                            msvc = $tool.Name
                            windowsSdk = $sdk.Name
                            layout = $layout
                        }
                    }
                }
            }
        }
    }
}

Push-Location $workspace
try {
    dotnet build src/Variants -c Release --nologo --disable-build-servers -m:1 -p:UseSharedCompilation=false |
        Tee-Object -FilePath (Join-Path $logs 'variants-jit.txt')
    if ($LASTEXITCODE -ne 0) { throw 'JIT variant build failed.' }
    if (!$NativeAot) { return }
    $pins = [ordered]@{ net7='7.0.20'; net8='8.0.34'; net9='9.0.23'; net10='10.0.15'; net11='11.0.0' }
    $environmentalTools = $null
    $statuses = foreach ($tfm in $NativeTargets) {
        $started = [DateTimeOffset]::UtcNow
        $version = $pins[$tfm]
        $log = Join-Path $logs "$tfm-native.txt"
        $arguments = @('publish', 'src/Variants', '-c', 'Release', '-f', "$tfm.0", '-r', 'win-x64',
            '--nologo', '--disable-build-servers', '-m:1', '-p:PublishAot=true', '-p:UseSharedCompilation=false',
            "-p:TargetFrameworks=$tfm.0")
        if ($tfm -eq 'net7') {
            $arguments += '-p:TargetLatestRuntimePatch=true'
        } else {
            $arguments += "-p:RuntimeFrameworkVersion=$version"
        }
        if ($environmentalTools) { $arguments += '-p:IlcUseEnvironmentalTools=true' }
        dotnet @arguments *> $log
        $status = $LASTEXITCODE
        if ($status -ne 0 -and !$environmentalTools -and (Select-String -Quiet -LiteralPath $log -Pattern 'vswhere.exe|Platform linker not found')) {
            $environmentalTools = Find-InstalledNativeTools
            if ($environmentalTools) {
                $env:PATH = $environmentalTools.link + ';' + $previousPath
                $env:LIB = $environmentalTools.lib -join ';'
                $log = Join-Path $logs "$tfm-native-environmental-tools.txt"
                dotnet @arguments -p:IlcUseEnvironmentalTools=true *> $log
                $status = $LASTEXITCODE
            }
        }
        $artifact = Join-Path $workspace "src/Variants/bin/Release/$tfm.0/win-x64/publish/Variants.exe"
        $ok = $status -eq 0 -and (Test-Path -LiteralPath $artifact -PathType Leaf)
        [pscustomobject]@{
            target = "$tfm.0"; runtime = $version; built = $ok; exitCode = $status
            seconds = ([DateTimeOffset]::UtcNow - $started).TotalSeconds
            executableBytes = if ($ok) { (Get-Item -LiteralPath $artifact).Length } else { $null }
            log = Split-Path $log -Leaf
            toolchain = if ($environmentalTools) {
                "$($environmentalTools.msvc) / $($environmentalTools.windowsSdk) / $($environmentalTools.layout)"
            } else { 'Default discovery' }
        }
    }
    ConvertTo-Json -InputObject @($statuses) -Depth 4 | Set-Content (Join-Path $logs 'native-build-status.json') -Encoding utf8
    $statuses | Format-Table | Out-Host
}
finally {
    Pop-Location
    $env:NUGET_PACKAGES = $previousPackages
    $env:NUGET_HTTP_CACHE_PATH = $previousHttpCache
    $env:NUGET_PLUGINS_CACHE_PATH = $previousPluginCache
    $env:NUGET_SCRATCH = $previousScratch
    $env:PATH = $previousPath
    $env:LIB = $previousLib
}
