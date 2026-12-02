"""Run fresh-process, blocked comparisons on one Windows processor group."""

import argparse
import ctypes as win
import ctypes.wintypes as types
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import random
import struct
import subprocess
import time


def file_hash(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def write_json(path, value):
    with path.open("x", encoding="utf-8") as stream:
        json.dump(value, stream, indent=2)
        stream.write("\n")


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def now():
    return datetime.now(timezone.utc).isoformat()


class ProcessorPower(win.Structure):
    _fields_ = [(name, types.ULONG) for name in
                ("number", "maxMHz", "currentMHz", "limitMHz", "maxIdle", "currentIdle")]


class Host:
    def __init__(self):
        if os.name != "nt" or win.sizeof(win.c_void_p) != 8:
            raise RuntimeError("This runner requires 64-bit Windows.")
        self.kernel = win.WinDLL("kernel32", use_last_error=True)
        self.power = win.WinDLL("powrprof").CallNtPowerInformation
        self.kernel.GetCurrentProcess.restype = types.HANDLE
        self.kernel.GetActiveProcessorGroupCount.restype = types.WORD
        if self.kernel.GetActiveProcessorGroupCount() != 1:
            raise RuntimeError("Only a single active processor group is supported.")
        self.kernel.GetProcessAffinityMask.argtypes = [
            types.HANDLE, win.POINTER(win.c_size_t), win.POINTER(win.c_size_t)]
        self.kernel.SetProcessAffinityMask.argtypes = [types.HANDLE, win.c_size_t]
        self.kernel.OpenProcess.argtypes = [types.DWORD, types.BOOL, types.DWORD]
        self.kernel.OpenProcess.restype = types.HANDLE
        self.kernel.CloseHandle.argtypes = [types.HANDLE]
        self.kernel.GetLogicalProcessorInformationEx.argtypes = [
            types.DWORD, win.c_void_p, win.POINTER(types.DWORD)]
        self.power.argtypes = [win.c_int, win.c_void_p, types.ULONG, win.c_void_p, types.ULONG]
        self.current = self.kernel.GetCurrentProcess()
        self.normal, self.system = self.affinity(self.current)

    def affinity(self, process):
        actual, system = win.c_size_t(), win.c_size_t()
        if not self.kernel.GetProcessAffinityMask(process, win.byref(actual), win.byref(system)):
            raise win.WinError(win.get_last_error())
        return actual.value, system.value

    def set_affinity(self, mask):
        if not self.kernel.SetProcessAffinityMask(self.current, mask):
            raise win.WinError(win.get_last_error())

    def child_affinity(self, pid):
        child = self.kernel.OpenProcess(0x1000, False, pid)  # PROCESS_QUERY_LIMITED_INFORMATION
        if not child:
            raise win.WinError(win.get_last_error())
        try:
            return self.affinity(child)[0]
        finally:
            self.kernel.CloseHandle(child)

    def relations(self, relation):
        size = types.DWORD()
        self.kernel.GetLogicalProcessorInformationEx(relation, None, win.byref(size))
        if win.get_last_error() != 122 or not size.value:
            raise win.WinError(win.get_last_error())
        data = win.create_string_buffer(size.value)
        if not self.kernel.GetLogicalProcessorInformationEx(relation, data, win.byref(size)):
            raise win.WinError(win.get_last_error())
        offset = 0
        while offset < size.value:
            reported_relation, length = struct.unpack_from("<II", data, offset)
            if reported_relation != relation or length < 48 or offset + length > size.value:
                raise RuntimeError("Invalid Windows processor topology.")
            yield data.raw[offset:offset + length]
            offset += length

    def topology(self):
        cores = []
        for item in self.relations(0):  # RelationProcessorCore
            count, mask, group = struct.unpack_from("<HQH", item, 30)
            if count != 1 or group != 0:
                raise RuntimeError("Unexpected CPU core group relationship.")
            cores.append(mask)
        placements = {"default": self.normal}
        caches = []
        for item in self.relations(2):  # RelationCache
            if item[8] != 3:
                continue
            cache_mib = struct.unpack_from("<I", item, 12)[0] / 2**20
            mask, group = struct.unpack_from("<QH", item, 40)
            if group != 0:
                raise RuntimeError("Unexpected cache group relationship.")
            eligible = sorted(core for core in cores if core & mask & self.normal)
            if not eligible or any(core & mask != core for core in eligible):
                raise RuntimeError("Invalid L3 core membership.")
            core = eligible[len(eligible) // 2]
            available = core & self.normal
            processor = available & -available
            label = f"l3-{cache_mib:g}"
            if label in placements:
                raise RuntimeError("Cache sizes must identify unique placements.")
            placements[label] = processor
            placements[f"ccd-{cache_mib:g}"] = mask & self.normal
            caches.append({"label": label, "cacheMiB": cache_mib, "groupMask": hex(mask),
                           "coreMasks": [hex(value) for value in eligible],
                           "selectedCoreMask": hex(core), "selectedLogicalProcessor": processor.bit_length() - 1})
        return placements, {"defaultMask": hex(self.normal), "systemMask": hex(self.system),
                            "caches": caches, "physicalCores": len(cores)}

    def cpu_times(self):
        idle, kernel, user = types.FILETIME(), types.FILETIME(), types.FILETIME()
        if not self.kernel.GetSystemTimes(win.byref(idle), win.byref(kernel), win.byref(user)):
            raise win.WinError(win.get_last_error())
        return [(value.dwHighDateTime << 32 | value.dwLowDateTime) / 1e7
                for value in (idle, kernel, user)]

    def frequency(self, mask):
        result = (ProcessorPower * self.system.bit_count())()
        if self.power(11, None, 0, result, win.sizeof(result)) != 0:
            return None
        return {str(cpu.number): cpu.currentMHz for cpu in result if mask & (1 << cpu.number)}


def run(host, command, mask, env, deadline, collect_frequency=True):
    remaining = deadline - time.time()
    if remaining <= 0:
        raise TimeoutError("The deadline elapsed before process launch.")
    before = host.cpu_times()
    initial_frequency = host.frequency(mask) if collect_frequency else None
    started = now()
    host.set_affinity(mask)
    try:
        start = time.perf_counter()
        child = subprocess.Popen(command, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                                 env=env, creationflags=subprocess.CREATE_NO_WINDOW)
    finally:
        host.set_affinity(host.normal)
    failure = None
    observed = None
    try:
        observed = host.child_affinity(child.pid)
        if observed != mask:
            failure = "Child did not inherit the requested process mask."
            child.kill()
        stdout, stderr = child.communicate(timeout=max(0.001, deadline - time.time()))
    except (OSError, subprocess.TimeoutExpired) as error:
        failure = str(error)
        child.kill()
        stdout, stderr = child.communicate()
    wall = time.perf_counter() - start
    after = host.cpu_times()
    busy = (after[1] - before[1]) + (after[2] - before[2]) - (after[0] - before[0])
    record = {"startedAt": started, "wallSeconds": wall, "exitCode": child.returncode,
              "requestedAffinity": hex(mask), "observedAffinity": hex(observed) if observed is not None else None,
              "systemBusyCpuSeconds": busy, "startCurrentMHz": initial_frequency,
              "endCurrentMHz": host.frequency(mask) if collect_frequency else None,
              "stdoutSha256": hashlib.sha256(stdout).hexdigest()}
    return record, stdout, stderr, failure


def artifact(tfm, workspace):
    root = workspace / "src" / "Experiment" / "bin" / "Release" / tfm
    return {name: file_hash(root / ("Experiment" + suffix))
            for name, suffix in (("dll", ".dll"), ("runtimeconfig", ".runtimeconfig.json"), ("deps", ".deps.json"))}


def validate(record, stderr, failure, runtime, tfm, dataset, expected):
    if failure or record["exitCode"] != 0:
        raise ValueError(failure or "Child returned an error.")
    metrics = json.loads(stderr)
    identity = metrics["identity"]
    core = Path(identity["corePath"])
    if (identity["runtimeVersion"] != runtime or identity["framework"] != ".NET " + runtime
            or identity["architecture"] != "X64" or identity["targetFramework"] != ".NETCoreApp,Version=v" + tfm[3:]
            or core.name != "System.Private.CoreLib.dll" or core.parent.name != runtime
            or not identity["coreFileVersion"] or not identity["coreInformationalVersion"]):
        raise ValueError("Unexpected runtime identity.")
    if (metrics["rows"], metrics["stations"], metrics["workers"]) != (dataset["rows"], dataset["uniqueStations"], 1):
        raise ValueError("Unexpected dataset dimensions or worker count.")
    if expected and record["stdoutSha256"] != expected:
        raise ValueError("Canonical output hash mismatch.")
    return metrics


def campaign(plan_path, destination):
    workspace = Path(__file__).resolve().parents[1]
    plan = read_json(plan_path)
    deadline = datetime.fromisoformat(plan["deadline"]).timestamp()
    host = Host()
    placements, topology = host.topology()
    destination.mkdir(parents=True, exist_ok=False)
    env = {key: value for key, value in os.environ.items()
           if not key.upper().startswith(("DOTNET_", "COMPLUS_", "CORECLR_", "COREHOST_"))}
    env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
    dotnet = os.environ.get("BILLION_ROW_DOTNET", "dotnet")
    paths = {label: (plan_path.parent / path).resolve() for label, path in plan["datasets"].items()}
    datasets = {label: read_json(path.with_suffix(path.suffix + ".json")) for label, path in paths.items()}
    original = {label: (path.stat().st_size, path.stat().st_mtime_ns) for label, path in paths.items()}
    for label, path in paths.items():
        if original[label][0] != datasets[label]["bytes"] or file_hash(path) != datasets[label]["sha256"]:
            raise ValueError(f"Dataset identity failed: {label}")

    configurations = []
    for track, runtime, placement, label in plan["conditions"]:
        if track not in ("A1", "A2", "B"):
            raise ValueError(f"Unknown track: {track}")
        tfm = "net6.0" if track == "A2" else f"net{runtime.split('.')[0]}.0"
        configurations.append({"id": f"{track}/{runtime}/{placement}/{label}", "track": track, "runtime": runtime,
                               "tfm": tfm, "placement": placement, "dataset": label,
                               "artifactSha256": artifact(tfm, workspace)})
    if len({config["id"] for config in configurations}) != len(configurations):
        raise ValueError("Duplicated condition.")
    schedule = []
    for block in range(plan["repeats"]):
        order = list(range(len(configurations)))
        random.Random(plan["seed"] + block).shuffle(order)
        schedule.append(order)

    sources = [workspace / "global.json", workspace / "Directory.Build.props",
               *sorted((workspace / "src" / "Experiment").glob("*.cs")),
               workspace / "src" / "Experiment" / "Experiment.csproj"]
    source_hashes = {path.relative_to(workspace).as_posix(): file_hash(path) for path in sources}
    power_plan = subprocess.run(["powercfg", "/getactivescheme"], capture_output=True, check=False)
    write_json(destination / "session.json", {"startedAt": now(), "plan": plan, "topology": topology,
        "runnerSha256": file_hash(Path(__file__)), "sourceSha256": source_hashes, "datasets": datasets,
        "powerPlan": power_plan.stdout.decode("ascii", "replace").strip() if power_plan.returncode == 0 else None,
        "cacheCondition": "Uncontrolled OS residency following full hash verification and independent reference reads.",
        "configurations": configurations, "schedule": schedule})

    def invoke(tfm, runtime, program, label, mask, frequency=True):
        dll = workspace / "src" / "Experiment" / "bin" / "Release" / tfm / "Experiment.dll"
        command = [dotnet, "exec", "--fx-version", runtime, str(dll), program, str(paths[label]), "1"]
        record, stdout, stderr, failure = run(host, command, mask, env, deadline, frequency)
        record["command"] = command
        return record, stdout, stderr, failure

    expected = {}
    for label, dataset in datasets.items():
        reference, stdout, stderr, failure = invoke("net11.0", "11.0.0", "reference", label, host.normal, False)
        (destination / f"reference-{label}.stdout").write_bytes(stdout)
        (destination / f"reference-{label}.stderr").write_bytes(stderr)
        write_json(destination / f"reference-{label}.json", reference)
        validate(reference, stderr, failure, "11.0.0", "net11.0", dataset, dataset.get("canonicalOutputSha256"))
        expected[label] = reference["stdoutSha256"]

    invalid = 0
    with (destination / "runs.ndjson").open("x", encoding="utf-8", buffering=1) as evidence:
        for block, order in enumerate(schedule, 1):
            for position, index in enumerate(order, 1):
                config = configurations[index]
                track, runtime, tfm, placement, label = (config[key] for key in
                                                        ("track", "runtime", "tfm", "placement", "dataset"))
                current = paths[label].stat()
                if (current.st_size, current.st_mtime_ns) != original[label] or artifact(tfm, workspace) != config["artifactSha256"]:
                    raise ValueError(f"Dataset or build changed before {config['id']}.")
                record, stdout, stderr, failure = invoke(tfm, runtime, "b" if track == "B" else "a",
                                                        label, placements[placement])
                record.update(block=block, position=position, config=config, datasetSha256=datasets[label]["sha256"],
                              referenceSha256=expected[label])
                try:
                    record["metrics"] = validate(record, stderr, failure, runtime, tfm, datasets[label], expected[label])
                    record["correct"] = True
                except (ValueError, KeyError, TypeError) as error:
                    record.update(correct=False, error=str(error), stderr=stderr.decode("utf-8", "replace"))
                    (destination / f"invalid-{block}-{position}.stdout").write_bytes(stdout)
                    invalid += 1
                evidence.write(json.dumps(record) + "\n")
                print(f"{block}.{position} {config['id']} {record['wallSeconds']:.3f}s {record['correct']}", flush=True)
                if time.time() >= deadline:
                    raise TimeoutError("The deadline elapsed. Completed runs are retained.")
    final = {label: file_hash(path) for label, path in paths.items()}
    same_sources = all(file_hash(workspace / name) == value for name, value in source_hashes.items())
    write_json(destination / "completed.json", {"completedAt": now(), "invalid": invalid,
                                               "finalSha256": final, "sourceUnchanged": same_sources})
    if invalid or not same_sources or any(final[label] != datasets[label]["sha256"] for label in paths):
        raise ValueError("Campaign did not pass the evidence gate.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("plan", type=Path, nargs="?")
    parser.add_argument("destination", type=Path, nargs="?")
    parser.add_argument("--topology", action="store_true")
    args = parser.parse_args()
    if args.topology:
        print(json.dumps(Host().topology()[1], indent=2))
    elif args.plan and args.destination:
        lock = Path(__file__).resolve().parents[1] / ".measurement.lock"
        lock.touch(exist_ok=False)
        try:
            campaign(args.plan.resolve(), args.destination.resolve())
        finally:
            lock.unlink()
    else:
        parser.error("Supply PLAN and DESTINATION or --topology.")
