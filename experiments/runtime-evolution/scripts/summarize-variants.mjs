import { readFileSync, writeFileSync } from "node:fs";
import { basename, dirname, join } from "node:path";
import { createHash } from "node:crypto";

const [summaryPath, ...directories] = process.argv.slice(2);
if (!summaryPath || !directories.length)
    throw new Error("Usage: node summarize-variants.mjs CORE_SUMMARY_JSON SUPPLEMENTAL_SESSION...");
const read = path => JSON.parse(readFileSync(path, "utf8"));
const base = read(summaryPath);
const sanitized = [];
function statistics(values) {
    const sorted = values.toSorted((a, b) => a - b);
    const middle = Math.floor(sorted.length / 2);
    const median = sorted.length % 2 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    return { median, min: sorted[0], max: sorted.at(-1) };
}

for (const path of directories) {
    const session = read(join(path, "session.json"));
    const outcome = read(join(path, "completed.json"));
    const raw = readFileSync(join(path, "runs.ndjson"), "utf8");
    const observations = raw.trim().split("\n").map(line => JSON.parse(line));
    const expected = session.schedule.flatMap(block => block.flatMap(config => config.mode === "D" ? [config, config] : [config]));
    if (outcome.failures || !outcome.sourceUnchanged || observations.length !== expected.length)
        throw new Error("Supplemental session did not pass.");
    const groups = new Map();
    for (const [index, row] of observations.entries()) {
        const { mode, variant, runtime, workers, hash } = row.config;
        if (!row.correct || row.exitCode !== 0 || row.sourceSha256 !== session.sourceSha256 ||
            row.datasetSha256 !== session.dataset.sha256 || expected[index].hash !== hash ||
            (row.phase !== "startup" && row.outputSha256 !== session.referenceHash))
            throw new Error("Supplemental evidence failed its provenance check.");
        const key = [mode, variant, runtime, workers].join("/");
        if (!groups.has(key)) groups.set(key, { measured: [], startup: [] });
        groups.get(key)[row.phase === "startup" ? "startup" : "measured"].push(row);
        const { rows, bytes } = session.dataset;
        const metrics = row.metrics ? Object.fromEntries([
            "identity", "architecture", "workSeconds", "allocatedBytes", "peakWorkingSetBytes", "cpuSeconds", "gcCollections", "appliedAffinity"
        ].filter(name => name in row.metrics).map(name => [name, row.metrics[name]])) : null;
        sanitized.push({
            session: basename(path), id: row.id, phase: row.phase, block: row.block, position: row.position, mode, variant, runtime,
            tfm: row.config.tfm, workers, rows, bytes, binarySha256: hash, sourceSha256: row.sourceSha256,
            startedAt: row.startedAt, outputSha256: row.outputSha256, datasetSha256: row.datasetSha256,
            correct: true, wallSeconds: row.wallSeconds, ...metrics
        });
    }
    for (const { measured, startup } of groups.values()) {
        const { mode, variant, runtime, tfm, workers, executableBytes, hash } = measured[0].config;
        const n = measured.length;
        if (n !== session.schedule.length)
            throw new Error("Supplemental repeats are incomplete.");
        const { rows, bytes, sha256: datasetSha256 } = session.dataset;
        const metric = name => statistics(measured.map(row => row.metrics[name]));
        base.push({
            session: basename(path), mode, variant, runtime, tfm, workers, n, rows, bytes, datasetSha256,
            sourceSha256: session.sourceSha256, executableBytes, binarySha256: hash,
            outputSha256: session.referenceHash, rawEvidenceSha256: createHash("sha256").update(raw).digest("hex"),
            wall: statistics(measured.map(row => row.wallSeconds)),
            throughput: statistics(measured.map(row => rows / row.wallSeconds)),
            peakWorkingSet: metric("peakWorkingSetBytes"), allocations: metric("allocatedBytes"),
            cpu: metric("cpuSeconds"), work: metric("workSeconds"),
            startup: startup.length ? statistics(startup.map(row => row.wallSeconds)) : null,
            parallelEfficiency: null
        });
    }
}
base.sort((a, b) => a.rows - b.rows || a.mode.localeCompare(b.mode) ||
    parseInt(a.runtime) - parseInt(b.runtime) || a.workers - b.workers);
writeFileSync(summaryPath, JSON.stringify(base, null, 2) + "\n");
writeFileSync(join(dirname(summaryPath), "supplemental.ndjson"), sanitized.map(row => JSON.stringify(row)).join("\n") + "\n");
