"""Measure equivalent .NET 11 Windows deployments in fresh, verified processes."""
import argparse
import ctypes as win
from ctypes import wintypes
from dataclasses import asdict, dataclass
from datetime import datetime
import hashlib
import json
import os
from pathlib import Path
import random
import shutil
import struct
import subprocess
import sys
import time
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT.parent / "parallel-scaling"))
from reproduce import WindowsPlacement, sha
sys.path.pop(0)

RUNTIME = "11.0.1"
MODES = ("fdd-jit", "scd-jit", "native-aot")
MASKS = {1: 0x1000000, 8: 0x55550000, 16: 0x55555555, 32: 0xffffffff}
MATRIX_BLOCKS = {"smoke": 1, "startup": 30, "scale": 12, "full": 12, "jit": 12, "confirm": 12}
APP = "DeploymentProbe"
PARSER = "opt-packed-fast-tag-v512-pinned"
RUN_ENV = {key: value for key, value in os.environ.items() if not key.upper().startswith(
    ("DOTNET_", "COMPLUS_", "CORECLR_", "COREHOST_", "BILLION_ROW_"))}
RUN_ENV["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"


@dataclass(frozen=True)
class Case:
    deployment: str
    dataset: str | None
    workers: int
    setting: str = "default"

    @property
    def name(self):
        return f"{self.dataset or 'identity'}-w{self.workers}-{self.deployment}-{self.setting}"


def cases(matrix):
    if matrix == "jit":
        arms = (("fdd-jit", "default"), ("fdd-jit", "pgo-off"),
                ("fdd-jit", "tiering-off"), ("native-aot", "default"))
        return [Case(mode, "1b", n, setting) for n in (1, 32) for mode, setting in arms]
    shapes = {
        "smoke": [(None, 1), ("1k", 1)],
        "startup": [(None, 1), ("1k", 1)],
        "scale": [(label, 1) for label in ("1m", "10m", "100m")],
        "full": [("1b", n) for n in (1, 8, 16, 32)],
        "confirm": [("1b", n) for n in (1, 32)],
    }
    return [Case(mode, label, n) for label, n in shapes[matrix] for mode in MODES]


def schedule(count, blocks, seed):
    """Randomized rotations give every arm each position once per full cycle."""
    rng = random.Random(seed)
    orders = []
    while len(orders) < blocks:
        arms, positions = list(range(count)), list(range(count))
        rng.shuffle(arms)
        rng.shuffle(positions)
        orders.extend(arms[offset:] + arms[:offset] for offset in positions)
    return orders[:blocks]


def write_json(path, payload):
    path.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")


def source_inventory():
    project = ROOT / "src" / f"{APP}.csproj"
    linked = [project.parent / name for node in ET.parse(project).iter("Compile")
              for name in node.attrib["Include"].split(";")]
    paths = linked + [project, project.with_name("Program.cs"), ROOT / "global.json", ROOT / "build.ps1",
                      ROOT / "datasets.json", Path(__file__), ROOT.parent / "parallel-scaling" / "reproduce.py"]
    return {p.resolve().relative_to(ROOT.parent).as_posix(): sha(p) for p in paths}


def managed_pe(path):
    with path.open("rb") as file:
        if file.read(2) != b"MZ":
            raise ValueError(f"Missing DOS header: {path.name}")
        file.seek(0x3c)
        pe = struct.unpack("<I", file.read(4))[0]
        file.seek(pe)
        if file.read(4) != b"PE\0\0":
            raise ValueError(f"Missing PE header: {path.name}")
        file.seek(pe + 24)
        magic = struct.unpack("<H", file.read(2))[0]
        directory_offset = {0x10b: 96, 0x20b: 112}[magic]
        file.seek(pe + 24 + directory_offset + 14 * 8)
        return all(struct.unpack("<II", file.read(8)))


def artifact_inventory(root, dotnet):
    commands, layouts = {}, {}
    for mode in MODES:
        folder = root / mode
        managed = folder / f"{APP}.dll"
        native = folder / f"{APP}.exe"
        has_coreclr = (folder / "coreclr.dll").is_file()
        if mode == "fdd-jit":
            valid = managed.is_file() and managed_pe(managed) and not (native.exists() or has_coreclr)
            commands[mode] = [dotnet, "exec", "--fx-version", RUNTIME, str(managed)]
        elif mode == "scd-jit":
            valid = native.is_file() and not managed_pe(native) and managed_pe(managed) and has_coreclr
            commands[mode] = [str(native)]
        else:
            valid = native.is_file() and not managed_pe(native) and not (managed.exists() or has_coreclr)
            commands[mode] = [str(native)]
        if not valid:
            raise ValueError(f"Unexpected artifact layout for {mode}.")
        files = {p.relative_to(folder).as_posix(): {"bytes": p.stat().st_size, "sha256": sha(p)}
                 for p in sorted(folder.rglob("*")) if p.is_file()}
        layouts[mode] = {"files": files, "totalBytes": sum(v["bytes"] for v in files.values()),
                         "payloadBytes": sum(v["bytes"] for k, v in files.items() if not k.endswith(".pdb")),
                         "entryBytes": (managed if mode == "fdd-jit" else native).stat().st_size}
    return commands, layouts


class Host:
    def __init__(self):
        self.placement = WindowsPlacement()
        self.system_times = self.placement.kernel.GetSystemTimes
        self.system_times.argtypes = [win.POINTER(wintypes.FILETIME)] * 3
        self.system_times.restype = wintypes.BOOL

    def ticks(self):
        idle, kernel, user = (wintypes.FILETIME() for _ in range(3))
        if not self.system_times(win.byref(idle), win.byref(kernel), win.byref(user)):
            raise win.WinError(win.get_last_error())
        return tuple((value.dwHighDateTime << 32) | value.dwLowDateTime for value in (idle, kernel, user))

    def wait_for_quiet(self, deadline):
        until = min(time.time() + 30, deadline)
        while time.time() + 0.6 < until:
            before = self.ticks()
            time.sleep(0.6)
            idle, kernel, user = (b - a for a, b in zip(before, self.ticks()))
            busy = 1 - idle / (kernel + user)
            if busy <= 0.05:
                return 100 * busy
        raise TimeoutError("Background CPU stayed above 5% or the start window closed.")

    def run(self, command, mask, env, deadline):
        started = datetime.now().astimezone().isoformat()
        stdout = stderr = b""
        observed = exit_code = pid = error = None
        before = self.ticks()
        self.placement.set(mask)
        start = time.perf_counter()
        try:
            try:
                child = subprocess.Popen(command, cwd=ROOT, env=env, stdout=subprocess.PIPE,
                                         stderr=subprocess.PIPE, creationflags=subprocess.CREATE_NO_WINDOW)
            finally:
                self.placement.set(self.placement.default)
            with child:
                try:
                    pid = child.pid
                    observed = self.placement.get(child._handle)
                    if observed != mask:
                        raise ValueError("Child did not inherit the requested mask.")
                    stdout, stderr = child.communicate(timeout=max(0.001, min(120, deadline - time.time())))
                except BaseException:
                    if child.poll() is None:
                        child.kill()
                    stdout, stderr = child.communicate()
                    raise
                finally:
                    exit_code = child.returncode
        except (OSError, ValueError, subprocess.TimeoutExpired) as failure:
            error = str(failure)
        elapsed = time.perf_counter() - start
        idle, kernel, user = (b - a for a, b in zip(before, self.ticks()))
        return {"startedAt": started, "pid": pid, "exitCode": exit_code, "processMask": hex(mask),
                "observedMask": hex(observed) if observed is not None else None, "wallSeconds": elapsed,
                "systemBusyCpuSeconds": (kernel + user - idle) * 1e-7, "error": error}, stdout, stderr


def validate(case, manifest, record, stdout, stderr):
    if record["error"] or record["exitCode"] != 0:
        raise ValueError(record["error"] or f"Unexpected exit code {record['exitCode']}")
    has_jit = case.deployment != "native-aot"
    if manifest is None:
        identity = f"{RUNTIME}|X64|{has_jit}|{has_jit}|True"
        if stdout.decode("utf-8").strip() != identity or stderr:
            raise ValueError("Unexpected identity probe response.")
        return None
    metrics = json.loads(stderr)
    expected = {"runtimeVersion": RUNTIME, "architecture": "X64", "dynamicCodeSupported": has_jit,
                "dynamicCodeCompiled": has_jit, "avx512Bw": True, "serverGc": False, "mode": PARSER,
                "rows": manifest["rows"], "stations": manifest["uniqueStations"], "workers": case.workers,
                "bufferBytes": 1048576}
    if any(metrics[key] != value for key, value in expected.items()):
        raise ValueError("Runtime, parser, ISA, GC, row, station or worker identity differs.")
    if record["outputSha256"] != manifest["canonicalOutputSha256"]:
        raise ValueError("Canonical output hash differs.")
    return metrics


def stat(path):
    state = path.stat()
    return (state.st_size, state.st_mtime_ns)


def run_campaign(args, deadline):
    host = Host()
    masks = MASKS if args.masks is None else {int(n): int(mask, 0)
                                             for n, mask in json.loads(args.masks.read_bytes()).items()}
    matrix = cases(args.matrix)
    for n in {case.workers for case in matrix}:
        mask = masks[n]
        if mask.bit_count() != n or mask & ~host.placement.default:
            raise ValueError(f"Ineligible mask for {n} workers: {mask:#x}")
    seed, blocks = args.seed, args.blocks or MATRIX_BLOCKS[args.matrix]
    orders = schedule(len(matrix), blocks, seed)
    dotnet = shutil.which("dotnet")
    if not dotnet:
        raise FileNotFoundError("dotnet")
    commands, artifacts = artifact_inventory(args.artifacts.resolve(), dotnet)
    sources = source_inventory()
    indexed = json.loads((ROOT / "datasets.json").read_bytes())
    data = {}
    for label in sorted({case.dataset for case in matrix if case.dataset is not None}):
        manifest = indexed[label]
        path = (args.data / manifest["file"]).resolve()
        state = stat(path)
        if state[0] != manifest["bytes"] or sha(path) != manifest["sha256"] or stat(path) != state:
            raise ValueError(f"Dataset differs from the published manifest: {label}.")
        data[label] = (manifest, path, state)

    args.out.mkdir(parents=True, exist_ok=False)
    write_json(args.out / "session.json", {"startedAt": datetime.now().astimezone().isoformat(),
        "matrix": args.matrix, "seed": seed, "sourceFiles": sources, "artifacts": artifacts,
        "masks": {n: hex(m) for n, m in masks.items()}, "cases": [asdict(c) for c in matrix],
        "schedule": orders, "datasets": {key: value[0] for key, value in data.items()},
        "cache": "OS cache unmanaged after full input and artifact hashes and an excluded warm-up per arm."})
    records = []
    with (args.out / "runs.ndjson").open("x", encoding="utf-8") as log:
        # Block zero warms every arm and exercises preflight validation.
        for block, order in enumerate([orders[-1], *orders]):
            quiet = host.wait_for_quiet(deadline)
            for position, index in enumerate(order):
                if time.time() >= deadline:
                    raise TimeoutError("The benchmark window closed before the next launch.")
                case = matrix[index]
                manifest, path, state = data.get(case.dataset, (None, None, None))
                if path is not None and stat(path) != state:
                    raise ValueError(f"Input changed before {case.name}.")
                command = [*commands[case.deployment], "identity"] if path is None else [
                    *commands[case.deployment], "run", str(path), str(case.workers)]
                env = dict(RUN_ENV)
                if case.setting == "pgo-off":
                    env["DOTNET_TieredPGO"] = "0"
                elif case.setting == "tiering-off":
                    env["DOTNET_TieredCompilation"] = "0"
                record, stdout, stderr = host.run(command, masks[case.workers], env, deadline)
                record.update(block=block, position=position, case=case.name, command=command,
                              priorBlockBusyPercent=quiet, outputSha256=hashlib.sha256(stdout).hexdigest())
                try:
                    if path is not None and stat(path) != state:
                        raise ValueError("Input metadata changed during the run.")
                    record["metrics"] = validate(case, manifest, record, stdout, stderr)
                except (ValueError, TypeError, KeyError) as failure:
                    record["error"] = str(failure)
                    (args.out / f"{block}-{position}.stdout").write_bytes(stdout)
                    (args.out / f"{block}-{position}.stderr").write_bytes(stderr)
                record["valid"] = record["error"] is None
                log.write(json.dumps(record) + "\n")
                log.flush()
                os.fsync(log.fileno())
                records.append(record)
                print(block, case.name, f"{record['wallSeconds']:.6f}s", record["error"] or "PASS", flush=True)
                if block == 0 and not record["valid"]:
                    raise ValueError(f"Warm-up failed for {case.name}. Timed blocks were skipped.")
    unchanged = (sources == source_inventory() and artifacts == artifact_inventory(args.artifacts.resolve(), dotnet)[1]
                 and all(stat(path) == state and sha(path) == m["sha256"] and stat(path) == state
                         for m, path, state in data.values()))
    invalid = sum(not record["valid"] for record in records)
    write_json(args.out / "completed.json", {"endedAt": datetime.now().astimezone().isoformat(),
               "timed": len(matrix) * blocks, "warmups": len(matrix), "invalid": invalid, "unchanged": unchanged})
    if invalid or not unchanged:
        raise ValueError("Campaign did not pass evidence validation. Invalid observations were retained.")


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("matrix", choices=MATRIX_BLOCKS)
    cli.add_argument("--artifacts", type=Path, required=True)
    cli.add_argument("--data", type=Path, required=True)
    cli.add_argument("--out", type=Path, required=True)
    cli.add_argument("--lock", type=Path, required=True, help="Shared measurement lock used by every campaign.")
    cli.add_argument("--masks", type=Path, help='Optional JSON masks by worker count, e.g. {"1":"0x1000000"}.')
    cli.add_argument("--blocks", type=int)
    cli.add_argument("--seed", type=int, default=20261228)
    cli.add_argument("--deadline", help="Hard launch/run cutoff in ISO-8601 with timezone.")
    args = cli.parse_args()
    deadline = float("inf") if args.deadline is None else datetime.fromisoformat(args.deadline).timestamp()
    if args.blocks is not None and args.blocks < 1:
        cli.error("--blocks must be positive.")
    if time.time() >= deadline:
        cli.error("The measurement window is closed.")
    with args.lock.open("x", encoding="utf-8") as lock:
        lock.write(f"{os.getpid()} {args.matrix}\n")
    try:
        run_campaign(args, deadline)
    finally:
        args.lock.unlink()


if __name__ == "__main__":
    main()
