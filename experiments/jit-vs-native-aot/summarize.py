"""Validate complete recorded blocks and emit publishable summaries without host paths."""
import argparse
from collections import defaultdict
import csv
from dataclasses import asdict
import json
from math import comb, isfinite
from pathlib import Path
import statistics as st

from run import Case, MODES, RUNTIME, validate, write_json


def distribution(values):
    x = sorted(values)
    if not x or not all(isfinite(v) for v in x):
        raise ValueError("A distribution needs finite observations.")
    n = len(x)
    mean = st.mean(x)
    q1, _, q3 = st.quantiles(x, n=4, method="inclusive") if n > 1 else (x[0], x[0], x[0])
    sd = st.stdev(x) if n > 1 else None
    return dict(n=n, median=st.median(x), mean=mean, min=x[0], max=x[-1], q1=q1, q3=q3,
                iqr=q3-q1, sd=sd, cvPercent=100 * sd / mean if sd is not None and mean > 0 else None)


def paired_interval(values):
    x = sorted(values)
    n = len(x)
    best = None
    tail = 0
    for k in range(1, (n + 1) // 2 + 1):
        tail += comb(n, k - 1)
        coverage = 1 - 2 * tail / 2**n
        if coverage < 0.95:
            break
        best = dict(low=x[k-1], high=x[n-k], nominalCoverage=coverage)
    return best


PROBE_METRICS = ("workSeconds", "managedAllocatedBytes", "peakWorkingSetBytes", "privateBytesAtSample", "cpuSeconds")


def collect(path):
    session = json.loads((path / "session.json").read_bytes())
    done = json.loads((path / "completed.json").read_bytes())
    records = [json.loads(line) for line in (path / "runs.ndjson").read_bytes().splitlines()]
    cases = [Case(**item) for item in session["cases"]]
    orders = [session["schedule"][-1], *session["schedule"]]
    expected = {(block, position): cases[index] for block, order in enumerate(orders)
                for position, index in enumerate(order)}
    seen = set()
    timed = defaultdict(dict)
    for row in records:
        slot = (row["block"], row["position"])
        case = expected[slot]
        if (slot in seen or row["case"] != case.name or not row["valid"] or row["error"] or row["exitCode"] != 0
                or row["observedMask"] != row["processMask"] or row["processMask"] != session["masks"][str(case.workers)]
                or row["wallSeconds"] <= 0 or not 0 <= row["priorBlockBusyPercent"] <= 5):
            raise ValueError(f"Invalid execution record in {path.name}, slot {slot}.")
        seen.add(slot)
        if case.dataset:
            manifest = session["datasets"][case.dataset]
            metrics = validate(case, manifest, row, b"", json.dumps(row["metrics"]).encode())
            if not 0 < metrics["workSeconds"] <= row["wallSeconds"]:
                raise ValueError(f"Unexpected work timer in {path.name}, slot {slot}.")
        if row["block"]:
            timed[case][row["block"]] = row
    if (seen != set(expected) or done["invalid"] != 0 or not done["unchanged"] or done["warmups"] != len(cases)
            or done["timed"] != len(records) - len(cases)):
        raise ValueError(f"Incomplete campaign: {path.name}.")

    conditions = []
    for case, blocks in timed.items():
        rows = list(blocks.values())
        values = {"wallSeconds": distribution([row["wallSeconds"] for row in rows])}
        if case.dataset:
            for key in PROBE_METRICS:
                values[key] = distribution([row["metrics"][key] for row in rows])
            values["gcCollections"] = {gen: distribution([row["metrics"]["gcCollections"][gen] for row in rows])
                                       for gen in ("gen0", "gen1", "gen2")}
        conditions.append(dict(campaign=session["matrix"], **asdict(case), mask=session["masks"][str(case.workers)],
                               valid=len(rows), invalid=0, statistics=values))
    pairs = []
    for numerator in cases:
        if numerator.deployment == "fdd-jit" and numerator.setting == "default":
            continue
        references = [Case("fdd-jit", numerator.dataset, numerator.workers)]
        if numerator.deployment == "native-aot":
            references.append(Case("scd-jit", numerator.dataset, numerator.workers))
            references += [Case("fdd-jit", numerator.dataset, numerator.workers, setting)
                           for setting in ("pgo-off", "tiering-off")]
        for denominator in references:
            if denominator not in timed:
                continue
            ratios = [a["wallSeconds"] / timed[denominator][b]["wallSeconds"] for b, a in timed[numerator].items()]
            pairs.append(dict(campaign=session["matrix"], dataset=numerator.dataset, workers=numerator.workers,
                              numerator=numerator.name, denominator=denominator.name, statistics=distribution(ratios),
                              interval=paired_interval(ratios)))
    campaign = {"timed": done["timed"], "warmups": done["warmups"], "invalid": done["invalid"],
                "seed": session["seed"], "blocks": len(session["schedule"])}
    if session["matrix"] == "confirm" and campaign["blocks"] >= 2:
        parallel = {mode: timed[Case(mode, "1b", 32)] for mode in MODES}
        split = campaign["blocks"] // 2
        halves = (range(1, split + 1), range(split + 1, campaign["blocks"] + 1))
        campaign["exploratoryTimeSplit32Workers"] = [
            {"blocks": [half.start, half.stop - 1],
             "wallMedianSeconds": {mode: st.median(rows[b]["wallSeconds"] for b in half)
                                   for mode, rows in parallel.items()},
             "pairedAotOverFddMedian": st.median(parallel["native-aot"][b]["wallSeconds"] /
                                                 parallel["fdd-jit"][b]["wallSeconds"] for b in half)}
            for half in halves]
    layout = {mode: {k: session["artifacts"][mode][k] for k in ("entryBytes", "payloadBytes", "totalBytes")}
              for mode in MODES}
    return session["matrix"], campaign, conditions, pairs, layout


def write_csv(path, rows):
    with path.open("w", newline="", encoding="utf-8") as output:
        writer = csv.DictWriter(output, fieldnames=list(rows[0]))
        writer.writeheader()
        writer.writerows(rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", required=True, type=Path)
    parser.add_argument("--publish-trials", type=Path, nargs="*")
    parser.add_argument("--startup-confirmation", type=Path, help="Optional second publish's startup matrix.")
    parser.add_argument("campaigns", nargs="+", type=Path)
    args = parser.parse_args()
    result = dict(runtime=RUNTIME, campaigns={}, conditions=[], pairs=[], deploymentFootprint={})
    inputs = [(None, path) for path in args.campaigns]
    if args.startup_confirmation:
        inputs.append(("startup-confirmation", args.startup_confirmation))
    for alias, path in inputs:
        name, metadata, conditions, pairs, footprint = collect(path)
        if alias:
            if name != "startup" or "startup" not in result["campaigns"] or (
                    metadata["seed"] == result["campaigns"]["startup"]["seed"]):
                raise ValueError("Startup confirmation requires a second startup matrix with a different seed.")
            name = alias
            for row in conditions + pairs:
                row["campaign"] = alias
        if name in result["campaigns"]:
            raise ValueError(f"Provide one result per matrix: {name} is repeated.")
        result["campaigns"][name] = metadata
        result["conditions"] += conditions
        result["pairs"] += pairs
        result["deploymentFootprint"][name] = footprint
    if args.publish_trials:
        result["publishSeconds"] = {}
        for mode in MODES:
            trials = [json.loads((path / f"{mode}.json").read_bytes()) for path in args.publish_trials]
            if any(item["exitCode"] or item["deployment"] != mode or item["sdk"] != "11.0.101" for item in trials):
                raise ValueError("Publish trial provenance or exit code differs.")
            result["publishSeconds"][mode] = distribution([item["seconds"] for item in trials])
    args.out.mkdir(exist_ok=True, parents=True)
    write_json(args.out / "summary.json", result)
    write_csv(args.out / "summary.csv", [dict(campaign=row["campaign"], deployment=row["deployment"],
                dataset=row["dataset"] or "identity", workers=row["workers"], setting=row["setting"], mask=row["mask"],
                valid=row["valid"], invalid=row["invalid"], **row["statistics"]["wallSeconds"],
                **{key: row["statistics"][key]["median"] if key in row["statistics"] else None for key in PROBE_METRICS})
                for row in result["conditions"]])
    write_csv(args.out / "paired.csv", [dict(campaign=row["campaign"], dataset=row["dataset"] or "identity",
                workers=row["workers"], numerator=row["numerator"], denominator=row["denominator"],
                **row["statistics"], **(row["interval"] or dict(low=None, high=None, nominalCoverage=None)))
                for row in result["pairs"]])


if __name__ == "__main__":
    main()
