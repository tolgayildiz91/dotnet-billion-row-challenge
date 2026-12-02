import { spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import { createReadStream, statSync, writeFileSync } from "node:fs";
import { resolve } from "node:path";
import { fileURLToPath } from "node:url";

const file = process.argv[2] ? resolve(process.argv[2]) : null;
if (!file)
    throw new Error("Usage: node scripts/InspectDataset.mjs UTF8_MEASUREMENTS_FILE");
const input = statSync(file);
const dll = fileURLToPath(new URL("../src/Experiment/bin/Release/net11.0/Experiment.dll", import.meta.url));
const reference = spawnSync(process.env.BILLION_ROW_DOTNET ?? "dotnet",
    ["exec", "--fx-version", "11.0.0", dll, "reference", file], { maxBuffer: 8 * 1024 * 1024 });
if (reference.status !== 0)
    throw new Error(reference.error?.message ?? reference.stderr.toString("utf8"));
const counts = JSON.parse(reference.stderr);
const sha256 = createHash("sha256");
let hasCr = false;
for await (const chunk of createReadStream(file, { highWaterMark: 4 * 1024 * 1024 })) {
    sha256.update(chunk);
    hasCr ||= chunk.includes(13);
}
const last = statSync(file);
if (last.size !== input.size || last.mtimeMs !== input.mtimeMs)
    throw new Error("Input changed during inspection.");
const metadata = {
    generator: "imported", seed: null, rows: counts.rows, bytes: input.size,
    uniqueStations: counts.stations, encoding: "UTF-8",
    lineEnding: hasCr ? "contains CR; inspect framing" : "LF",
    sha256: sha256.digest("hex")
};
writeFileSync(file + ".json", JSON.stringify(metadata, null, 2) + "\n", { flag: "wx" });
console.log(JSON.stringify(metadata));
