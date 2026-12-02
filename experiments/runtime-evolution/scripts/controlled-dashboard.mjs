import { readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";

const [controlledDirectory, datasetDirectory, output] = process.argv.slice(2);
const load = path => JSON.parse(readFileSync(path, "utf8").replace(/^\uFEFF/, ""));
const summary = load(join(controlledDirectory, "summary.json"));
const sessions = load(join(controlledDirectory, "sessions.json"));
const names = { "pilot-100m": "Controlled 100M · one CPU", "ccd-100m": "Controlled 100M · whole CCD",
    "dataset-100m": "100M dataset comparison", "confirm-1b": "Controlled 1B confirmation" };
const datasets = {};
const campaigns = {};
function addDataset(key, metadata) {
    const upstream = key.startsWith("upstream-");
    datasets[key] = {
        label: (upstream ? "Original 1BRC generator" : "Synthetic") + " · " + (metadata.rows / 1e6) + "M",
        rows: metadata.rows, bytes: metadata.bytes, stations: metadata.uniqueStations,
        distribution: upstream ? "Gaussian temperatures per station, rounded to tenths" : "16 temperatures per station"
    };
}
for (const size of ["10m", "100m", "1b"]) {
    const metadata = load(join(datasetDirectory, "measurements-v2-" + size + ".json"));
    addDataset("synthetic-" + metadata.rows, metadata);
}
for (const [name, session] of Object.entries(sessions)) {
    const keys = Object.entries(session.datasets).map(([label, metadata]) => {
        const key = label + "-" + metadata.rows;
        addDataset(key, metadata);
        return key;
    });
    campaigns[name] = { label: names[name] ?? name, datasets: keys,
        placements: [...new Set(session.configurations.map(row => row.placement))] };
}
const rows = summary.map(({ dataset, rows, track, runtime, placement, n, wall, throughput, peakWorkingSet, allocations, session }) =>
    ({ dataset: dataset + "-" + rows, rows, mode: track, runtime, placement, n, wall, throughput, peakWorkingSet, allocations, session }));
writeFileSync(output, "globalThis.billionRowControlled = " + JSON.stringify({ rows, datasets, campaigns }).replace(/</g, "\\u003c") + ";\n");
