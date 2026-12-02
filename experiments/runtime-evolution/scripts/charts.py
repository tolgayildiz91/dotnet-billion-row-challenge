import json
import math
import os
import sys
from html import escape
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

PALETTE = ["#275c86", "#16897e", "#795498"]
INK = "#162645"
MUTED = "#49627d"
GRID = "#dce5ef"
PAPER = "#f6f9fd"
TEAL = "#76e1d3"
FONT_FOLDER = Path(os.environ.get("WINDIR", "C:/Windows")) / "Fonts"


def font(size, bold):
    try:
        return ImageFont.truetype(str(FONT_FOLDER / ("segoeuib.ttf" if bold else "segoeui.ttf")), size)
    except OSError:
        return ImageFont.truetype("DejaVuSans-Bold.ttf" if bold else "DejaVuSans.ttf", size)


class Figure:
    def __init__(self, width, height, background=PAPER):
        self.width = width
        self.height = height
        self.scale = 2
        self.image = Image.new("RGB", (width * self.scale, height * self.scale), background)
        self.draw = ImageDraw.Draw(self.image)
        self.svg = [
            f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {width} {height}" role="img">',
            f'<rect width="{width}" height="{height}" fill="{background}"/>',
        ]

    def text(self, x, y, value, size=16, color=INK, bold=False, anchor="start"):
        anchor_code = {"start": "lt", "end": "rt", "middle": "mt"}[anchor]
        self.draw.text((x * self.scale, y * self.scale), value, fill=color,
                       font=font(size * self.scale, bold), anchor=anchor_code)
        weight = 700 if bold else 400
        self.svg.append(
            f'<text x="{x}" y="{y}" fill="{color}" font-family="Segoe UI, sans-serif" '
            f'font-size="{size}" font-weight="{weight}" dominant-baseline="hanging" text-anchor="{anchor}">'
            f'{escape(value)}</text>'
        )

    def rectangle(self, x, y, width, height, color):
        if width <= 0 or height <= 0:
            return
        self.draw.rectangle((x * self.scale, y * self.scale, (x + width) * self.scale,
                             (y + height) * self.scale), fill=color)
        self.svg.append(f'<rect x="{x}" y="{y}" width="{width}" height="{height}" fill="{color}"/>')

    def line(self, x1, y1, x2, y2, color, width=1):
        self.draw.line(tuple(value * self.scale for value in (x1, y1, x2, y2)), fill=color, width=width * self.scale)
        self.svg.append(
            f'<line x1="{x1}" y1="{y1}" x2="{x2}" y2="{y2}" stroke="{color}" stroke-width="{width}"/>'
        )

    def dot(self, x, y, radius, color):
        self.draw.ellipse(((x - radius) * self.scale, (y - radius) * self.scale,
                           (x + radius) * self.scale, (y + radius) * self.scale), fill=color)
        self.svg.append(f'<circle cx="{x}" cy="{y}" r="{radius}" fill="{color}"/>')

    def save(self, destination, name):
        destination.mkdir(parents=True, exist_ok=True)
        self.image.save(destination / f"{name}.png", dpi=(192, 192), optimize=True)
        (destination / f"{name}.svg").write_text("\n".join(self.svg + ["</svg>"]) + "\n", encoding="utf-8")


def nice_axis(maximum):
    order = 10 ** math.floor(math.log10(maximum / 4)) if maximum > 0 else 1
    interval = math.ceil(maximum / (4 * order)) * order
    return interval * 4, interval


def labels_for(rows):
    return [r["runtime"] for r in rows]


def bars(destination, name, title, subtitle, unit, labels, series, formatter=lambda x: f"{x:.1f}"):
    figure = Figure(900, 190 + 64 * len(labels))
    figure.text(44, 32, title, 34, bold=True)
    figure.text(44, 83, subtitle, 17, MUTED)
    left, right, top = 148, 820, 132
    max_value, interval = nice_axis(max(max(series_values) for _, series_values in series) * 1.1)
    for tick in range(5):
        x = round(left + (right - left) * tick / 4)
        figure.line(x, top, x, top + 64 * len(labels), GRID)
        figure.text(x, top + 64 * len(labels) + 11, f"{tick * interval:g}", 14, MUTED, anchor="middle")
    figure.text(44, top + 64 * len(labels) + 11, unit, 14, MUTED)
    for index, label in enumerate(labels):
        base = top + 64 * index
        figure.text(44, base + 24, label, 16, bold=True)
        step = 40 / len(series)
        for sub, (_, series_values) in enumerate(series):
            y = round(base + 11 + sub * step)
            value = series_values[index]
            width = round((right - left) * value / max_value)
            figure.rectangle(left, y, width, round(step - 4), PALETTE[sub])
            figure.text(left + width + 7, y + 1, formatter(value), 13, MUTED)
    for index, (series_name, _) in enumerate(series):
        figure.rectangle(44 + 190 * index, 108, 11, 11, PALETTE[index])
        figure.text(62 + 190 * index, 106, series_name, 13, MUTED)
    figure.save(destination, name)


