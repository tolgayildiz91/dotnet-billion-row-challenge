import { spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import { mkdtempSync, writeFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";

const versions = ["6.0.36", "7.0.20", "8.0.34", "9.0.23", "10.0.15", "11.0.0"];
const project = fileURLToPath(new URL("../src/Experiment/bin/Release/", import.meta.url));
const directory = mkdtempSync(join(process.env.BILLION_ROW_TEST_TMP ?? tmpdir(), "billion-row-"));
const path = join(directory, "fixture.txt");
let passed = 0;
let failed = 0;
const checks = [];
const sha256 = bytes => createHash("sha256").update(bytes).digest("hex");
const dotnet = process.env.BILLION_ROW_DOTNET ?? "dotnet";

function app(mode, runtime, target, workers = 1, buffer = 128) {
    const dll = join(project, "net" + target + ".0", "Experiment.dll");
    return spawnSync(dotnet, ["exec", "--fx-version", runtime, dll, mode, path, String(workers), String(buffer)],
        { timeout: 30_000, windowsHide: true, maxBuffer: 12 * 1024 * 1024 });
}

function verify(name, mode, expected, runtime = versions.at(-1), target = 11, workers = 1, buffer = 128) {
    const result = app(mode, runtime, target, workers, buffer);
    const details = { case: name, mode, runtime, target, workers, buffer };
    let reason;
    if (expected === null) {
        if (result.status === 0 || !result.stderr?.length || result.error)
            reason = "Expected an input validation failure.";
    } else if (result.status !== 0) {
        reason = result.error?.message ?? result.stderr?.toString();
    } else if (!result.stdout.equals(expected)) {
        reason = "Output bytes differed.";
    } else {
        const identity = JSON.parse(result.stderr.toString()).identity;
        if (identity.framework !== ".NET " + runtime || identity.targetFramework !== ".NETCoreApp,Version=v" + target + ".0")
            reason = "Runtime or target identity differed.";
    }
    if (reason) failed++;
    else passed++;
    checks.push({ ...details, correct: !reason, reason, outputSha256: result.stdout ? sha256(result.stdout) : undefined });
}

function oracle() {
    const result = app("reference", versions.at(-1), 11);
    if (result.status !== 0)
        throw new Error(result.error?.message ?? result.stderr.toString());
    return result.stdout;
}

try {
    const special = [
        "x;99.9", "x;-99.9", "positive;0.2", "positive;0.3", "negative;-0.2", "negative;-0.3",
        "below;-0.1", "below;-0.1", "below;-0.2", "zero;-0.0", "zero;0.0",
        "Istanbul;2.0", "ıstanbul;3.0", "İstanbul;4.0", "istanbul;5.0",
        "a;8.0", " A;7.0", "a=b;9.0", "Café;5.0", "Cafe\u0301;6.0", "\u{10000};1.0", "\ue000;2.0"
    ].join("\r\n");
    writeFileSync(path, special);
    const specialExpected = Buffer.from("{ A=7.0/7.0/7.0, Café=6.0/6.0/6.0, Café=5.0/5.0/5.0, Istanbul=2.0/2.0/2.0, a=8.0/8.0/8.0, a=b=9.0/9.0/9.0, below=-0.2/-0.1/-0.1, istanbul=5.0/5.0/5.0, negative=-0.3/-0.2/-0.2, positive=0.2/0.3/0.3, x=-99.9/0.0/99.9, zero=0.0/0.0/0.0, İstanbul=4.0/4.0/4.0, ıstanbul=3.0/3.0/3.0, 𐀀=1.0/1.0/1.0, =2.0/2.0/2.0}\n");
    verify("adversarial known output", "reference", specialExpected);
    for (const [index, version] of versions.entries()) {
        verify("adversarial known output", "a", specialExpected, version, index + 6);
        verify("adversarial known output, same IL", "a", specialExpected, version, 6);
        for (const workers of [1, 4, 32])
            verify("adversarial known output", "b", specialExpected, version, index + 6, workers);
    }

    writeFileSync(path, "");
    for (const mode of ["reference", "a", "b"])
        verify("empty input", mode, Buffer.from("{}\n"));
    writeFileSync(path, "a;1.0");
    verify("more partitions than input bytes", "b", Buffer.from("{a=1.0/1.0/1.0}\n"), versions.at(-1), 11, 32);
    writeFileSync(path, "\uFEFFa;1.0\n");
    for (const mode of ["reference", "a", "b"])
        verify("U+FEFF preserved as station data", mode, Buffer.from("{\uFEFFa=1.0/1.0/1.0}\n"));

    for (const bad of ["", "+1.0", "1", "1.00", ".5", "1.0 ", "1e1", "NaN", "100.0", "1.0\u0000", "1;1.0"]) {
        writeFileSync(path, "a;" + bad + "\n");
        for (const mode of ["reference", "a", "b"])
            verify("invalid temperature " + JSON.stringify(bad), mode, null);
    }
    for (const [name, data] of [
        ["invalid UTF-8", Buffer.from([0xc3, 0x28, 0x3b, 0x31, 0x2e, 0x30, 0x0a])],
        ["empty station", ";1.0\n"], ["101-byte station", "a".repeat(101) + ";1.0\n"],
        ["blank row", "a;1.0\n\nb;2.0\n"]]) {
        writeFileSync(path, data);
        for (const mode of ["reference", "a", "b"])
            verify(name, mode, null);
    }

    let state = 0x77d471;
    const next = () => (state = (Math.imul(state, 1664525) + 1013904223) >>> 0);
    for (let variant = 0; variant < 8; variant++) {
        const rows = Array.from({ length: 1000 + variant * 13 }, (_, i) => {
            const name = i % 9 === 0 ? "é".repeat(48) + "ABCD" : "風-" + (next() >>> 16) % 43;
            return name + ";" + ((((next() >>> 16) % 1999) - 999) / 10).toFixed(1);
        });
        writeFileSync(path, rows.join(variant % 2 === 0 ? "\n" : "\r\n"));
        const expected = oracle();
        verify("random corpus " + variant, "a", expected);
        for (const workers of [1, 2, 7, 16])
            for (const buffer of [128, 257, 4093])
                verify("random corpus " + variant, "b", expected, versions.at(-1), 11, workers, buffer);
    }

    const count = 10_000;
    const unique = Array.from({ length: count }, (_, i) => "a".repeat(96) + String(i).padStart(4, "0") + ";99.9");
    writeFileSync(path, unique.join("\n"));
    verify("10000 unique 100-byte names", "b", oracle(), versions.at(-1), 11, 16);
    writeFileSync(path, "overflow;99.9\n".repeat(2_150_000));
    const largeExpected = Buffer.from("{overflow=99.9/99.9/99.9}\n");
    for (const mode of ["reference", "a", "b"])
        verify("sum exceeds Int32", mode, largeExpected, versions.at(-1), 11, mode === "b" ? 8 : 1);
    const report = JSON.stringify({ passed, failed, checks }, null, 2) + "\n";
    if (process.argv[2])
        writeFileSync(process.argv[2], report);
    console.log(JSON.stringify({ passed, failed }));
    for (const check of checks.filter(entry => !entry.correct))
        console.error(JSON.stringify(check));
    process.exitCode = failed > 0 ? 1 : 0;
} finally {
    rmSync(directory, { recursive: true, force: true });
}
