# Temperature parser microbenchmark

BenchmarkDotNet 0.15.8 is isolated to this optional benchmark. Its job launcher, timing, statistics and memory diagnoser meet the component-level measurement need. The package adds external framework and tooling dependencies only to this project. The end-to-end runner and source builds use platform libraries.

Run from the pinned SDK directory:

    dotnet restore benchmarks/Microbenchmarks --locked-mode
    dotnet run -c Release --no-restore --project benchmarks/Microbenchmarks -- --job short --filter '*TemperatureParsing*'

The inputs are pre-encoded so this measures numeric parsing on validated records. It excludes file reading, line recognition, object materialization, lookup and result formatting. Use the end-to-end data for application throughput. For a separate disassembly run, add --disasm and report diagnostic availability.