def variability(destination, rows):
    figure = Figure(900, 190 + 56 * len(rows))
    figure.text(44, 32, "How much did timings move?", 34, bold=True)
    figure.text(44, 83, "Track A1 · each point is one fresh process · vertical marks are medians", 17, MUTED)
    left, right, top = 148, 822, 130
    limit, interval = nice_axis(max(row["wall"]["max"] for row in rows) * 1.05)
    position = lambda seconds: round(left + (right - left) * seconds / limit)
    for tick in range(5):
        x = position(tick * interval)
        figure.line(x, top, x, top + 55 * len(rows), GRID)
        figure.text(x, top + 55 * len(rows) + 10, f"{tick * interval:g}", 14, MUTED, anchor="middle")
    figure.text(44, top + 55 * len(rows) + 10, "Seconds", 14, MUTED)
    for index, row in enumerate(rows):
        y = top + 26 + index * 55
        metric = row["wall"]
        figure.text(44, y - 8, row["runtime"], 16, bold=True)
        figure.line(position(metric["min"]), y, position(metric["max"]), y, PALETTE[0], 2)
        median = position(metric["median"])
        figure.line(median, y - 18, median, y + 18, PALETTE[1], 3)
        for run, sample in enumerate(row["samples"]):
            figure.dot(position(sample["seconds"]), y + (run - 2) * 5, 4, PALETTE[0])
    figure.save(destination, "measurement-variability")


def same_source_and_il(destination, source, fixed):
    figure = Figure(900, 190 + 64 * len(source))
    figure.text(44, 32, "Same source and same managed IL", 34, bold=True)
    figure.text(44, 83, "1 billion rows · Windows x64 · dots show medians and lines show observed ranges", 17, MUTED)
    for index, name in enumerate(("A1 · TFMs", "A2 · net6.0")):
        figure.rectangle(44 + 190 * index, 108, 11, 11, PALETTE[index])
        figure.text(62 + 190 * index, 106, name, 13, MUTED)
    left, right, top = 148, 822, 130
    limit, interval = nice_axis(max(row["wall"]["max"] for row in source + fixed) * 1.05)
    position = lambda seconds: round(left + (right - left) * seconds / limit)
    for tick in range(5):
        x = position(tick * interval)
        figure.line(x, top, x, top + 64 * len(source), GRID)
        figure.text(x, top + 64 * len(source) + 10, f"{tick * interval:g}", 14, MUTED, anchor="middle")
    figure.text(44, top + 64 * len(source) + 10, "Seconds", 14, MUTED)
    for index, (same_source, same_il) in enumerate(zip(source, fixed)):
        y = top + 31 + index * 64
        figure.text(44, y - 9, same_source["runtime"], 16, bold=True)
        for series, row in enumerate((same_source, same_il)):
            offset = y + (-10 if series == 0 else 10)
            color = PALETTE[series]
            metric = row["wall"]
            low, center, high = (position(metric[name]) for name in ("min", "median", "max"))
            figure.line(low, offset, high, offset, color, 2)
            figure.line(low, offset - 4, low, offset + 4, color)
            figure.line(high, offset - 4, high, offset + 4, color)
            figure.dot(center, offset, 5, color)
    figure.save(destination, "same-source-vs-same-il")


