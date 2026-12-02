import { spawn } from "node:child_process";
import { createHash } from "node:crypto";
import { appendFileSync, closeSync, createReadStream, existsSync, mkdirSync, openSync, readFileSync, readdirSync, statSync, unlinkSync, writeFileSync } from "node:fs";
import { join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { freemem } from "node:os";

const versions = ["6.0.36", "7.0.20", "8.0.34", "9.0.23", "10.0.15", "11.0.0"];
const workspace = fileURLToPath(new URL("../", import.meta.url));
const [file, directory, repetitions = "5", experimentList = "A1,A2,B", deadline = "2100-01-01T00:00:00Z"] = process.argv.slice(2);
const repeats = Number(repetitions);
const end = Date.parse(deadline);
if (!file || !directory || !Number.isInteger(repeats) || repeats < 1 || !Number.isFinite(end))
    throw new Error("Usage: node benchmarks/run.mjs DATASET RESULT_DIR [REPEATS] [A1,A2,B,Scale] [ISOTIMESTAMP]");
const modes = experimentList.split(",");
if (modes.some(mode => !["A1", "A2", "B", "Scale"].includes(mode)) || new Set(modes).size !== modes.length)
    throw new Error("Unknown or duplicate experiment.");

const datasetPath = resolve(file);
const resultDir = resolve(directory);
const meta = JSON.parse(readFileSync(datasetPath + ".json", "utf8").replace(/^\uFEFF/, ""));
const fingerprint = statSync(datasetPath);
if (meta.bytes !== fingerprint.size || !Number.isSafeInteger(meta.rows) || meta.rows < 1)
    throw new Error("Dataset metadata does not match the file length or has an invalid row count.");

const sha256 = bytes => createHash("sha256").update(bytes).digest("hex");
async function hashFile(path) {
    const hash = createHash("sha256");
    for await (const data of createReadStream(path, { highWaterMark: 4 * 1024 * 1024 }))
        hash.update(data);
    return hash.digest("hex");
}
function assembly(tfm) {
    return join(workspace, "src", "Experiment", "bin", "Release", tfm, "Experiment.dll");
}
function sourceFingerprint() {
    const paths = ["global.json", "Directory.Build.props", ...readdirSync(join(workspace, "src/Experiment"))
        .filter(name => name.endsWith(".cs") || name.endsWith(".csproj"))
        .map(name => "src/Experiment/" + name)].sort();
    return sha256(paths.map(path => path + ":" + sha256(readFileSync(join(workspace, path)))).join("\n"));
}
function shuffled(items, seed) {
    const array = [...items];
    for (let i = array.length - 1; i > 0; i--) {
        seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
        const j = seed % (i + 1);
        [array[i], array[j]] = [array[j], array[i]];
    }
    return array;
}

function run(binary, args) {
    return new Promise(resolveRun => {
        const start = process.hrtime.bigint();
        const startedAt = new Date().toISOString();
        const output = [], error = [];
        let startupError;
        let timedOut = false;
        const child = spawn(binary, args, { windowsHide: true, stdio: ["ignore", "pipe", "pipe"], env });
        current = child;
        const remaining = Math.min(Math.max(1, end - Date.now()), 2_147_483_647);
        const timeout = setTimeout(() => {
            timedOut = true;
            child.kill();
        }, remaining);
        child.stdout.on("data", data => output.push(data));
        child.stderr.on("data", data => error.push(data));
        child.on("error", failure => { startupError = failure.message; });
        child.on("close", (exitCode, signal) => {
            const wallSeconds = Number(process.hrtime.bigint() - start) / 1e9;
            clearTimeout(timeout);
            current = undefined;
            resolveRun({ exitCode, signal, wallSeconds, startedAt, timedOut, startupError,
                output: Buffer.concat(output), error: Buffer.concat(error).toString("utf8") });
        });
    });
}

function configuration(mode, index, workers = 1) {
    const runtime = versions[index];
    const tfm = "net" + (mode === "A2" ? "6" : runtime.split(".")[0]) + ".0";
    const path = assembly(tfm);
    return { mode, runtime, tfm, path, workers, algorithm: mode.startsWith("A") ? "a" : "b",
        binarySha256: sha256(readFileSync(path)),
        runtimeConfigSha256: sha256(readFileSync(path.replace(/\.dll$/, ".runtimeconfig.json"))),
        depsSha256: sha256(readFileSync(path.replace(/\.dll$/, ".deps.json"))) };
}
function validate(config, version, dataset) {
    const id = config.identity;
    if (config.rows !== dataset.rows || config.stations !== dataset.uniqueStations)
        throw new Error("The process reported unexpected dataset dimensions.");
    const corePath = id.corePath.split(/[\\/]/);
    if (id.runtimeVersion !== version || id.framework !== ".NET " + version ||
        id.architecture !== "X64" || !id.coreInformationalVersion || !id.coreFileVersion ||
        corePath.at(-2) !== version || corePath.at(-1) !== "System.Private.CoreLib.dll")
        throw new Error("Unexpected loaded runtime.");
    if (id.targetFramework !== ".NETCoreApp,Version=v" + config.expectedTfm.slice(3))
        throw new Error("Unexpected application target framework.");
}
function assertUnchanged() {
    const now = statSync(datasetPath);
    if (now.size !== fingerprint.size || now.mtimeMs !== fingerprint.mtimeMs)
        throw new Error("The dataset changed during the session.");
}

const env = Object.fromEntries(Object.entries(process.env).filter(([name]) => !/^(DOTNET_|COMPlus_|CORECLR_|COREHOST_)/i.test(name)));
env.DOTNET_CLI_TELEMETRY_OPTOUT = "1";
const dotnet = process.env.BILLION_ROW_DOTNET ?? "dotnet";
const lockPath = join(workspace, ".measurement.lock");
const lock = openSync(lockPath, "wx");
let current, interrupted = false, invalid = 0;
for (const signal of ["SIGINT", "SIGTERM"]) {
    process.on(signal, () => {
        interrupted = true;
        current?.kill();
    });
}

try {
    mkdirSync(resultDir, { recursive: true });
    const rawPath = join(resultDir, "runs.ndjson");
    const sessionPath = join(resultDir, "session.json");
    if (existsSync(sessionPath) || existsSync(rawPath))
        throw new Error("Choose a new result directory for each measurement session.");
    if (await hashFile(datasetPath) !== meta.sha256)
        throw new Error("Dataset SHA-256 verification failed.");
    if (Date.now() >= end || interrupted)
        throw new Error("The benchmark window ended before the reference invocation.");

    const configs = modes.flatMap(mode => mode === "Scale"
        ? [1, 2, 4, 8, 16, 32].map(workers => configuration(mode, versions.length - 1, workers))
        : versions.map((_, index) => configuration(mode, index)));
    const schedule = Array.from({ length: repeats }, (_, block) => shuffled(configs, 20261201 + block));
    const srcSha = sourceFingerprint();
    writeFileSync(sessionPath, JSON.stringify({
        startedAt: new Date().toISOString(), deadline, repeats, experimentList, seed: 20261201,
        cacheCondition: "Uncontrolled; sequential SHA-256 verification and reference read before timed blocks.",
        SDK: "11.0.100", config: "Release", sourceSha256: srcSha, runnerSha256: sha256(readFileSync(fileURLToPath(import.meta.url))),
        dataset: meta, datasetPath, dotnet, initialAvailableMemoryBytes: freemem(),
        command: process.argv.slice(1), schedule
    }, null, 2) + "\n");
    const refBin = assembly("net11.0");
    const refArgs = ["exec", "--fx-version", versions.at(-1), refBin, "reference", datasetPath];
    const reference = await run(dotnet, refArgs);
    writeFileSync(join(resultDir, "reference.stdout"), reference.output);
    writeFileSync(join(resultDir, "reference.stderr"), reference.error);
    const outputHash = sha256(reference.output);
    const refMetadata = reference.exitCode === 0 ? JSON.parse(reference.error.trim()) : null;
    writeFileSync(join(resultDir, "reference.json"), JSON.stringify({
        startedAt: reference.startedAt, wallSeconds: reference.wallSeconds, exitCode: reference.exitCode,
        timedOut: reference.timedOut, signal: reference.signal, binarySha256: sha256(readFileSync(refBin)),
        command: [dotnet, ...refArgs], outputSha256: outputHash, datasetSha256: meta.sha256, metrics: refMetadata
    }, null, 2) + "\n");
    if (!refMetadata)
        throw new Error("The independent reference failed. Inspect reference.stderr.");
    validate({ ...refMetadata, expectedTfm: "net11.0" }, versions.at(-1), meta);

    for (const [block, order] of schedule.entries()) {
        for (const [position, config] of order.entries()) {
            if (interrupted || Date.now() >= end)
                throw new Error("The measurement window ended. Completed runs are preserved.");
            assertUnchanged();
            if (sha256(readFileSync(config.path)) !== config.binarySha256 ||
                sha256(readFileSync(config.path.replace(/\.dll$/, ".runtimeconfig.json"))) !== config.runtimeConfigSha256 ||
                sha256(readFileSync(config.path.replace(/\.dll$/, ".deps.json"))) !== config.depsSha256)
                throw new Error("The benchmark binary or configuration changed after scheduling.");
            const args = ["exec", "--fx-version", config.runtime, config.path, config.algorithm, datasetPath, String(config.workers)];
            const availableMemoryBytes = freemem();
            const outcome = await run(dotnet, args);
            const id = "block-" + (block + 1) + "-position-" + (position + 1);
            const outputSha256 = sha256(outcome.output);
            let metrics, reason;
            try {
                if (outcome.exitCode !== 0 || outcome.timedOut)
                    throw new Error(outcome.startupError || "Process failed or exceeded its deadline.");
                metrics = JSON.parse(outcome.error.trim());
                validate({ ...metrics, expectedTfm: config.tfm }, config.runtime, meta);
                if (metrics.workers !== config.workers || outputSha256 !== outputHash)
                    throw new Error("Worker count or stdout differs from the expected result.");
            } catch (error) {
                invalid++;
                reason = error.message;
                writeFileSync(join(resultDir, id + ".stdout"), outcome.output);
                writeFileSync(join(resultDir, id + ".stderr"), outcome.error);
            }
            appendFileSync(rawPath, JSON.stringify({
                id, block: block + 1, position: position + 1, startedAt: outcome.startedAt, config,
                sourceSha256: srcSha, datasetSha256: meta.sha256, rows: meta.rows, bytes: meta.bytes,
                build: "Release", command: [dotnet, ...args], exitCode: outcome.exitCode, availableMemoryBytes,
                signal: outcome.signal, timedOut: outcome.timedOut, correct: !reason, reason,
                outputSha256, referenceOutputSha256: outputHash, wallSeconds: outcome.wallSeconds,
                rowsPerSecond: meta.rows / outcome.wallSeconds, bytesPerSecond: meta.bytes / outcome.wallSeconds,
                stderr: outcome.error, metrics
            }) + "\n");
            console.log(id, config.mode, config.runtime, config.workers, outcome.wallSeconds.toFixed(3), reason ?? "PASS");
        }
    }
    assertUnchanged();
    const finalHash = await hashFile(datasetPath);
    writeFileSync(join(resultDir, "completed.json"), JSON.stringify({
        completedAt: new Date().toISOString(), invalid, finalHash, sourceUnchanged: sourceFingerprint() === srcSha
    }, null, 2) + "\n");
    if (invalid || finalHash !== meta.sha256 || sourceFingerprint() !== srcSha)
        throw new Error("Measurement validation failed. Inspect retained evidence.");
} finally {
    closeSync(lock);
    unlinkSync(lockPath);
}
