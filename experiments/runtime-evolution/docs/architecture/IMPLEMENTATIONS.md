# Implementations

Track A uses a buffered StreamReader, String.Split, invariant double parsing and an ordinal Dictionary. Temperatures arrive with one decimal digit, so conversion from double to an integer number of tenths is exact over the supported range. The aggregate stores 64-bit sums and counts, and formatting rounds the exact mean to the nearest tenth.

Track B reads bytes into a pooled buffer and scans for LF. It keeps a short incomplete record between reads. A station is copied and decoded only when a new key is inserted into the open-addressed table. Equality checks handle hash collisions, and the sorted output uses decoded keys for Java-compatible UTF-16 order. Numeric parsing converts ASCII digits directly to integer tenths.

With requested parallel partitions, each worker opens a separate file handle and reads a line-aligned range. The enclosing loop sets a maximum concurrency. Near end of file, adjacent partitions can be empty. Each partition has a private table, and only completed summaries are merged. The runtime schedules those partitions, so requested partitions and active threads can differ.

The separate oracle uses a SortedDictionary, decimal parsing and decimal totals. It implements output formatting independently of the measured strategies. The suite also includes hand-authored output expectations and generated cases that force multibyte, buffer and partition boundaries.

The same-source and same-managed-IL conditions and their environment pins are described in the [benchmark protocol](../methodology/BENCHMARK_PROTOCOL.md).
