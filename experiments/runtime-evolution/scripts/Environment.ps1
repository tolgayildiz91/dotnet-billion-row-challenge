[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputFile)
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
[StructLayout(LayoutKind.Sequential)]
public struct MemorySnapshot {
    public uint Length;
    public uint Load;
    public ulong TotalPhysical;
    public ulong AvailablePhysical;
    public ulong TotalPage;
    public ulong AvailablePage;
    public ulong TotalVirtual;
    public ulong AvailableVirtual;
    public ulong AvailableExtended;
}
public static class HostInventory {
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GlobalMemoryStatusEx(ref MemorySnapshot memory);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetPhysicallyInstalledSystemMemory(out ulong memoryKb);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetLogicalProcessorInformationEx(uint relation, System.IntPtr buffer, ref uint bytes);
}
'@
$memory = [MemorySnapshot]::new()
$memory.Length = [Runtime.InteropServices.Marshal]::SizeOf($memory)
if (-not [HostInventory]::GlobalMemoryStatusEx([ref]$memory)) { throw 'Cannot read memory availability.' }
[uint64]$installedKb = 0
$installed = if ([HostInventory]::GetPhysicallyInstalledSystemMemory([ref]$installedKb)) { $installedKb * 1024 }

function Get-HardwareRelations([uint32]$Relationship) {
    [uint32]$length = 0
    [void][HostInventory]::GetLogicalProcessorInformationEx($Relationship, [IntPtr]::Zero, [ref]$length)
    if (!$length) { return }
    $buffer = [Runtime.InteropServices.Marshal]::AllocHGlobal([int]$length)
    try {
        if (![HostInventory]::GetLogicalProcessorInformationEx($Relationship, $buffer, [ref]$length)) { return }
        $bytes = [byte[]]::new($length)
        [Runtime.InteropServices.Marshal]::Copy($buffer, $bytes, 0, [int]$length)
        for ($offset = 0; $offset + 8 -le $length; $offset += $size) {
            $type = [BitConverter]::ToUInt32($bytes, $offset)
            $size = [BitConverter]::ToUInt32($bytes, $offset + 4)
            if ($type -ne $Relationship -or $size -lt 8 -or $offset + $size -gt $length) {
                throw 'Invalid Windows processor relationship.'
            }
            if ($Relationship -eq 0) {
                [pscustomobject]@{ simultaneousMultithreading = ($bytes[$offset + 8] -band 1) -ne 0 }
            } elseif ($Relationship -eq 2 -and $size -ge 56) {
                [pscustomobject]@{
                    level = $bytes[$offset + 8]
                    type = @('Unified', 'Instruction', 'Data', 'Trace')[[BitConverter]::ToUInt32($bytes, $offset + 16)]
                    lineBytes = [BitConverter]::ToUInt16($bytes, $offset + 10)
                    cacheBytes = [BitConverter]::ToUInt32($bytes, $offset + 12)
                    firstGroupMask = ('0x{0:x}' -f [BitConverter]::ToUInt64($bytes, $offset + 40))
                }
            }
        }
    } finally {
        [Runtime.InteropServices.Marshal]::FreeHGlobal($buffer)
    }
}
$drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot((Get-Location).Path))
$processor = (Get-Item -LiteralPath 'HKLM:\HARDWARE\DESCRIPTION\System\CentralProcessor\0').GetValue('ProcessorNameString').Trim()
$windows = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$dotnet = (Get-Command dotnet).Source
$frameworks = @('6.0.36', '7.0.20', '8.0.34', '9.0.23', '10.0.15', '11.0.0')
$workspace = Split-Path $PSScriptRoot -Parent
$references = Join-Path (Split-Path $dotnet -Parent) 'packs/Microsoft.NETCore.App.Ref'
$diskDevices = @(Get-ChildItem 'HKLM:\SYSTEM\CurrentControlSet\Enum\SCSI' -ErrorAction SilentlyContinue |
    Where-Object { $_.PSChildName -like 'Disk&Ven_*' } | ForEach-Object { $_.PSChildName })
$identity = foreach ($version in $frameworks) {
    $major = $version.Split('.')[0]
    $binary = Join-Path $workspace "src/Experiment/bin/Release/net$major.0/Experiment.dll"
    $probe = & $dotnet exec --fx-version $version $binary identity | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $probe.runtimeVersion -ne $version) { throw "Runtime identity failed for $version." }
    $probe.PSObject.Properties.Remove('corePath')
    $probe | Add-Member -NotePropertyName referencePackInstalled -NotePropertyValue (Test-Path (Join-Path $references $version))
    $probe
}
$csc = Join-Path (Split-Path $dotnet -Parent) 'sdk/11.0.100/Roslyn/bincore/csc.dll'
$cores = @(Get-HardwareRelations 0)
$caches = @(Get-HardwareRelations 2)
$data = [ordered]@{
    observedAt = [DateTimeOffset]::Now.ToString('o')
    processor = $processor
    logicalProcessors = [Environment]::ProcessorCount
    physicalCores = if ($cores.Count) { $cores.Count }
    cacheTopology = $caches
    architecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
    installedMemoryBytes = $installed
    usableMemoryBytes = $memory.TotalPhysical
    availableMemoryBytes = $memory.AvailablePhysical
    operatingSystem = [ordered]@{ family = 'Windows'; version = $windows.DisplayVersion; build = "$($windows.CurrentBuild).$($windows.UBR)" }
    storage = [ordered]@{ fileSystem = $drive.DriveFormat; visibleDiskDeviceModels = $diskDevices; volumeTotalBytes = $drive.TotalSize; volumeFreeBytes = $drive.AvailableFreeSpace }
    powerScheme = ((powercfg /getactivescheme) -split ' ' | Where-Object { $_ -match '^[0-9a-f]{8}-' })[0]
    sdk = '11.0.100'
    compiler = (& $dotnet exec --fx-version '11.0.0' $csc -version | Select-Object -First 1)
    node = (node --version)
    runtimeIdentity = @($identity)
}
$data | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $OutputFile -Encoding utf8
