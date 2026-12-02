import { spawn } from "node:child_process";
import { createHash } from "node:crypto";
import { closeSync, createReadStream, existsSync, mkdirSync, openSync, readFileSync, statSync, unlinkSync, appendFileSync, writeFileSync } from "node:fs";
import { join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const workspace = fileURLToPath(new URL("../", import.meta.url));
const versions = ["6.0.36", "7.0.20", "8.0.34", "9.0.23", "10.0.15", "11.0.0"];
const [datasetArg, referenceArg, outArg, repeatArg = "3", modeArg = "Ladder,C,D", deadlineArg = "2100-01-01T00:00:00Z"] = process.argv.slice(2);
const repeat = Number(repeatArg);
const deadline = Date.parse(deadlineArg);
if (!datasetArg || !referenceArg || !outArg || !Number.isInteger(repeat) || repeat < 1 || !Number.isFinite(deadline))
    throw new Error("Usage: node benchmarks/run-variants.mjs DATASET REFERENCE_DIR OUTPUT_DIR [REPEATS] [Ladder,C,D] [DEADLINE]");
const modes = modeArg.split(",");
if (modes.some(mode => !["Ladder", "C", "D", "Affinity"].includes(mode)) || new Set(modes).size !== modes.length)
    throw new Error("Unknown or duplicate experiment.");

const datasetPath = resolve(datasetArg);
const output = resolve(outArg);
const dataset = JSON.parse(readFileSync(datasetPath + ".json", "utf8").replace(/^\uFEFF/, ""));
const reference = JSON.parse(readFileSync(join(referenceArg, "reference.json"), "utf8"));
const input = statSync(datasetPath);
const referenceHash = reference.outputSha256;
const sha256 = data => createHash("sha256").update(data).digest("hex");
if (input.size !== dataset.bytes || dataset.sha256 !== reference.datasetSha256 ||
    reference.metrics.rows !== dataset.rows || reference.metrics.stations !== dataset.uniqueStations ||
    sha256(readFileSync(join(referenceArg, "reference.stdout"))) !== referenceHash)
    throw new Error("The reference does not match the declared dataset.");

const dotnet = process.env.BILLION_ROW_DOTNET ?? "dotnet";
const env = Object.fromEntries(Object.entries(process.env).filter(([name]) =>
    !/^(DOTNET_|COMPlus_|CORECLR_|COREHOST_|BILLION_ROW_AFFINITY)/i.test(name)));
env.DOTNET_CLI_TELEMETRY_OPTOUT = "1";
const modeRoot = join(workspace, "src", "Variants", "bin", "Release");
const manifest = [];
const missing = [];
function add(mode, variant, runtime, implementation, aot = false, workers = 1, affinity = null) {
    const tfm = "net" + (affinity ? "6" : runtime.split(".")[0]) + ".0";
    const path = aot ? join(modeRoot, tfm, "win-x64", "publish", "Variants.exe") : join(modeRoot, tfm, "Variants.dll");
    if (!existsSync(path)) {
        missing.push({ mode, variant, runtime, reason: "Requested executable was not built." });
        return;
    }
    const hash = sha256(readFileSync(path));
    manifest.push({ mode, variant, implementation, runtime, tfm, aot, path, workers, affinity, hash, executableBytes: statSync(path).size });
}
if (modes.includes("Ladder")) {
    for (const [variant, algorithm] of [["V0 · split", "a"], ["V1 · span", "span"], ["V2 · fixed-point", "fixed"],
        ["V3 · ref update", "ref"], ["V4 · alternate key", "runtime"], ["V5 · UTF-8", "b"]])
        add("Ladder", variant, versions.at(-1), algorithm);
}
if (modes.includes("C"))
    for (const runtime of versions) {
        add("C", "Runtime-tuned text", runtime, "runtime");
        add("C", "Common UTF-8", runtime, "b");
    }
if (modes.includes("D"))
    for (const runtime of versions.slice(1)) {
        add("D", "JIT", runtime, "b");
        add("D", "Native AOT", runtime, "b", true);
    }
if (modes.includes("Affinity")) {
    const topologyPath = process.env.BILLION_ROW_TOPOLOGY_JSON;
    if (!topologyPath) throw new Error("Affinity confirmation requires BILLION_ROW_TOPOLOGY_JSON.");
    const topology = JSON.parse(readFileSync(topologyPath, "utf8"));
    const caches = topology.cacheTopology.filter(cache => cache.level === 3);
    if (caches.length !== 2 || caches[0].firstGroupMask === caches[1].firstGroupMask)
        throw new Error("Expected two distinct Windows L3 affinity groups.");
    for (const runtime of [versions[0], versions.at(-1)]) {
        for (const cache of caches)
            add("Affinity", "L3 " + cache.cacheBytes / 2 ** 20 + " MiB", runtime, "a", false, 1, cache.firstGroupMask.slice(2));
    }
}
if (!manifest.length)
    throw new Error("None of the supplemental conditions are available.");

const paths = ["Directory.Build.props", "global.json", "src/Experiment/Conventional.cs", "src/Experiment/Canonical.cs",
    "src/Experiment/Buffered.cs", "src/Variants/Variants.csproj", "src/Variants/Program.cs", "src/Variants/TextVariants.cs"];
const sourceHash = () => sha256(paths.map(path => path + ":" + sha256(readFileSync(join(workspace, path)))).join("\n"));
const snapshot = sourceHash();
const schedule = Array.from({ length: repeat }, (_, block) => [...manifest].sort((a, b) => {
    const token = c => sha256([20261201, block, c.mode, c.variant, c.runtime].join("/"));
    return token(a).localeCompare(token(b));
}));
const lock = join(workspace, ".measurement.lock");
const lockFd = openSync(lock, "wx");
let current, stopping = false;
for (const signal of ["SIGTERM", "SIGINT"])
    process.on(signal, () => { stopping = true; current?.kill(); });

function run(config, startup) {
    const payload = startup ? ["startup"] : [config.implementation, datasetPath, String(config.workers)];
    const command = config.aot ? [config.path, ...payload]
        : [dotnet, "exec", "--fx-version", config.runtime, config.path, ...payload];
    return new Promise(resolveRun => {
        const startedAt = new Date().toISOString();
        const start = process.hrtime.bigint();
        const childEnv = config.affinity ? { ...env, BILLION_ROW_AFFINITY: config.affinity } : env;
        const child = spawn(command[0], command.slice(1), { env: childEnv, windowsHide: true, stdio: ["ignore", "pipe", "pipe"] });
        current = child;
        const stdout = [], stderr = [];
        let launchError;
        const timeout = setTimeout(() => child.kill(), Math.min(Math.max(1, deadline - Date.now()), 2_147_483_647));
        child.stdout.on("data", data => stdout.push(data));
        child.stderr.on("data", data => stderr.push(data));
        child.on("error", error => { launchError = error.message; });
        child.on("close", (exitCode, signal) => {
            const wallSeconds = Number(process.hrtime.bigint() - start) / 1e9;
            current = undefined;
            clearTimeout(timeout);
            resolveRun({ command, startedAt, wallSeconds, exitCode, signal, launchError,
                stdout: Buffer.concat(stdout), stderr: Buffer.concat(stderr).toString("utf8") });
        });
    });
}

async function verifiedInputHash() {
    const hash = createHash("sha256");
    for await (const bytes of createReadStream(datasetPath, { highWaterMark: 4 * 1024 * 1024 }))
        hash.update(bytes);
    if (input.mtimeMs !== statSync(datasetPath).mtimeMs || hash.digest("hex") !== dataset.sha256)
        throw new Error("Dataset bytes changed.");
}
try {
    mkdirSync(output, { recursive: true });
    const sessionPath = join(output, "session.json");
    const raw = join(output, "runs.ndjson");
    if (existsSync(sessionPath) || existsSync(raw))
        throw new Error("Choose an unused result directory.");
    await verifiedInputHash();
    writeFileSync(sessionPath, JSON.stringify({ sourceSha256: snapshot, dataset, referenceHash, missing, schedule }, null, 2) + "\n");
    let failures = 0;
    for (const [block, conditions] of schedule.entries()) {
        for (const [position, config] of conditions.entries()) {
            for (const phase of config.mode === "D" ? ["startup", "dataset"] : ["dataset"]) {
                if (Date.now() >= deadline || stopping)
                    throw new Error("The measurement window ended. Completed results are preserved.");
                if (sha256(readFileSync(config.path)) !== config.hash || statSync(datasetPath).mtimeMs !== input.mtimeMs)
                    throw new Error("Input or executable changed.");
                const outcome = await run(config, phase === "startup");
                const identity = config.runtime + "|" + (config.aot ? "Native AOT" : "JIT");
                let metrics, reason;
                const outputSha256 = sha256(outcome.stdout);
                try {
                    if (outcome.exitCode !== 0)
                        throw new Error(outcome.launchError || "Process exited unsuccessfully.");
                    if (phase === "startup") {
                        if (outcome.stdout.toString("utf8").trim() !== identity)
                            throw new Error("Unexpected startup runtime identity.");
                    } else {
                        metrics = JSON.parse(outcome.stderr.trim());
                        if (metrics.identity !== identity || metrics.architecture !== "X64" ||
                            metrics.rows !== dataset.rows || metrics.stations !== dataset.uniqueStations ||
                            metrics.workers !== config.workers || outputSha256 !== referenceHash ||
                            (config.affinity && metrics.appliedAffinity !== config.affinity))
                            throw new Error("Unexpected runtime, parsed dimensions or canonical output bytes.");
                    }
                } catch (error) {
                    reason = error.message;
                    failures++;
                }
                const { stdout, ...retained } = outcome;
                const id = [block + 1, position + 1, phase].join("-");
                appendFileSync(raw, JSON.stringify({ id, phase, block: block + 1, position: position + 1,
                    config, ...retained, sourceSha256: snapshot, datasetSha256: dataset.sha256, outputSha256,
                    correct: !reason, reason, metrics }) + "\n");
                if (reason)
                    writeFileSync(join(output, id + ".stdout"), stdout);
                console.log(id, config.mode, config.variant, config.runtime, outcome.wallSeconds.toFixed(3), reason ?? "PASS");
            }
        }
    }
    await verifiedInputHash();
    const sourceUnchanged = sourceHash() === snapshot;
    writeFileSync(join(output, "completed.json"), JSON.stringify({ failures, sourceUnchanged, completedAt: new Date().toISOString() }) + "\n");
    if (failures || !sourceUnchanged)
        throw new Error("Supplemental measurement failures are recorded in raw output.");
} finally {
    closeSync(lockFd);
    unlinkSync(lock);
}
