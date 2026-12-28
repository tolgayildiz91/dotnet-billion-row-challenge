# Methodology

## Workload and artifacts

The synthetic generator draws from 512 UTF-8 station names and 16 temperature values per station. The input contains LF-delimited decimal readings. Each worker scans its assigned byte range, aligns to record boundaries and builds worker-local aggregates. A final merge emits sorted min/mean/max values with exact-tenths arithmetic. The reader uses the Article 03 fast-tag AVX-512 path. Its first-slot short-key hit is sensitive to station key distribution. The [dataset manifest](datasets.json) pins the byte length, row count, observed station count, seed, input hash and independent decimal-output hash at each scale.

The shared source targets Release `net11.0`/`win-x64` with SDK 11.0.101 and runtime 11.0.1. All configurations use Workstation GC and a 1 MiB parser buffer setting. The FDD arm runs the application DLL through `dotnet exec --fx-version 11.0.1`. The SCD arm launches the published apphost and its bundled CoreCLR. The two CoreCLR files match byte for byte. Application ReadyToRun is off. Framework libraries can already contain precompiled code. Native AOT uses an AVX-512 compilation target and an executable without an application CLR header or a bundled standalone CoreCLR. Identity checks require the matching runtime, x64 architecture, AVX-512BW and the expected dynamic-code support. [Deployment modes](https://learn.microsoft.com/en-us/dotnet/core/deploying/) · [Native AOT](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/)

## Placement and ordering

The measured host is an AMD Ryzen 9 9950X3D with 16 physical cores, 32 logical processors, two L3 groups (96 MiB and 32 MiB), 64 GB DDR5-6000, a Crucial T705 and Windows 11 Pro x64 build 26300.10251. Windows reported the Balanced power plan. The process mask is inherited from the parent and checked after process creation. The linked reader pins each dedicated worker to its assigned logical processor and checks that placement before and after its work. Other runtime threads can run within the process mask.

| Workers | Process mask | Placement |
| --- | --- | --- |
| 1 | `0x1000000` | One logical processor on the 32 MiB L3 group |
| 8 | `0x55550000` | One sibling per physical core on the 32 MiB group |
| 16 | `0x55555555` | One sibling per physical core across both groups |
| 32 | `0xffffffff` | Both SMT siblings across both groups |

Each block contains one fresh process per condition. The runner rotates a seeded permutation, randomizing the rotation order. Full cycles place each condition once in every sequence position. Each matrix begins with one excluded warm-up per condition. The quiet-host gate waits for no more than 5% aggregate CPU in a 600 ms Windows `GetSystemTimes` sample before every block. The runner preserves invalid records and ends an incomplete campaign if host load stays above threshold for 30 seconds. An abandoned initial startup attempt is excluded as a whole. The renewed complete campaign supplies the startup results. Valid runs in completed campaigns are all included regardless of speed.

## Boundaries and uncertainty

Wall time includes process launch, stdio, workload and exit. The identity command only writes a deployment stamp. The 1K case measures real file processing. The work timer starts immediately before the reader and ends after canonical stdout flush. Managed allocation and collections cover that work interval. Peak working set is the process high-water mark through the sample. Private bytes and process CPU time are sampled after processing. The published process footprint excludes the shared framework only for FDD. Directory totals include PDBs and payload totals omit them. Publish times cover the CLI invocation, with fresh intermediate and output directories and a warm package cache. Full compiler-only and cold-cache build times are unavailable.

The parent hashes artifacts and every dataset before and after measurement. That validation and the warm-up runs influence Windows file-cache residency. Effective throughput is bytes or rows processed per wall second. Device I/O, active per-core frequency and temperature were not measured. Local system activity can affect individual workers even when the total CPU gate passes.

Summary medians include every valid sample in the completed matrix. CV is sample SD divided by the mean. IQR uses inclusive quartiles. Each matched ratio uses conditions from the same block. The exact sign-test order-statistic interval for the median ratio uses the narrowest symmetric range with at least 95% nominal coverage, under independent comparable blocks. Intervals apply per comparison and have no multiple-comparison adjustment. Measurements at different worker counts also change affinity and partitions. The separate confirmation uses newly published outputs, a fresh ordering seed and the same read and correctness protocol.

An identity and 1K confirmation reuses the second publish with its own ordering seed and 30 fresh processes per condition. Its estimates are kept alongside the initial startup matrix.

The 32-worker billion-row confirmation showed time drift. In an exploratory split of blocks 1–6 and 7–12, every arm had a higher median in the later blocks. The matched AOT/FDD median moved from 1.061 to 1.009. The complete 12-block series supplies the headline. The time split and [confirmation chart](charts/confirmation-dec28.png) explain why the nominal interval and small parallel difference are scoped to this campaign.

Dynamic PGO controls affect the JIT conditions. Disabling tiering changes the entire tiering policy. The benchmark measures the resulting application, including the runtime and library behavior. Attributing the timing to specific instructions, runtime optimizations or microarchitectural counters requires separate evidence. [Compilation settings](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/compilation)
