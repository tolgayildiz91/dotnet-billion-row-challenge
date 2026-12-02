import { readFileSync, writeFileSync, mkdirSync } from "node:fs";
import { basename, join } from "node:path";
import { createHash } from "node:crypto";

const [out, ...directories] = process.argv.slice(2);
if (!out || !directories.length)
    throw new Error("Usage: node scripts/summarize.mjs OUTPUT_DIR SESSION_DIR...");
const parse = (directory, name) => JSON.parse(readFileSync(join(directory, name), "utf8"));
const sha256 = data => createHash("sha256").update(data).digest("hex");

function statistics(values) {
    const sorted = [...values].sort((a, b) => a - b);
    const middle = Math.floor(sorted.length / 2);
    const median = sorted.length % 2 === 0 ? (sorted[middle - 1] + sorted[middle]) / 2 : sorted[middle];
    const mean = sorted.reduce((sum, value) => sum + value, 0) / sorted.length;
    const sd = sorted.length > 1
        ? Math.sqrt(sorted.reduce((sum, value) => sum + (value - mean) ** 2, 0) / (sorted.length - 1))
        : null;
    return { median, mean, min: sorted[0], max: sorted.at(-1), sd, cvPercent: sd === null || mean === 0 ? null : 100 * sd / mean };
}

const summary = [];
const releasedRuns = [];
for (const directory of directories) {
    const session = parse(directory, "session.json");
    const complete = parse(directory, "completed.json");
    const reference = parse(directory, "reference.json");
    const rawText = readFileSync(join(directory, "runs.ndjson"), "utf8");
    const raw = rawText.trim().split("\n").map(line => JSON.parse(line));
    const scheduled = session.schedule.flat();
    if (complete.invalid || !complete.sourceUnchanged || complete.finalHash !== session.dataset.sha256
            || raw.length !== scheduled.length || reference.exitCode !== 0)
        throw new Error("Incomplete or rejected session " + directory);
    const conditions = new Map();
    for (const [ordinal, row] of raw.entries()) {
        const { mode, runtime, tfm, workers, binarySha256, runtimeConfigSha256, depsSha256 } = row.config;
        const expected = scheduled[ordinal];
        const projected = { mode, runtime, tfm, workers, binarySha256, runtimeConfigSha256, depsSha256 };
        if (Object.entries(projected).some(([key, value]) => value !== expected[key]) ||
                !row.correct || row.exitCode !== 0 || row.outputSha256 !== reference.outputSha256 ||
                row.referenceOutputSha256 !== reference.outputSha256 || row.datasetSha256 !== session.dataset.sha256 ||
                row.sourceSha256 !== session.sourceSha256 || row.rows !== session.dataset.rows || row.bytes !== session.dataset.bytes)
            throw new Error("Run " + row.id + " did not pass provenance checks.");
        const { framework, runtimeVersion, coreLibrary, coreInformationalVersion, coreFileVersion, architecture, targetFramework, serverGc,
            instructionSets: { sse2, sse42, avx2, avx512F } } = row.metrics.identity;
        const identity = { framework, runtimeVersion, coreLibrary, coreInformationalVersion, coreFileVersion, architecture,
            targetFramework, serverGc, instructionSets: { sse2, sse42, avx2, avx512F } };
        const { stations, bufferBytes, workSeconds, allocatedBytes, gcCollections, peakWorkingSetBytes, cpuSeconds } = row.metrics;
        const metrics = { stations, bufferBytes, workSeconds, allocatedBytes, gcCollections, peakWorkingSetBytes, cpuSeconds };
        const publicRun = {
            session: basename(directory), id: row.id, block: row.block, position: row.position,
            startedAt: row.startedAt, ...projected, rows: row.rows, bytes: row.bytes,
            datasetSha256: row.datasetSha256, sourceSha256: row.sourceSha256, outputSha256: row.outputSha256,
            correct: true, wallSeconds: row.wallSeconds, rowsPerSecond: row.rowsPerSecond, bytesPerSecond: row.bytesPerSecond,
            availableMemoryBytes: row.availableMemoryBytes, ...metrics, identity
        };
        releasedRuns.push(publicRun);
        const id = [mode, runtime, tfm, workers].join("/");
        if (!conditions.has(id))
            conditions.set(id, []);
        conditions.get(id).push(publicRun);
    }
    for (const values of conditions.values()) {
        if (values.length !== session.repeats)
            throw new Error("A run condition has too few repeats.");
        const { mode, runtime, tfm, workers, rows, bytes, datasetSha256, outputSha256, session: id } = values[0];
        summary.push({ session: id, mode, runtime, tfm, workers, rows, bytes, datasetSha256, outputSha256,
            sourceSha256: session.sourceSha256, rawEvidenceSha256: sha256(rawText), n: values.length,
            wall: statistics(values.map(r => r.wallSeconds)),
            work: statistics(values.map(r => r.workSeconds)),
            throughput: statistics(values.map(r => r.rowsPerSecond)),
            inputBytesPerSecond: statistics(values.map(r => r.bytesPerSecond)),
            peakWorkingSet: statistics(values.map(r => r.peakWorkingSetBytes)),
            allocations: statistics(values.map(r => r.allocatedBytes)),
            cpu: statistics(values.map(r => r.cpuSeconds)),
            cpuPercent: statistics(values.map(r => 100 * r.cpuSeconds / r.wallSeconds)),
            collections: [0, 1, 2].map(generation => statistics(values.map(r => r.gcCollections[generation]))),
            samples: values.map(r => ({ id: r.id, seconds: r.wallSeconds }))
        });
    }
}
summary.sort((a, b) => a.rows - b.rows || a.mode.localeCompare(b.mode) || parseInt(a.runtime) - parseInt(b.runtime) || a.workers - b.workers);
for (const result of summary) {
    const baseline = summary.find(row => row.session === result.session && row.mode === result.mode &&
            row.runtime === "6.0.36" && row.workers === result.workers);
    const sequential = summary.find(row => row.session === result.session && row.mode === result.mode &&
            row.runtime === result.runtime && row.workers === 1);
    result.speedupVsNet6 = baseline ? baseline.wall.median / result.wall.median : null;
    result.speedupVsOneWorker = result.mode === "Scale" && sequential ? sequential.wall.median / result.wall.median : null;
    result.parallelEfficiency = result.speedupVsOneWorker === null ? null : result.speedupVsOneWorker / result.workers;
}
mkdirSync(out, { recursive: true });
writeFileSync(join(out, "summary.json"), JSON.stringify(summary, null, 2) + "\n");
writeFileSync(join(out, "runs.ndjson"), releasedRuns.map(row => JSON.stringify(row)).join("\n") + "\n");
const headings = "session,experiment,runtime,tfm,workers,dataset_rows,repeats,median_seconds,mean_seconds,min_seconds,max_seconds,sd_seconds,cv_pct,median_rows_per_second,median_peak_working_set_bytes,median_allocated_bytes,speedup_vs_net6";
const rows = summary.map(r => [r.session, r.mode, r.runtime, r.tfm, r.workers, r.rows, r.n, r.wall.median,
    r.wall.mean, r.wall.min, r.wall.max, r.wall.sd, r.wall.cvPercent, r.throughput.median,
    r.peakWorkingSet.median, r.allocations.median, r.speedupVsNet6].join(","));
writeFileSync(join(out, "summary.csv"), [headings, ...rows].join("\n") + "\n");
