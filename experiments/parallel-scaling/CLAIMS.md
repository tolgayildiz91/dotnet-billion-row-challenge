# Claim-to-evidence map

Numbers derive from [headline observations](results/headline-runs.csv), [processed measurements](results/measurements.csv) and the [structured evidence summary](results/article03.json). Paired JSON entries contain the cohort and config IDs for both arms and the wall times by block.

| Claim | Evidence and boundary |
| --- | --- |
| Discovery 0.953 s, 6/10 | `hot-confirm`, config 12; 97.85% median interval 0.937–1.052 s |
| Separate confirmation 0.958 s, 10/10 | `subsecond-confirm`, config 3; interval 0.948–0.984 s |
| 1.049B rows/s and 13.94 GB/s effective | Rows or bytes divided by the unrounded discovery median. Cache residency uncontrolled. |
| 68.06 MiB allocation, 75.18 MiB peak working set | Two discovery medians computed directly from byte counters of the ten processes |
| 12.13× speedup and 37.9% requested-partition efficiency | `confirm`, configs 14 and 19, constant process mask. DOP 32/28 paired interval spans parity. |
| Worker-local versus Monitor | `aggregation-fixed-mask` at 10M and `aggregation` at 100M. The 23.2903× ratio is the median of 7 paired DOP 8 blocks. |
| SMT, thread pinning and chunk scheduling | `topology`, `finalists`, `pinned-confirm`, `subsecond-confirm`. See paired intervals and accompanying null results. |
| 10.4% lower paired parser time | Specialized pinned/direct-tag pinned in `subsecond-confirm`. Multiple hot-path changes together. |
| 51.5% shorter than older 1.977 s | Confirmation median divided by historical median. Cross-session and unpaired. |
| 5.29 ms merge, 106.67 ms completion spread | Separate 32-partition `Parallel.For` diagnostic. Merge excludes formatting. |
| 0.788 s FileStream-only and 1.136 s parser | Separate paired file-delivery control. Differences do not decompose the headline time. |
| 433 checks and canonical output | [ParallelChecks.cs](src/Article03/ParallelChecks.cs) and [decimal reference](src/Experiment/Reference.cs); separate targeted [collision checks](verify_collisions.py). |
