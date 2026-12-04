# Parallel scaling of a billion-row UTF-8 aggregation

A .NET 11 parser processed **1,000,000,000 rows** from a **13,285,256,115-byte** synthetic file and produced the independently verified canonical result. On the test host, 32 dedicated workers pinned to 32 eligible logical processors across 16 physical cores gave a **0.953 s discovery median** with 6/10 runs below one second. The separate confirmation gave **0.958 s** with 10/10 below one second. Discovery's observed range was 0.920–1.061 s and confirmation's was 0.940–0.987 s.

![Individual discovery and confirmation processes with the one-second threshold](charts/publication-threshold.png)

## Workload and verification

Read UTF-8 `station;temperature` records. Aggregate exact integer tenths by station, then sort keys in ordinal UTF-16 order and output min/rounded mean/max using invariant formatting, ending in LF. The mean is rounded to the nearest tenth with ties toward positive infinity. The independent [decimal reference](src/Experiment/Reference.cs) produced the canonical result in a separate full run. The direct, specialized and scheduler code is in [Article03](src/Article03/), and the direct-tag scaling baseline is in [LegacyParser](src/LegacyParser/).

| Quantity | Full synthetic input |
| --- | --- |
| Generator | SplitMix64, seed 20261201 |
| Rows | 1,000,000,000 |
| Bytes | 13,285,256,115 |
| Stations | 512 |
| Input SHA-256 | `86a122fb769190014e371aace02d302208a20d5524268f0ef20f16695bcd2603` |
| Canonical output SHA-256 | `0c63b7c07ca6136d0990dd05e3a8b15dbfb0badd2e7bdb370eee73f83dc674f3` |

The generator chooses from 479 seven-byte station names, 17 nine-byte names and 16 ten-byte names. The source has 16 temperature templates per station. Name length admits a key to the packed path. A matching first slot is a further requirement. The alternative upstream-generator input has 100 million rows, 413 station names and 1,379,543,457 bytes. Its seed was not exposed by the Java generator. Re-generating that input produces a different file. [Dataset provenance and processed results](results/article03.json)

## Reproduce

From this directory on x64 Windows, install SDK 11.0.100, runtime 11.0.0 and Python 3.11+. The SDK pin disables roll-forward. The full input needs about 13.29 GB of disk space and the generator preserves a 2 GiB reserve. Check time and available space before running the full commands. The runner builds Release code and generates datasets in `datasets/` only when absent. It then hashes the dataset, runs the decimal reference and verifies every timed child against it. The same input is reused for later invocations.

```powershell
python reproduce.py smoke
python verify_collisions.py
python reproduce.py confirmation --workers 32 --repeat 10
python reproduce.py scaling --repeat 10
python reproduce.py scheduler --workers 32 --repeat 10
python reproduce.py file-control --workers 32 --repeat 10
```

The confirmation uses the same four arms as the original confirmation. It requires 32 logical processors eligible in one Windows processor group. For the Monitor controls, pass an eight-LP mask verified to select one LP per physical core. On the measured host only, the balanced four-cores-per-CCD mask was `0x05500550`. The following example assumes that exact topology.

```powershell
python reproduce.py monitor10m --mask 0x05500550 --repeat 10
python reproduce.py monitor100m --mask 0x05500550 --repeat 7
```

The smoke mode verifies five small-input parsing processes and runs the 433-check semantic suite. `verify_collisions.py` specifically exercises exact packed-slot collisions, equal short/long hash values, growth, 107-byte CRLF tails, AVX-512 fallback and the overlong-name rejection. These extra fixtures do not enter the performance dataset.

The runner reproduces key cases with its own recorded block seed and includes the same fresh-process timing boundary. It does not replay every campaign or reproduce the original absolute thermal and cache conditions. The original Release binary fingerprint was `5e93a4b74ee9915618becaeb120d94dde7eb44667959571721257ba492a45700` for `Article03.dll` in both headline series. The C# source is carried over from the measured source checkpoint. Project links and single-target build layout are adapted for this checkout. The runner records each rebuilt artifact's fingerprint and verifies that binaries and input remain unchanged. It checks the original canonical hash for the 1B file. Rebuilt DLL hashes can differ with the build path.

## Read the evidence

- [Methodology and limitations](METHODOLOGY.md) describes the timing boundaries, hardware, run exclusions and controls.
- [Headline process observations](results/headline-runs.csv) lists every point used in the threshold chart.
- [Processed measurement CSV](results/measurements.csv) gives campaign medians, spreads, settings and validation.
- [Measurement JSON](results/article03.json) includes selected medians, the numerator and denominator timing for every cited paired ratio, correctness categories and topology.
- [Claim-to-evidence map](CLAIMS.md) links the claims to individual experiments and explains their constraints.
- [Technical figures](charts/) includes SVG and PNG views of the selected comparisons.
- [Original .NET runtime experiment](../runtime-evolution/) and [single-worker analysis](https://medium.com/@tolgayildiz91/from-string-split-to-avx-512-processing-1-billion-rows-in-14-2-seconds-with-c-3310d95023a6) introduce the earlier measurements.

Original source is distributed under the [MIT License](../../LICENSE). The workload is inspired by the [Apache-2.0 upstream 1BRC](https://github.com/gunnarmorling/1brc/tree/db064194be375edc02d6dbcd21268ad40f7e2869), credited here for the challenge definition and alternate input generator. The Java source and large datasets are generated or obtained separately.
