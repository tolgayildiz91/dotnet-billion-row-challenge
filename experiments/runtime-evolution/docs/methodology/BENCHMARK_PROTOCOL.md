# Benchmark protocol

## Comparison

| Condition | Artifact | Runtime | Workers |
|---|---|---|---:|
| A1 | Conventional source compiled for each target from net6.0 through net11.0 | Matching pinned patch | 1 |
| A2 | One net6.0 build, including identical DLL, runtime config and dependency manifest | Each pinned patch | 1 |
| B | Common buffered UTF-8 parser and accumulator, built per target | Matching pinned patch | 1 |
| Scale | Track B on net11.0 with line-aligned ranges and local aggregate tables | 11.0.0 | 1, 2, 4, 8, 16 and 32 |

Build with SDK 11.0.100 in Release and C# 10. Pin the framework on every process via the same dotnet exec entry point. Run on Windows x64. The workload reports the actual CoreLib path, framework description and CoreLib build metadata after every run. The runner checks the patch, target framework, architecture, dataset dimensions, worker count and the canonical stdout SHA-256. The runner verifies artifact hashes before invocation.

## Process and data

The end-to-end timer starts immediately before process launch and ends after child exit and closure of its output pipes. It therefore includes host and runtime startup, input processing, sorting, formatting and the compact metrics record. A separate in-process timer covers parsing through output flush, and excludes reporting of attribution and runtime identity.

Every session verifies the logical input SHA-256 and runs the independent decimal reference before its measurement blocks. It verifies the hash again after all blocks. Versions are balanced within each block and shuffled from a fixed seed. Launch a fresh process for each condition. Keep measurements sequential. The cache is uncontrolled following an explicit initial read, and runs may benefit from the OS file cache. The published workload uses ordinary uncompressed NTFS files.

An invalid run remains in the private evidence log with its failure reason. A session with invalid runs, a shortened schedule, a changed source fingerprint, or a changed input hash fails the summary gate. The five full-scale blocks are the headline sample. Smaller datasets and one-repeat screening estimate cost and explore test design.

## Statistics and scope

Report median, mean, min, max, sample standard deviation, CV and all run positions. Throughput uses the actual row and input byte counts divided by process-level seconds. The memory metric is process peak working set. CPU seconds, approximate CPU occupancy in one logical core, managed allocation volume and generation-specific GC counts supplement wall time. Collection counts and allocation volumes are diagnostic signals. They do not measure pause time.

The reading process has an independent pid and gets the same runtime configuration treatment for every condition. Parent runtime-tuning overrides with DOTNET_, COMPlus_, CORECLR_ or COREHOST_ prefixes are removed and telemetry is disabled. Framework defaults intentionally remain part of the comparisons. Windows power and security settings remain as observed.

See [input and output contract](INPUT_CONTRACT.md) and [threats to validity](THREATS_TO_VALIDITY.md).
