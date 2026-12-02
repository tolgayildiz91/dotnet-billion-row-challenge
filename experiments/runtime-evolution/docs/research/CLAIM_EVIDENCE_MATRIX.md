# Claim and evidence matrix

| Claim type | Required evidence | Limits |
|---|---|---|
| Dataset has exactly 1B valid rows | Generator manifest and independent full reference row count, matching initial and final SHA-256 | Scope is the synthetic dataset |
| Relative time and throughput | Per-condition median and repetitions in the completed full-scale session, matching verified output hash | Host, dataset and cache protocol apply |
| Upgrade alone | A2 application DLL, runtime config and deps SHA-256 across all runtime targets and observed CoreLib identity | Runtime bundle effect |
| Same-source retargeting | A1 common source fingerprint, TFM, artifact hashes and observed loaded runtime | TFM and runtime change together |
| Parser and allocation changes | B versus A1 on the same version with GC/allocation evidence | Bundle of implementation choices |
| Optimizer or architecture mechanism | Targeted ablation or profiling with corroborating evidence | General runtime release notes establish plausibility only |
| Java compatibility | Pinned upstream source and direct differential runs, plus documented exact midpoint policy | Canonical LF normalization applied |
