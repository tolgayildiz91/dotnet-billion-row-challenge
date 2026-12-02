# Supplemental experiments

These measurements answer narrower questions than the 1B A1/A2/B matrix. Keep dataset size, process count and execution mode visible in summaries.

## Optimization ladder

Every stage preserves canonical output. V0 is the same conventional loop linked from the core project. V1 splits with a span and skips per-row field arrays and temperature strings. V2 parses fixed-point decimal digits. V3 updates the dictionary value through a reference. V4 uses an alternate span key on supported targets. V5 switches to the shared buffered UTF-8 pipeline. V5 includes changes to reading, parsing and lookup. Do not attribute the entire V4-to-V5 difference to one mechanism.

## Runtime-focused candidates

The runtime-tuned text condition uses ref updates for .NET 6–8. It also uses alternate dictionary lookup for .NET 9–11. The common UTF-8 condition anchors the comparison. These are candidate comparisons, and their best result reflects the limited search space.

## Parallel partitions

The full-size Scale matrix uses Track B and increments the requested partition count. A partition has its own file reader and station table. The Windows scheduler and thread pool choose which threads actually execute concurrently. Efficiency divides speedup by the requested partition count. All scale figures use their own one-partition baseline.

## Native AOT

The JIT and Native AOT builds run the same linked parser code with a single worker. The identity command captures process launch plus minimal managed entry and output. The dataset run measures process launch through final exit. The DLL and native executable sizes describe each artifact. The JIT DLL relies on the installed shared runtime.

A deployment pair requires both artifacts to build and both processes to match the reference output. Missing native compiler or runtime support is reported per target. Framework-dependent library binding, ahead-of-time optimizations and deployment size are separate effects.

## L3 affinity confirmation

A supplemental A2 check holds the same net6.0 arithmetic and parser artifact constant, restricts each process to one observed Windows L3 processor group and verifies the applied process mask. The synthetic input contains 100 million rows. This supports a sensitivity check for the known topology. The main results used default scheduling.

## Commands

Build the ordinary variants using the pinned SDK and optionally prepare Windows x64 Native AOT binaries:

    ./scripts/BuildVariants.ps1 -LogDirectory reproduction/build
    ./scripts/BuildVariants.ps1 -LogDirectory reproduction/native -NativeAot

Use a previously verified reference from the core runner. Supply an unused result directory:

    node benchmarks/run-variants.mjs datasets/measurements.txt reproduction/quick reproduction/ladder 3 Ladder,C
    node benchmarks/run-variants.mjs datasets/measurements.txt reproduction/quick reproduction/deployment 3 D

For the platform-specific affinity control set BILLION_ROW_TOPOLOGY_JSON to the output of scripts/Environment.ps1 and use Affinity as the mode. The control requires two distinct Windows L3 processor groups.
