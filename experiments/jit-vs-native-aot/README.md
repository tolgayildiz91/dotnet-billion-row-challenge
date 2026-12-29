# JIT vs Native AOT on one billion rows

This Windows x64 experiment changes the deployment and compilation mode of the same C# parser on .NET 11.0.1. The published build uses the parser from [parallel scaling](../parallel-scaling/), a small common entry point and source-generated JSON for runtime and process diagnostics.

The benchmark host used an AMD Ryzen 9 9950X3D with 16 physical cores, 32 logical processors, 64 GB of installed DDR5 RAM at 6000 MT/s and a Crucial T705 NVMe SSD.

## Prerequisites

- .NET SDK 11.0.101 and .NET runtime 11.0.1 x64.
- Python 3.12 or later (64-bit) and PowerShell 7.
- A Windows host with AVX-512BW. Full matrices use a single Windows processor group, 32 available logical processors and topology-compatible masks. A different compatible layout can pass `--masks masks.json`, keyed by worker count with hexadecimal mask values.
- Microsoft C++ x64 tools and a Windows SDK for Native AOT publish. The measured builds used MSVC 14.52 and Windows SDK 10.0.28000.0. If working in a developer shell with the linker on PATH and the x64 C/C++ and Windows SDK libraries in LIB, pass `-UseEnvironmentLinker`. [Native AOT prerequisites](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/)
- Space for the synthetic data and multiple publish directories. The 1B input is 13,285,256,115 bytes. Use an existing file when its hash matches [the dataset manifest](datasets.json).

## Build and verify

Run from this directory. Each publish command requires a fresh output directory. Substitute the local dataset and output directories as needed.

```powershell
$work = Join-Path $PWD 'work'
$data = Join-Path $work 'datasets'
New-Item -ItemType Directory -Force -Path $data | Out-Null
./build.ps1 -OutputRoot "$work/publish-1" -PackageCache "$work/packages"
./build.ps1 -OutputRoot "$work/publish-2" -PackageCache "$work/packages"

dotnet build ../parallel-scaling/src/DatasetGenerator/DatasetGenerator.csproj -c Release `
    --artifacts-path "$work/generator" --disable-build-servers
$generator = "$work/generator/bin/DatasetGenerator/release/DatasetGenerator.dll"
$sizes = [ordered]@{ '1k'=1000; '1m'=1000000; '10m'=10000000; '100m'=100000000; '1b'=1000000000 }
foreach ($size in $sizes.GetEnumerator()) {
    $file = "$data/measurements-v2-$($size.Key).txt"
    if (!(Test-Path -LiteralPath $file)) {
        dotnet exec --fx-version 11.0.1 $generator $file $size.Value 20261201
        if ($LASTEXITCODE) { throw "Dataset generation failed at $($size.Key)." }
    }
}

python verify.py --artifacts "$work/publish-1" --data $data --all-references
python verify.py --artifacts "$work/publish-2" --data $data
python run.py smoke --artifacts "$work/publish-1" --data $data --out "$work/smoke" --lock "$work/measurement.lock"
```

For a short smoke test, generate the 1K file and omit `--all-references`. The decimal oracle in the linked baseline code independently verifies the reference hashes. The semantic checks exercise signed temperatures, ties, Unicode, duplicate keys, empty input, partitions, parallel aggregation, invalid inputs and checked overflow.

## Measure

Use a quiet machine. The runner checks CPU load before each block and holds a shared lock. Reuse the same lock path for every concurrent entry point. The matrices select distinct output directories and retain the schedule, one excluded warm-up per arm, one record per process and an end-of-campaign verification receipt.

```powershell
foreach ($matrix in @('startup', 'scale', 'full', 'jit', 'confirm')) {
    $published = if ($matrix -eq 'confirm') { "$work/publish-2" } else { "$work/publish-1" }
    $seed = if ($matrix -eq 'confirm') { 20261229 } else { 20261228 }
    python run.py $matrix --artifacts $published --data $data --out "$work/$matrix" `
        --lock "$work/measurement.lock" --seed $seed
    if ($LASTEXITCODE) { throw "Campaign failed at $matrix." }
}
python run.py startup --artifacts "$work/publish-2" --data $data --out "$work/startup-repeat" `
    --lock "$work/measurement.lock" --seed 20261230
python summarize.py --out "$work/summary" --startup-confirmation "$work/startup-repeat" `
    "$work/startup" "$work/scale" "$work/full" "$work/jit" "$work/confirm"
```

To replicate publish timing, first populate the package cache with a publish outside the timed series. Use three new output directories and pass orders `scd-jit,native-aot,fdd-jit`, `fdd-jit,scd-jit,native-aot` and `native-aot,fdd-jit,scd-jit` through `-Deployment`. Supply those directories via `--publish-trials` after the campaign arguments to include CLI times in the summary.

## Evidence and limits

[Methodology](METHODOLOGY.md) · [Summary CSV](results/summary.csv) · [Summary JSON](results/summary.json) · [Paired ratios](results/paired.csv)

[Startup](charts/startup-dec28.png) · [Dataset scaling](charts/dataset-scaling-dec28.png) · [Worker scaling](charts/worker-scaling-dec28.png) · [Paired ratios and intervals](charts/paired-headline-dec28.png) · [32-worker confirmation](charts/confirmation-dec28.png) · [JIT settings](charts/jit-controls-dec28.png) · [Publish payload and time](charts/deployment-dec28.png)

Results apply to the supplied synthetic station and temperature distribution on one Windows host. The JSON includes counts, medians, ranges, variability and paired intervals. The input generator and aggregate schema are MIT-licensed under the repository [LICENSE](../../LICENSE). The original challenge and third-party references are credited in the [series notices](../runtime-evolution/docs/THIRD_PARTY_NOTICES.md).
