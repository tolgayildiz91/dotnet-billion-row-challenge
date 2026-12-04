"""Reproduce the C# billion-row confirmation and parallel controls on Windows."""
import argparse
import ctypes as win
from ctypes import wintypes as w
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import random
import statistics
import subprocess
import time

ROOT = Path(__file__).resolve().parent
RUNTIME = "11.0.0"
SDK = "11.0.100"
TAG = "opt-packed-tag-hit-v512"
HOT = "opt-packed-fast-tag-v512"
DATA = {
    10_000_000: (132_855_562, "338e1231346dccd2ee1cb337be2dadd1190058dcfe278136ec98171d00b002de"),
    1_000_000_000: (13_285_256_115, "86a122fb769190014e371aace02d302208a20d5524268f0ef20f16695bcd2603"),
}
FULL_OUTPUT = "0c63b7c07ca6136d0990dd05e3a8b15dbfb0badd2e7bdb370eee73f83dc674f3"
PROJECTS = {
    "parser": ("Article03", "Article03"), "scale": ("LegacyParser", "Phase4"),
    "oracle": ("Experiment", "Experiment"), "generator": ("DatasetGenerator", "DatasetGenerator"),
    "control": ("Controls", "Controls"),
}
ENV = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1")
ENV.pop("BILLION_ROW_PARTITION_DIAGNOSTICS", None)
ENV.pop("BILLION_ROW_DIAGNOSTICS", None)