def cover(destination):
    figure = Figure(900, 510, "#101f3b")
    for x in range(36, 900, 41):
        figure.line(x, 0, x, 510, "#1b3052")
    for y in range(24, 510, 41):
        figure.line(0, y, 900, y, "#1b3052")
    figure.rectangle(0, 0, 550, 510, "#101f3b")
    figure.text(54, 59, ".NET PERFORMANCE RESEARCH", 18, TEAL, True)
    figure.text(52, 136, "The Billion Row", 66, "#ffffff", True)
    figure.text(52, 211, "Experiment", 66, "#ffffff", True)
    figure.text(57, 319, "One input. Six runtime generations.", 25, "#cad9ef")
    figure.text(57, 357, "Windows x64  /  .NET 6–11", 22, "#cad9ef")
    for index in range(6):
        y = 113 + 50 * index
        figure.rectangle(638, y, 188, 31, "#274468")
        figure.text(653, y + 5, f".NET {6 + index}", 16, "#b2eeeb", True)
    figure.save(destination, "billion-row-experiment")


def social(destination):
    figure = Figure(600, 315, "#101f3b")
    for x in range(420, 600, 28):
        figure.line(x, 0, x, 315, "#1b3052")
    for y in range(0, 315, 28):
        figure.line(420, y, 600, y, "#1b3052")
    figure.text(32, 33, ".NET PERFORMANCE RESEARCH", 15, TEAL, True)
    figure.text(30, 89, "The Billion Row", 42, "#ffffff", True)
    figure.text(30, 138, "Experiment", 42, "#ffffff", True)
    figure.text(32, 231, "One verified workload across six .NET runtimes", 17, "#cad9ef")
    for index in range(6):
        y = 48 + 32 * index
        figure.rectangle(466, y, 96, 23, "#274468")
        figure.text(476, y + 4, f".NET {6 + index}", 13, "#b2eeeb", True)
    figure.save(destination, "billion-row-social-card")


def supplemental(destination, rows):
    windows = "Windows x64 · fresh processes"
    sizes = (10**7, 10**8, 10**9)
    screens = {mode: sorted((row for row in rows if row["mode"] == mode and row["runtime"] == "11.0.0"),
                            key=lambda row: row["rows"]) for mode in ("A1", "B")}
    if all(tuple(row["rows"] for row in value) == sizes for value in screens.values()):
        bars(destination, "dataset-scaling", "Measured dataset sizes",
             "10M and 100M single-run screens · 1B uses five-run medians · .NET 11", "Seconds", ["10M", "100M", "1B"],
             [(mode, [row["wall"]["median"] for row in group]) for mode, group in screens.items()])
    scale = sorted((row for row in rows if row["mode"] == "Scale" and row["rows"] == 10**9),
                   key=lambda row: row["workers"])
    if scale:
        label = [str(row["workers"]) for row in scale]
        bars(destination, "parallel-scaling", "Parallel partition scaling",
             f"Track B · 1 billion rows · {windows}", "Seconds", label,
             [("Wall time", [row["wall"]["median"] for row in scale])])
        bars(destination, "parallel-efficiency", "Parallel efficiency",
             "Speedup divided by requested partitions · Track B · 1 billion rows", "%", label,
             [("Efficiency", [100 * row["parallelEfficiency"] for row in scale])])
    ladder = [row for row in rows if row["mode"] == "Ladder"]
    if ladder:
        size = max(row["rows"] for row in ladder)
        ladder = sorted((row for row in ladder if row["rows"] == size), key=lambda row: row["variant"])
        bars(destination, "optimization-ladder", "The optimization ladder",
             f"{size:,} rows · .NET 11 · V0 to V5", "Seconds", [row["variant"].split(" · ")[0] for row in ladder],
             [("Wall time", [row["wall"]["median"] for row in ladder])])
    runtime_matrix = [row for row in rows if row["mode"] == "C"]
    if runtime_matrix:
        size = max(row["rows"] for row in runtime_matrix)
        runtime_matrix = [row for row in runtime_matrix if row["rows"] == size]
        text = [row for row in runtime_matrix if row["variant"] == "Runtime-tuned text"]
        common = [row for row in runtime_matrix if row["variant"] == "Common UTF-8"]
        if len(text) == len(common) == 6 and labels_for(text) == labels_for(common):
            bars(destination, "runtime-candidates", "Runtime-tuned text and buffered UTF-8",
                 f"{size:,} rows · {windows}", "Seconds", labels_for(text),
                 [("Tuned text", [row["wall"]["median"] for row in text]),
                  ("Buffered UTF-8", [row["wall"]["median"] for row in common])])
    deployment = [row for row in rows if row["mode"] == "D"]
    if deployment:
        size = max(row["rows"] for row in deployment)
        deployment = [row for row in deployment if row["rows"] == size]
        native = {row["runtime"]: row for row in deployment if row["variant"] == "Native AOT"}
        jit = {row["runtime"]: row for row in deployment if row["variant"] == "JIT"}
        versions = sorted(native.keys() & jit.keys(), key=lambda version: int(version.split(".")[0]))
        if versions:
            bars(destination, "jit-vs-native-aot", "JIT and Native AOT",
                 f"Same buffered parser · {size:,} rows · Windows x64", "Seconds", versions,
                 [("JIT", [jit[v]["wall"]["median"] for v in versions]),
                  ("Native AOT", [native[v]["wall"]["median"] for v in versions])])
            bars(destination, "native-startup", "Deployment process startup",
                 "Fresh process identity command · Windows x64", "Milliseconds", versions,
                 [("JIT", [jit[v]["startup"]["median"] * 1000 for v in versions]),
                  ("Native AOT", [native[v]["startup"]["median"] * 1000 for v in versions])])


