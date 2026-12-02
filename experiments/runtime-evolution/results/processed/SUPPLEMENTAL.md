# Supplemental benchmark results

## Track B · 1B line-range partitions

| Requested partitions | Runs | Median (s) | Range (s) | Speedup | Efficiency |
| --- | --- | --- | --- | --- | --- |
| 1 | 5 | 22.076 | 21.211–23.184 | 1.00× | 100.0% |
| 2 | 5 | 11.278 | 10.989–11.430 | 1.96× | 97.9% |
| 4 | 5 | 6.145 | 5.663–7.331 | 3.59× | 89.8% |
| 8 | 5 | 3.331 | 3.168–3.740 | 6.63× | 82.8% |
| 16 | 5 | 2.120 | 2.053–2.412 | 10.41× | 65.1% |
| 32 | 5 | 1.977 | 1.832–2.506 | 11.17× | 34.9% |

Speedup uses the median of the single-partition condition from this session. The runtime schedules the requested partitions.

## Optimization ladder · .NET 11 · 100M

| Stage | Runs | Median (s) | Range (s) | Managed allocation MiB |
| --- | --- | --- | --- | --- |
| V0 · split | 3 | 8.823 | 7.920–9.113 | 15238.34 |
| V1 · span | 3 | 9.337 | 8.936–12.638 | 8371.89 |
| V2 · fixed-point | 3 | 5.668 | 5.488–5.786 | 8371.89 |
| V3 · ref update | 3 | 5.042 | 4.858–5.278 | 8371.89 |
| V4 · alternate key | 3 | 4.382 | 4.089–4.440 | 4582.53 |
| V5 · UTF-8 | 3 | 2.516 | 2.469–2.820 | 2.29 |

These are three-run exploratory conditions. The final UTF-8 stage changes the reader, numeric parser and lookup together.

## Track C · runtime-tuned candidates · 100M

| Runtime | Runs / condition | Tuned text (s) | Common UTF-8 (s) | Fastest observed median |
| --- | --- | --- | --- | --- |
| 6.0.36 | 3 | 4.762 | 3.854 | Common UTF-8 |
| 7.0.20 | 3 | 5.133 | 3.214 | Common UTF-8 |
| 8.0.34 | 3 | 5.488 | 2.728 | Common UTF-8 |
| 9.0.23 | 3 | 4.935 | 2.778 | Common UTF-8 |
| 10.0.15 | 3 | 4.038 | 2.375 | Common UTF-8 |
| 11.0.0 | 3 | 4.090 | 2.551 | Common UTF-8 |

Each runtime has a conventional-text candidate using the available dictionary APIs and the common buffered implementation. This is a bounded search over two candidates.

## Track D · JIT and Native AOT · 100M

| Runtime | Deployment | Runs | Median (s) | Startup (ms) | Artifact (KiB) | Peak (MiB) |
| --- | --- | --- | --- | --- | --- | --- |
| 7.0.20 | JIT | 3 | 3.391 | 80.99 | 27.0 | 24.9 |
| 7.0.20 | Native AOT | 3 | 2.865 | 38.76 | 3747.5 | 12.0 |
| 8.0.34 | JIT | 3 | 2.620 | 75.05 | 26.5 | 25.4 |
| 8.0.34 | Native AOT | 3 | 2.832 | 32.37 | 2729.5 | 12.4 |
| 9.0.23 | JIT | 3 | 2.567 | 67.59 | 26.5 | 25.4 |
| 9.0.23 | Native AOT | 3 | 3.067 | 37.38 | 2035.0 | 11.9 |
| 10.0.15 | Native AOT | 3 | 2.748 | 31.44 | 1968.5 | 11.6 |
| 10.0.15 | JIT | 3 | 3.025 | 132.21 | 27.0 | 30.7 |
| 11.0.0 | JIT | 3 | 2.512 | 76.03 | 27.0 | 31.1 |
| 11.0.0 | Native AOT | 3 | 3.113 | 30.24 | 1710.0 | 11.3 |

Startup is the separate identity-only process. Artifact size compares the managed DLL with the native executable. The DLL relies on an installed shared runtime.

## Same managed IL · process L3 group · 100M

| Runtime | Affinity group | Runs | Median (s) | Range (s) |
| --- | --- | --- | --- | --- |
| 6.0.36 | L3 32 MiB | 3 | 9.185 | 8.730–10.007 |
| 6.0.36 | L3 96 MiB | 3 | 8.677 | 8.645–9.287 |
| 11.0.0 | L3 32 MiB | 3 | 10.231 | 8.516–10.902 |
| 11.0.0 | L3 96 MiB | 3 | 7.913 | 7.893–8.739 |

The same net6.0 artifacts ran with explicit process affinity. This sensitivity check used fewer rows than the default-scheduling headline experiment.
