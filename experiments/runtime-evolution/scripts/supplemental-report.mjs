import { readFileSync, writeFileSync } from "node:fs";
import { join, resolve } from "node:path";

const resultPath = resolve(process.argv[2] ?? "results/processed");
const rows = JSON.parse(readFileSync(join(resultPath, "summary.json"), "utf8"));
const section = (heading, markdown) => "## " + heading + "\n\n" + markdown;
const table = (headers, values) => [
    "| " + headers.join(" | ") + " |", "| " + headers.map(() => "---").join(" | ") + " |",
    ...values.map(row => "| " + row.join(" | ") + " |")
].join("\n");
const seconds = row => row.wall.median.toFixed(3);
const range = metric => metric.min.toFixed(3) + "–" + metric.max.toFixed(3);
const runtimeOrder = (a, b) => parseInt(a.runtime) - parseInt(b.runtime);
const chunks = ["# Supplemental benchmark results"];
const scale = rows.filter(row => row.mode === "Scale").sort((a, b) => a.workers - b.workers);
if (scale.length) {
    chunks.push(section("Track B · 1B line-range partitions",
        table(["Requested partitions", "Runs", "Median (s)", "Range (s)", "Speedup", "Efficiency"],
            scale.map(row => [row.workers, row.n, seconds(row), range(row.wall),
                row.speedupVsOneWorker.toFixed(2) + "×", (row.parallelEfficiency * 100).toFixed(1) + "%"])) +
        "\n\nSpeedup uses the median of the single-partition condition from this session. The runtime schedules the requested partitions."));
}
const ladder = rows.filter(row => row.mode === "Ladder").sort((a, b) => a.variant.localeCompare(b.variant));
if (ladder.length) {
    chunks.push(section("Optimization ladder · .NET 11 · 100M",
        table(["Stage", "Runs", "Median (s)", "Range (s)", "Managed allocation MiB"],
            ladder.map(row => [row.variant, row.n, seconds(row), range(row.wall), (row.allocations.median / 2 ** 20).toFixed(2)])) +
        "\n\nThese are three-run exploratory conditions. The final UTF-8 stage changes the reader, numeric parser and lookup together."));
}
const candidates = rows.filter(row => row.mode === "C").sort(runtimeOrder);
if (candidates.length) {
    const common = candidates.filter(row => row.variant === "Common UTF-8");
    const tuned = candidates.filter(row => row.variant === "Runtime-tuned text");
    if (common.length === tuned.length && common.every((row, index) => row.runtime === tuned[index].runtime))
        chunks.push(section("Track C · runtime-tuned candidates · 100M",
            table(["Runtime", "Runs / condition", "Tuned text (s)", "Common UTF-8 (s)", "Fastest observed median"],
                common.map((row, i) => [row.runtime, row.n, seconds(tuned[i]), seconds(row),
                    row.wall.median < tuned[i].wall.median ? "Common UTF-8" : "Tuned text"])) +
            "\n\nEach runtime has a conventional-text candidate using the available dictionary APIs and the common buffered implementation. This is a bounded search over two candidates."));
}
const modes = rows.filter(row => row.mode === "D").sort(runtimeOrder);
if (modes.length) {
    chunks.push(section("Track D · JIT and Native AOT · 100M",
        table(["Runtime", "Deployment", "Runs", "Median (s)", "Startup (ms)", "Artifact (KiB)", "Peak (MiB)"],
            modes.map(row => [row.runtime, row.variant, row.n, seconds(row), (1000 * row.startup.median).toFixed(2),
                (row.executableBytes / 1024).toFixed(1), (row.peakWorkingSet.median / 2 ** 20).toFixed(1)])) +
        "\n\nStartup is the separate identity-only process. Artifact size compares the managed DLL with the native executable. The DLL relies on an installed shared runtime."));
}
const affinity = rows.filter(row => row.mode === "Affinity").sort(runtimeOrder);
if (affinity.length) {
    chunks.push(section("Same managed IL · process L3 group · 100M",
        table(["Runtime", "Affinity group", "Runs", "Median (s)", "Range (s)"],
            affinity.map(row => [row.runtime, row.variant, row.n, seconds(row), range(row.wall)])) +
        "\n\nThe same net6.0 artifacts ran with explicit process affinity. This sensitivity check used fewer rows than the default-scheduling headline experiment."));
}
writeFileSync(join(resultPath, "SUPPLEMENTAL.md"), chunks.join("\n\n") + "\n");