def sha(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()

def assembly(project):
    folder, name = PROJECTS[project]
    return ROOT / "src" / folder / "bin" / "Release" / "net11.0" / (name + ".dll")

def dotnet(project, *args):
    return ["dotnet", "exec", "--fx-version", RUNTIME, str(assembly(project)), *map(str, args)]

def build(projects):
    active = subprocess.check_output(["dotnet", "--version"], cwd=ROOT, env=ENV, text=True).strip()
    if active != SDK:
        raise RuntimeError(f"Expected SDK {SDK}, got {active}")
    for project in projects:
        folder, name = PROJECTS[project]
        subprocess.run(["dotnet", "build", f"src/{folder}/{name}.csproj", "-c", "Release",
                        "--disable-build-servers"], cwd=ROOT, env=ENV, check=True)

class WindowsPlacement:
    def __init__(self):
        if os.name != "nt" or win.sizeof(win.c_void_p) != 8:
            raise RuntimeError("The benchmark runner requires 64-bit Windows Python.")
        self.kernel = win.WinDLL("kernel32", use_last_error=True)
        self.kernel.GetCurrentProcess.argtypes = []
        self.kernel.GetCurrentProcess.restype = w.HANDLE
        self.kernel.GetActiveProcessorGroupCount.argtypes = []
        self.kernel.GetActiveProcessorGroupCount.restype = w.WORD
        if self.kernel.GetActiveProcessorGroupCount() != 1:
            raise RuntimeError("The reproduction expects a single Windows processor group.")
        self.kernel.GetProcessAffinityMask.argtypes = [
            w.HANDLE, win.POINTER(win.c_size_t), win.POINTER(win.c_size_t)]
        self.kernel.GetProcessAffinityMask.restype = w.BOOL
        self.kernel.SetProcessAffinityMask.argtypes = [w.HANDLE, win.c_size_t]
        self.kernel.SetProcessAffinityMask.restype = w.BOOL
        self.process = self.kernel.GetCurrentProcess()
        self.default = self.get(self.process)

    def get(self, process):
        mask, system = win.c_size_t(), win.c_size_t()
        if not self.kernel.GetProcessAffinityMask(process, win.byref(mask), win.byref(system)):
            raise win.WinError(win.get_last_error())
        return mask.value

    def set(self, mask):
        if not self.kernel.SetProcessAffinityMask(self.process, mask):
            raise win.WinError(win.get_last_error())

    def timed(self, command, mask, timeout):
        self.set(mask)
        try:
            start = time.perf_counter()
            child = subprocess.Popen(command, cwd=ROOT, env=ENV, stdout=subprocess.PIPE,
                                     stderr=subprocess.PIPE, creationflags=subprocess.CREATE_NO_WINDOW)
        finally:
            self.set(self.default)
        with child:
            try:
                observed = self.get(child._handle)
                if observed != mask:
                    raise RuntimeError(f"Child inherited {observed:#x}, expected {mask:#x}")
                stdout, stderr = child.communicate(timeout=timeout)
            except BaseException:
                if child.poll() is None:
                    child.kill()
                child.communicate()
                raise
            elapsed = time.perf_counter() - start
            if child.returncode:
                raise subprocess.CalledProcessError(child.returncode, command, stdout, stderr)
        return elapsed, stdout, stderr

def dataset(rows):
    directory = ROOT / "datasets"
    directory.mkdir(exist_ok=True)
    file = directory / f"synthetic-{rows}.txt"
    if not file.exists():
        subprocess.run(dotnet("generator", file, rows, 20261201), cwd=ROOT, env=ENV, check=True)
    manifest = json.loads(file.with_suffix(".txt.json").read_bytes())
    current = (file.stat().st_size, sha(file))
    expected = DATA.get(rows, (manifest["bytes"], manifest["sha256"]))
    if current != expected or manifest["rows"] != rows or manifest["seed"] != 20261201:
        raise ValueError(f"Dataset metadata or SHA-256 mismatch for {file.name}")
    return file, current[1], manifest["uniqueStations"]

def cases(mode, workers, mask):
    if mode == "smoke":
        return 250_000, [("parser", tag, workers) for tag in (TAG, HOT, HOT + "-dedicated",
                                                               HOT + "-pinned", TAG + "-locked")]
    if mode == "confirmation":
        return 10**9, [("parser", tag, workers) for tag in (TAG + "-pinned", HOT, HOT + "-dedicated", HOT + "-pinned")]
    if mode == "scaling":
        counts = [n for n in (1, 2, 4, 8, 16, 28, 32) if n <= mask.bit_count()]
        return 10**9, [("scale", TAG, n) for n in counts]
    if mode == "monitor10m":
        return 10**7, [("parser", tag, n) for n in (1, 2, 4, 8) for tag in (TAG, TAG + "-locked")]
    if mode == "monitor100m":
        return 10**8, [("parser", tag, 8) for tag in (TAG, TAG + "-locked")]
    if mode == "scheduler":
        tags = (TAG, TAG + "-dedicated", TAG + "-pinned", TAG + "-fixed-4194304",
                TAG + "-dynamic-4194304", TAG + "-fixed-16777216", TAG + "-dynamic-16777216")
        return 10**9, [("parser", tag, workers) for tag in tags]
    return 10**9, [("control", "read", workers), ("scale", TAG, workers)]

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=["smoke", "confirmation", "scaling", "monitor10m",
                                        "monitor100m", "scheduler", "file-control"])
    parser.add_argument("--workers", type=int, help="Worker count for cases with configurable DOP")
    parser.add_argument("--mask", type=lambda value: int(value, 0), help="A verified local Windows process mask")
    parser.add_argument("--repeat", type=int)
    parser.add_argument("--seed", type=int, default=20261204, help="Reproduction block order seed")
    parser.add_argument("--timeout", type=float, default=300, help="Per benchmark child deadline in seconds")
    args = parser.parse_args()
    placement = WindowsPlacement()
    mask = placement.default if args.mask is None else args.mask
    workers = mask.bit_count() if args.workers is None else args.workers
    repeat = args.repeat if args.repeat is not None else {"smoke": 1, "monitor100m": 7}.get(args.mode, 10)
    if mask <= 0 or mask & ~placement.default or repeat < 1 or not 1 <= workers <= mask.bit_count() or args.timeout <= 0:
        parser.error("A positive mask within the current process mask, repeat, timeout and valid workers are required.")
    rows, selected = cases(args.mode, workers, mask)
    if any(n > mask.bit_count() or (tag.endswith("-pinned") and n != mask.bit_count()) for _, tag, n in selected):
        parser.error("Every case needs enough eligible LPs; pinning requires one worker per eligible LP.")
    if args.mode.startswith("monitor") and mask.bit_count() != 8:
        parser.error("Supply an eight-LP mask verified to cover eight physical cores.")
    if args.mode == "confirmation" and workers != 32:
        parser.error("The full historical confirmation used 32 eligible LPs and 32 workers.")
    projects = ["generator", "oracle", *dict.fromkeys(project for project, _, _ in selected)]
    build(projects)
    files = {
        file: sha(file) for p in projects for file in
        (assembly(p), assembly(p).with_suffix(".deps.json"), assembly(p).with_suffix(".runtimeconfig.json"))
    }
    if args.mode == "smoke":
        subprocess.run(dotnet("parser", "self-test"), cwd=ROOT, env=ENV, check=True)
    file, input_sha, stations = dataset(rows)
    oracle = subprocess.run(dotnet("oracle", "reference", file), cwd=ROOT, env=ENV, check=True, capture_output=True)
    reference = json.loads(oracle.stderr)
    canonical = hashlib.sha256(oracle.stdout).hexdigest()
    if reference["rows"] != rows or reference["stations"] != stations or (rows == 10**9 and canonical != FULL_OUTPUT):
        raise ValueError("Independent reference output failed verification.")
    output = ROOT / "reproduction"
    output.mkdir(exist_ok=True)
    run_id = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S%fZ")
    random_order = random.Random(args.seed)
    samples = {(project, mode, n): [] for project, mode, n in selected}
    with (output / f"{args.mode}-{run_id}.ndjson").open("x", encoding="utf-8") as log:
        log.write(json.dumps({
            "runtime": RUNTIME, "sdk": SDK, "rows": rows, "inputSha256": input_sha, "canonicalSha256": canonical,
            "mask": hex(mask), "repeat": repeat, "seed": args.seed, "cases": selected,
            "binarySha256": {p.relative_to(ROOT).as_posix(): h for p, h in files.items()},
            "cache": "uncontrolled file-cache residency after hash and independent reference read",
        }) + "\n")
        for block in range(1, repeat + 1):
            order = list(selected)
            random_order.shuffle(order)
            for position, key in enumerate(order, 1):
                project, mode, n = key
                elapsed, stdout, stderr = placement.timed(dotnet(project, mode, file, n, 1048576), mask, args.timeout)
                if project == "control":
                    metrics = json.loads(stdout)
                    correct = metrics["bytes"] == file.stat().st_size and metrics["runtime"] == RUNTIME
                    output_sha = None
                else:
                    metrics = json.loads(stderr)
                    output_sha = hashlib.sha256(stdout).hexdigest()
                    correct = (
                        output_sha == canonical and metrics["rows"] == rows and metrics["stations"] == stations
                        and metrics["identity"]["runtimeVersion"] == RUNTIME
                    )
                log.write(json.dumps({
                    "block": block, "position": position, "project": project, "mode": mode, "workers": n,
                    "wallSeconds": elapsed, "canonicalOutputSha256": output_sha, "correct": correct,
                }) + "\n")
                log.flush()
                if not correct:
                    raise ValueError(f"Verification failed for {key}, block {block}")
                samples[key].append(elapsed)
        unchanged = sha(file) == input_sha and all(sha(path) == expected for path, expected in files.items())
        log.write(json.dumps({"datasetAndBinariesUnchanged": unchanged}) + "\n")
        if not unchanged:
            raise ValueError("The dataset or a binary changed during the run.")
    for key, sample in samples.items():
        print(f"{key}: {statistics.median(sample):.6f} s median; "
              f"{sum(value < 1 for value in sample)}/{len(sample)} below one second")

if __name__ == "__main__":
    main()
