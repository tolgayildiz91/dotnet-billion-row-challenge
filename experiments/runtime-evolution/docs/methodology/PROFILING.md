# Targeted profiling observations

BenchmarkDotNet 0.15.8 ran a ShortRun on .NET 10.0.15 with the invariant double parser and a fixed-point UTF-8 kernel. One launch, three warmup iterations and three measured iterations were used per method. The verified inputs were 4,096 prepared temperature values. Mean decision time per field was 18.969 ns for double parsing and 1.132 ns for fixed-point UTF-8. The two paths have different input representations. File reading, line recognition, lookup and output formatting are outside this experiment.

The managed memory diagnoser showed no measured allocation per numeric operation on these prepared inputs. The active Windows plan remained Balanced following an unsuccessful BenchmarkDotNet power-plan request.

A separate diagnostic run requested JIT assembly for Conventional.TryTemperature. .NET 7.0.20 emitted two listings, and .NET 11.0.0 emitted a Tier0 listing. The diagnostic artifacts have different optimization contexts, so the code sizes alone establish no relationship to end-to-end performance. GC collections and managed allocation volume are captured for the core workload. GC pause time and hardware PMU counters are outside the reported measurements.

See the [microbenchmark project](../../benchmarks/Microbenchmarks/README.md) for the exact command and [methodology](BENCHMARK_PROTOCOL.md) for the independent process experiment.
