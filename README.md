# The Billion Row Experiment

A reproducible C# performance study across .NET 6–11. The workload aggregates one billion temperature readings from a 13,285,256,115-byte synthetic file.

With CPU placement fixed, the unchanged managed binary's median paired wall-time reduction from .NET 6 to .NET 11 was **11.2%**. On .NET 11, the conventional and buffered UTF-8 medians were **71.43 s** and **20.22 s** (a **3.53×** speedup). The earlier campaign measured **148.808 GiB** and **2.29 MiB** of cumulative managed allocation for those implementations.

![One billion rows, six .NET versions, zero source changes](experiments/runtime-evolution/charts/article01-cover.png)

## Research questions

- What changes when the same C# source is rebuilt for each of six .NET targets?
- What changes when the complete managed application artifact stays fixed and only the loaded runtime changes?
- How much does a buffered UTF-8 implementation change time, allocation volume and peak working set?
- Which contrasts hold under controlled CPU placement and on a dataset from the upstream generator?

## Original results

The same net6.0 binary sorted and summarized a billion readings in a median 90.8 seconds on .NET 6 and 88.1 seconds on .NET 11. The timing ranges overlapped substantially. Rebuilding the same C# source for each version put the .NET 11 median at 79.7 seconds, with overlapping .NET 6 and .NET 11 ranges. A buffered UTF-8 rewrite produced identical output on .NET 11 in 23.8 seconds, about a 3.3× speedup over the rebuilt conventional .NET 11 program, based on the medians.

On .NET 11, the conventional and buffered implementations allocated median totals of 148.808 GiB and 2.29 MiB during aggregation and output. Their median lifetime peak process working sets were 76.2 MiB and 31.5 MiB. These are different measurements.

| Runtime | A1 median (s) | A1 range (s) | A2 median (s) | A2 range (s) | B median (s) | B range (s) |
|---|---:|---:|---:|---:|---:|---:|
| 6.0.36 | 94.6 | 85.9–141.6 | 90.8 | 83.7–134.6 | 38.6 | 31.5–44.4 |
| 7.0.20 | 104.0 | 96.0–142.7 | 100.7 | 89.7–143.1 | 32.0 | 29.1–37.6 |
| 8.0.34 | 112.9 | 88.5–149.9 | 97.4 | 94.2–140.2 | 32.4 | 25.3–37.5 |
| 9.0.23 | 128.5 | 93.3–144.0 | 94.7 | 87.1–133.2 | 27.1 | 23.2–31.1 |
| 10.0.15 | 80.3 | 75.6–110.7 | 89.3 | 77.5–113.6 | 22.7 | 21.7–34.2 |
| 11.0.0 | 79.7 | 77.4–119.7 | 88.1 | 75.5–129.1 | 23.8 | 21.4–29.8 |

The 1B dataset is 13,285,256,115 bytes. Five fresh processes per condition ran on Windows 26H2 build 26300.9974 with an AMD Ryzen 9 9950X3D (16 cores, 32 threads), 64 GB of RAM running at 6000 MT/s, and a Crucial T705 NVMe SSD. The input was an uncompressed NTFS file. The OS file cache was uncontrolled after the verification and reference passes.

- [Interactive dashboard](experiments/runtime-evolution/dashboard/index.html)
- [Processed CSV](experiments/runtime-evolution/results/processed/summary.csv)
- [Controlled campaign summary](experiments/runtime-evolution/results/controlled/summary.csv)
- [Paired block comparisons](experiments/runtime-evolution/results/controlled/paired.json)
- [Controlled procedure and upstream dataset](experiments/runtime-evolution/docs/methodology/CONTROLLED_PROTOCOL.md)
- [Dataset manifests](experiments/runtime-evolution/results/datasets/)
- [Methodology](experiments/runtime-evolution/docs/methodology/BENCHMARK_PROTOCOL.md)
- [Limitations](experiments/runtime-evolution/docs/methodology/THREATS_TO_VALIDITY.md)
- [Optimization, deployment and scaling methods](experiments/runtime-evolution/docs/methodology/SUPPLEMENTAL_PROTOCOL.md)

## Controlled follow-up

The full-scale follow-up ran ten fresh processes per condition. Placement was fixed to the whole 32 MiB L3 group.

![Controlled one-billion-row median times for the same managed binary on .NET 6–11](experiments/runtime-evolution/charts/article01-controlled-runtime.png)

| Track | Runtime | Median (range), seconds | CV |
| --- | --- | --- | --- |
| A2 | 6.0.36 | 80.58 (80.22–82.95) | 1.4% |
| A2 | 7.0.20 | 84.35 (83.61–86.26) | 1.1% |
| A2 | 8.0.34 | 87.41 (84.50–89.36) | 1.9% |
| A2 | 9.0.23 | 82.51 (80.62–87.53) | 2.3% |
| A2 | 10.0.15 | 72.41 (71.68–75.87) | 1.9% |
| A2 | 11.0.0 | 71.60 (71.04–76.51) | 2.9% |
| A1 | 11.0.0 | 71.43 (70.64–72.55) | 1.0% |
| B | 11.0.0 | 20.22 (20.13–20.69) | 0.9% |

The median paired wall-time ratio (.NET 11 ÷ .NET 6 A2) was 0.888. The 97.85% order-statistic interval was 0.878–0.922. All interval values indicate shorter times on .NET 11. This interval assumes independent, comparable blocks. The result applies to this workload and placement.

