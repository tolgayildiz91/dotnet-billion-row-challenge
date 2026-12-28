"""Check each deployment's executable layout, runtime identity and parser semantics."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess

from run import artifact_inventory, MODES, ROOT, RUNTIME, RUN_ENV, sha


def run(command, *args, timeout=120):
    return subprocess.run([*command, *args], env=RUN_ENV, cwd=ROOT, timeout=timeout,
                          capture_output=True, check=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--artifacts", type=Path, required=True)
    parser.add_argument("--data", type=Path, required=True)
    parser.add_argument("--all-references", action="store_true")
    args = parser.parse_args()
    dotnet = shutil.which("dotnet")
    if not dotnet:
        raise FileNotFoundError("dotnet")
    root = args.artifacts.resolve()
    commands, _ = artifact_inventory(root, dotnet)
    runtimes = "\n".join(run([dotnet], "--list-runtimes").stdout.decode("utf-8").splitlines())
    match = re.search(rf"^Microsoft\.NETCore\.App {re.escape(RUNTIME)} \[(.+)\]$", runtimes, re.MULTILINE)
    if not match or sha(Path(match.group(1)) / RUNTIME / "coreclr.dll") != sha(root / "scd-jit" / "coreclr.dll"):
        raise ValueError("The FDD and SCD CoreCLR files do not match the same runtime patch.")

    checks = {}
    for mode in MODES:
        identity = run(commands[mode], "identity").stdout.decode("utf-8").strip()
        jit = mode != "native-aot"
        if identity != f"{RUNTIME}|X64|{jit}|{jit}|True":
            raise ValueError(f"Unexpected identity for {mode}.")
        test = run(commands[mode], "self-test").stdout.decode("utf-8").strip()
        matched = re.fullmatch(r"\{ parity = 192, coverage = 192, malformed = 48, overflow = 1, passed = 433, "
                               rf"runtime = {re.escape(RUNTIME)}, pinnedWorkers = (\d+) \}}", test)
        if not matched:
            raise ValueError(f"Unexpected semantic test output for {mode}: {test}.")
        checks[mode] = {"runtime": RUNTIME, "semanticChecks": 433, "pinnedWorkers": int(matched.group(1)),
                        "dynamicCode": jit, "avx512Bw": True}

    references = {}
    data = json.loads((ROOT / "datasets.json").read_bytes())
    for label in data if args.all_references else ("1k",):
        manifest = data[label]
        file = (args.data / manifest["file"]).resolve()
        if file.stat().st_size != manifest["bytes"] or sha(file) != manifest["sha256"]:
            raise ValueError(f"Dataset hash or length differs for {label}.")
        result = run(commands["fdd-jit"], "reference", str(file), timeout=600)
        output_hash = hashlib.sha256(result.stdout).hexdigest()
        counts = f'{manifest["rows"]}|{manifest["uniqueStations"]}'
        if output_hash != manifest["canonicalOutputSha256"] or result.stderr.decode().strip() != counts:
            raise ValueError(f"Reference verification failed for {label}.")
        references[label] = output_hash
    print(json.dumps({"checks": checks, "references": references, "coreClrMatch": True}, indent=2))


if __name__ == "__main__":
    main()
