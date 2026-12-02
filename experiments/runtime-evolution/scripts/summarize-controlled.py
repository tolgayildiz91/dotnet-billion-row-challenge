"""Verify controlled campaign completeness and export portable per-run evidence."""

import argparse
import csv
import json
import math
from pathlib import Path
from statistics import mean, median, stdev


def load(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def load_runs(path):
    with path.open(encoding="utf-8") as stream:
        return [json.loads(line) for line in stream if line.strip()]


def stats(values):
    deviation = stdev(values) if len(values) > 1 else None
    average = mean(values)
    return {"median": median(values), "mean": average, "min": min(values), "max": max(values),
            "sd": deviation, "cvPercent": 100 * deviation / average if deviation is not None and average else None}


def interval(values):
    ordered = sorted(values)
    n = len(ordered)
    for trim in range(n // 2 - 1, -1, -1):
        confidence = 1 - 2 * sum(math.comb(n, i) for i in range(trim + 1)) / 2**n
        if confidence >= 0.95:
            return {"low": ordered[trim], "high": ordered[-trim - 1], "confidence": confidence}
    return None


def pair_group(left, right):
    baseline = {r["block"]: r["wallSeconds"] for r in left}
    comparison = {r["block"]: r["wallSeconds"] for r in right}
    blocks = sorted(baseline.keys() & comparison.keys())
    ratios = [comparison[b] / baseline[b] for b in blocks]
    return {"left": left[0]["config"]["id"], "right": right[0]["config"]["id"],
            "blocks": blocks, "rightOverLeft": ratios, "ratio": stats(ratios),
            "medianInterval": interval(ratios)}


def comparisons(groups):
    pairs = []
    for left_id, left in groups.items():
        track, runtime, placement, dataset = left_id.split("/")
        targets = []
        if track == "A2" and runtime == "6.0.36":
            targets.extend(f"A2/{version}/{placement}/{dataset}"
                           for version in ("7.0.20", "8.0.34", "9.0.23", "10.0.15", "11.0.0"))
        if track == "A1":
            targets.extend((f"A2/{runtime}/{placement}/{dataset}", f"B/{runtime}/{placement}/{dataset}"))
        if placement == "default":
            targets.extend(f"{track}/{runtime}/{pin}/{dataset}" for pin in ("l3-32", "l3-96", "ccd-32", "ccd-96"))
        if placement in ("l3-32", "ccd-32"):
            targets.append(f"{track}/{runtime}/{placement.split('-')[0]}-96/{dataset}")
        if dataset == "synthetic":
            targets.append(f"{track}/{runtime}/{placement}/upstream")
        pairs.extend(pair_group(left, groups[target]) for target in targets if target in groups)
    return pairs


def summarize(source):
    session = load(source / "session.json")
    complete = load(source / "completed.json")
    runs = load_runs(source / "runs.ndjson")
    configs = session["configurations"]
    if (complete["invalid"] or not complete["sourceUnchanged"] or len(runs) != sum(map(len, session["schedule"]))
            or len(session["schedule"]) != session["plan"]["repeats"]):
        raise ValueError(f"Campaign incomplete or invalid: {source.name}")
    for label, meta in session["datasets"].items():
        if complete["finalSha256"][label] != meta["sha256"]:
            raise ValueError(f"Dataset drift: {label}")
    pinned = {item["label"]: hex(1 << item["selectedLogicalProcessor"])
              for item in session["topology"]["caches"]}
    default_mask = session["topology"]["defaultMask"]
    whole_cache = {item["label"].replace("l3-", "ccd-"): hex(int(item["groupMask"], 16) & int(default_mask, 16))
                   for item in session["topology"]["caches"]}
    masks = {"default": default_mask, **pinned, **whole_cache}
    references = {label: load(source / f"reference-{label}.json")["stdoutSha256"] for label in session["datasets"]}
    groups = {config["id"]: [] for config in configs}
    portable = []
    position = 0
    for block, scheduled in enumerate(session["schedule"], 1):
        for index, config_index in enumerate(scheduled, 1):
            r = runs[position]
            position += 1
            c = configs[config_index]
            meta = session["datasets"][c["dataset"]]
            if (r["block"] != block or r["position"] != index or r["config"] != c or not r["correct"]
                    or r["observedAffinity"] != masks[c["placement"]] or r["requestedAffinity"] != r["observedAffinity"]
                    or r["stdoutSha256"] != r["referenceSha256"] or r["referenceSha256"] != references[c["dataset"]]
                    or r["datasetSha256"] != meta["sha256"] or r["metrics"]["rows"] != meta["rows"]):
                raise ValueError(f"Invalid measurement {source.name}/{block}/{index}")
            groups[c["id"]].append(r)
            fields = ("startedAt", "wallSeconds", "block", "position", "config", "datasetSha256",
                      "referenceSha256", "stdoutSha256", "observedAffinity", "systemBusyCpuSeconds",
                      "startCurrentMHz", "endCurrentMHz")
            public = {key: r[key] for key in fields}
            metrics = {key: value for key, value in r["metrics"].items() if key != "identity"}
            metrics["identity"] = {key: value for key, value in r["metrics"]["identity"].items() if key != "corePath"}
            portable.append(dict(public, session=source.name, metrics=metrics, correct=True))
    summary = []
    for config in configs:
        observations = groups[config["id"]]
        meta = session["datasets"][config["dataset"]]
        elapsed = [r["wallSeconds"] for r in observations]
        summary.append(dict(config, session=source.name, rows=meta["rows"], bytes=meta["bytes"], n=len(elapsed),
                            wall=stats(elapsed), throughput=stats([meta["rows"] / v for v in elapsed]),
                            peakWorkingSet=stats([r["metrics"]["peakWorkingSetBytes"] for r in observations]),
                            allocations=stats([r["metrics"]["allocatedBytes"] for r in observations]),
                            processCpu=stats([r["metrics"]["cpuSeconds"] for r in observations]),
                            systemBusyCpu=stats([r["systemBusyCpuSeconds"] for r in observations])))
    metadata = {key: session[key] for key in ("topology", "cacheCondition", "datasets", "sourceSha256",
                                            "runnerSha256", "configurations", "schedule", "startedAt")}
    metadata["completedAt"] = complete["completedAt"]
    metadata["seed"] = session["plan"]["seed"]
    metadata["references"] = references
    if session.get("powerPlan"):
        metadata["powerPlan"] = session["powerPlan"]
    return summary, comparisons(groups), portable, metadata


def export(destination, sources):
    destination.mkdir(parents=True, exist_ok=True)
    output, pairs, runs, manifests = [], [], [], {}
    for source in sources:
        summary, paired, raw, metadata = summarize(source)
        output.extend(summary)
        pairs.extend(dict(pair, session=source.name) for pair in paired)
        runs.extend(raw)
        manifests[source.name] = metadata
    for name, data in (("summary", output), ("paired", pairs), ("sessions", manifests)):
        (destination / f"{name}.json").write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")
    with (destination / "runs.ndjson").open("w", encoding="utf-8") as stream:
        for row in runs:
            stream.write(json.dumps(row, separators=(",", ":")) + "\n")
    with (destination / "summary.csv").open("w", newline="", encoding="utf-8") as stream:
        writer = csv.writer(stream)
        keys = ("session", "track", "runtime", "placement", "dataset", "rows", "n")
        fields = ("median", "mean", "min", "max", "sd", "cvPercent")
        writer.writerow([*keys, *[f"wall_{field}" for field in fields]])
        for r in output:
            writer.writerow([*[r[key] for key in keys], *[r["wall"][field] for field in fields]])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("campaign", type=Path, nargs="+")
    args = parser.parse_args()
    export(args.output, args.campaign)