On .NET 11, the original medians were 79.7 s for the retargeted build and 88.1 s for the unchanged `net6.0` build. With placement fixed, the paired unchanged-to-retargeted ratio had a median of 1.006 and a 97.85% interval of 0.9996–1.0534, which includes parity. The controlled run leaves the retargeting effect unresolved.

A separate 100M run used 413 stations and 1,379,543,457 bytes from the upstream Java generator. On .NET 11 with the upstream input, A1 took 8.64 (8.58–8.77) s and B took 2.44 (2.44–2.46) s, shown as medians with observed ranges. With the synthetic input, A1 took 7.52 (7.49–7.67) s and B took 2.23 (2.21–2.23) s. Station mix, row length and temperature support differ together.

## Workload

Aggregate UTF-8 station temperature readings into sorted minima, arithmetic means and maxima. This implementation uses exact tenths and Java-compatible ordinal sorting. The primary synthetic generator uses 512 stations and 16 values per station. The upstream 100M experiment varies station names, lengths, cardinality and temperature distribution together. [Original challenge](https://github.com/gunnarmorling/1brc)

| Track | Comparison |
|---|---|
| A1 | Same C# source compiled for each target and run on its matching patch |
| A2 | One net6.0 DLL, runtime config and dependency manifest run across all six patches |
| B | Same buffered UTF-8 implementation compiled per target, with a separate parallel scaling series |
| C | Runtime-specific candidates on 100M samples |
| D | JIT and Native AOT deployment pilots |

The harness verifies runtime identity and checks each timed process against a separate decimal aggregate and formatter. The tests also cover Unicode sorting, exact tie handling and partition boundaries. The original Java baseline provides a separate cross-check for the synthetic 1B output. Compare times within their recorded campaign and scope. The OS file cache was uncontrolled and the machine represents one Windows desktop.

## Reproduce on Windows x64

Install .NET SDK 11.0.100, Node.js 22 or later, PowerShell 7 and the pinned .NET runtimes 6.0.36, 7.0.20, 8.0.34, 9.0.23, 10.0.15 and 11.0.0. The build also needs framework reference packs for the six targets. Install the matching targeting packs for offline builds or allow the SDK to restore missing packs from NuGet. The benchmark runner uses Node.js built-in modules.

    cd experiments/runtime-evolution
    ./scripts/Build.ps1
    node tests/correctness.mjs
    New-Item -ItemType Directory -Force datasets | Out-Null
    dotnet src/DatasetGenerator/bin/Release/net11.0/DatasetGenerator.dll datasets/measurements.txt 10000000 20261201
    node benchmarks/run.mjs datasets/measurements.txt reproduction/quick 1 A1,A2,B
    node scripts/summarize.mjs reproduction/summary reproduction/quick

Use 100000000 or 1000000000 rows and an unused filename for larger data. Set repetitions to 5 for headline runs. The 1B input requires about 13.3 GB of free space plus the generator’s configurable reserve.

To import an original 1BRC input, run node scripts/InspectDataset.mjs with the file path to generate its verification manifest, then point the runner at that file. Generated input and raw local session directories are excluded from version control.

The generator’s SHA-256 for 1B rows is 86a122fb769190014e371aace02d302208a20d5524268f0ef20f16695bcd2603. The expected canonical UTF-8 output SHA-256 is 0c63b7c07ca6136d0990dd05e3a8b15dbfb0badd2e7bdb370eee73f83dc674f3. Use these hashes when repeating the experiment on another machine. Compiler-embedded source paths can change file-level DLL hashes across checkouts.

Clone or download the repository and open experiments/runtime-evolution/dashboard/index.html to run the static dashboard. To regenerate the headline charts using Python 3 and Pillow, run from experiments/runtime-evolution:

    python -m pip install Pillow==12.3.0
    python scripts/charts.py results/processed/summary.json reproduction/charts reproduction/covers
    python scripts/article-charts.py results/processed/summary.json reproduction/charts reproduction/covers

## Five-part research series

1. [One Billion Rows. Six .NET Versions. Zero Source Changes.](https://medium.com/@tolgayildiz91/one-billion-rows-six-net-versions-zero-source-changes-0db93b941568)
2. [From String.Split to AVX-512: Processing 1 Billion Rows in 14.2 Seconds with C#](https://medium.com/@tolgayildiz91/from-string-split-to-avx-512-processing-1-billion-rows-in-14-2-seconds-with-c-3310d95023a6)
3. [One Billion Rows in Under One Second with C# and .NET 11](https://medium.com/@tolgayildiz91/one-billion-rows-in-under-one-second-with-c-and-net-11-9bd323d43a4d)
4. **JIT vs Native AOT on .NET 11 With One Billion Rows** · [Reproduction package](experiments/jit-vs-native-aot/).
5. **How Fast Can C# Really Go?** · Upcoming.

## Contributing

For a benchmark improvement or correction, provide runtime identity, selected dataset and output hashes, a correctness reproduction and measured differences under comparable conditions. [Prior art](experiments/runtime-evolution/docs/research/PRIOR_ART.md) · [Third-party notices](experiments/runtime-evolution/docs/THIRD_PARTY_NOTICES.md) · [MIT license](LICENSE)

## Parallel scaling

The 32-worker .NET 11 configuration processed the complete 1B workload in a discovery median of 0.953 s, with 6 of 10 runs below one second. A separate confirmation returned a 0.958 s median and all 10 runs below one second. The fixed-mask synchronization controls, affinity and SMT tests, parser source, and verified reproduction commands are in the [parallel scaling experiment](experiments/parallel-scaling/).