def main():
    if len(sys.argv) != 4:
        raise SystemExit("Usage: python charts.py SUMMARY_JSON CHART_DIR COVER_DIR")
    rows = json.loads(Path(sys.argv[1]).read_text(encoding="utf-8-sig"))
    destination = Path(sys.argv[2])
    data = {mode: [r for r in rows if r["rows"] == 10**9 and r["mode"] == mode and r["n"] >= 5]
            for mode in ("A1", "A2", "B")}
    for mode in data:
        data[mode].sort(key=lambda r: int(r["runtime"].split(".")[0]))
    a1, a2, b = [data[mode] for mode in ("A1", "A2", "B")]
    if any(len(values) != 6 for values in (a1, a2, b)):
        raise SystemExit("Headline charts require six verified runtimes in A1, A2 and B, with five repetitions.")
    if labels_for(a1) != labels_for(a2) or labels_for(a1) != labels_for(b):
        raise SystemExit("Headline runtimes disagree.")
    labels = labels_for(a1)
    meta = "1 billion rows · Windows x64 · median of five fresh processes"
    median = lambda data, key, ratio=1: [row[key]["median"] / ratio for row in data]
    for mode, title, group in (("a", "Track A1 · Conventional C#", a1), ("b", "Track B · Buffered UTF-8", b)):
        bars(destination, f"track-{mode}-execution", title, meta, "Seconds", labels,
             [(title.split(" · ")[0], median(group, "wall"))])
        bars(destination, f"track-{mode}-throughput", title + " throughput", meta, "M rows/s", labels,
             [(title.split(" · ")[0], median(group, "throughput", 1e6))])
    bars(destination, "runtime-vs-code", "Runtime upgrade and code changes", meta, "Seconds",
         [".NET 6 A1", ".NET 11 A1", ".NET 6 B", ".NET 11 B"],
         [("Wall time", [a1[0]["wall"]["median"], a1[-1]["wall"]["median"], b[0]["wall"]["median"], b[-1]["wall"]["median"]])])
    bars(destination, "relative-speedup", "Speedup within each track", meta + " · vs .NET 6", "×", labels,
         [(track, [r["speedupVsNet6"] for r in data[track]]) for track in ("A1", "A2", "B")],
         lambda value: f"{value:.2f}×")
    bars(destination, "peak-memory", "Peak process working set", meta, "MiB", labels,
         [("A1", median(a1, "peakWorkingSet", 2**20)), ("B", median(b, "peakWorkingSet", 2**20))])
    bars(destination, "managed-allocations", "Managed allocation volume", meta, "GiB", labels,
         [("A1", median(a1, "allocations", 2**30)), ("B", median(b, "allocations", 2**30))],
         lambda value: f"{value:.3g}")
    bars(destination, "gc-collections", "Garbage collections by generation", "Track A1 · 1 billion rows · median counts", "Collections", labels,
         [(f"Gen {gen}", [r["collections"][gen]["median"] for r in a1]) for gen in range(3)],
         lambda value: f"{value:g}")
    same_source_and_il(destination, a1, a2)
    variability(destination, a1)
    supplemental(destination, rows)
    cover(Path(sys.argv[3]))
    social(Path(sys.argv[3]))


if __name__ == "__main__":
    main()
