"""Render the Article 01 cover and social figures from the historical summary."""

import argparse
import json
import math
from pathlib import Path

from charts import Figure, GRID, INK, MUTED, PALETTE, TEAL


def cover(destination):
    figure = Figure(960, 510, "#101f3b")
    for x in range(704, 960, 32):
        figure.line(x, 0, x, 510, "#203554")
    for y in range(0, 510, 32):
        figure.line(705, y, 960, y, "#203554")
    for index in range(6):
        y = 86 + 56 * index
        figure.text(742, y, f".NET {6 + index}", 22, "#a7bdda", True)
        figure.line(742, y + 35, 885, y + 35, "#365171", 1)
    figure.rectangle(62, 82, 52, 5, TEAL)
    for index, title in enumerate(("ONE BILLION ROWS.", "SIX .NET VERSIONS.", "ZERO SOURCE CHANGES.")):
        figure.text(60, 129 + index * 91, title, 45, TEAL if index == 2 else "#ffffff", True)
    figure.save(destination, "article01-cover")


def wall_figure(destination, data):
    figure = Figure(840, 540)
    figure.text(34, 30, "Runtime upgrade vs. implementation", 34, bold=True)
    figure.text(35, 81, "One billion rows · Original campaign · Five processes per condition", 19, MUTED)
    figure.text(35, 110, "Dots mark medians. Lines show observed min–max.", 18, MUTED)
    origin, right, start = 331, 785, 175
    x = lambda value: origin + (right - origin) * value / 150
    for tick in (0, 30, 60, 90, 120, 150):
        figure.line(x(tick), start, x(tick), 450, GRID)
        figure.text(x(tick), 470, str(tick), 18, MUTED, anchor="middle")
    for index, (label, row, color) in enumerate(data):
        y = start + 32 + index * 68
        wall = row["wall"]
        figure.text(35, y - 16, label, 20, bold=True)
        figure.text(35, y + 12, f"{wall['median']:.1f} s  [{wall['min']:.1f}–{wall['max']:.1f}]", 18, MUTED)
        for key in ("min", "max"):
            figure.line(x(wall[key]), y - 7, x(wall[key]), y + 7, color, 2)
        figure.line(x(wall["min"]), y, x(wall["max"]), y, color, 4)
        figure.dot(x(wall["median"]), y, 7, color)
    figure.text(785, 496, "Wall time (seconds)", 18, MUTED, anchor="end")
    figure.save(destination, "article01-runtime-vs-code")


def allocation_figure(destination, conventional, optimized):
    figure = Figure(840, 482)
    figure.text(34, 30, "Total managed allocation", 36, bold=True)
    figure.text(35, 84, ".NET 11 · One billion rows · Original campaign · Five runs per condition", 18, MUTED)
    figure.text(35, 111, "Log scale · dots are medians · lines are min–max", 18, MUTED)
    origin, right, top = 355, 783, 167
    x = lambda value: origin + (right - origin) * (math.log2(value) - 20) / 20
    for power, label in ((20, "1 MiB"), (25, "32 MiB"), (30, "1 GiB"), (35, "32 GiB"), (40, "1 TiB")):
        position = x(2**power)
        figure.line(position, top, position, 345, GRID)
        figure.text(position, 363, label, 16, MUTED, anchor="middle")
    for index, (label, row, divisor, unit, digits) in enumerate((
            ("A1 · Conventional", conventional, 2**30, "GiB", 3),
            ("B · Buffered UTF-8", optimized, 2**20, "MiB", 2))):
        y = 218 + 91 * index
        stats = row["allocations"]
        color = PALETTE[index]
        figure.text(35, y - 20, label, 21, bold=True)
        figure.text(35, y + 8, f"{stats['median'] / divisor:.{digits}f} {unit}", 28, color, True)
        lower, upper = x(stats["min"]), x(stats["max"])
        figure.line(lower, y, upper, y, color, 4)
        for position in (lower, upper):
            figure.line(position, y - 7, position, y + 7, color, 2)
        figure.dot(x(stats["median"]), y, 7, color)
    ratio = conventional["allocations"]["median"] / optimized["allocations"]["median"]
    figure.text(35, 421, f"A1 allocated {ratio:,.0f}× as many managed bytes over the workload.", 20, INK, True)
    figure.save(destination, "article01-managed-allocation")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("summary", type=Path)
    parser.add_argument("charts", type=Path)
    parser.add_argument("covers", type=Path)
    args = parser.parse_args()
    rows = json.loads(args.summary.read_text(encoding="utf-8-sig"))
    original = {(row["mode"], row["runtime"]): row for row in rows
                if row["session"] == "full-1b" and row["rows"] == 10**9 and row["n"] == 5}
    a2_net6 = original["A2", "6.0.36"]
    a2_net11 = original["A2", "11.0.0"]
    a1_net11 = original["A1", "11.0.0"]
    b_net11 = original["B", "11.0.0"]
    wall_figure(args.charts, [(".NET 6 · same binary", a2_net6, PALETTE[0]),
                             (".NET 11 · same binary", a2_net11, PALETTE[0]),
                             (".NET 11 · conventional rebuild", a1_net11, PALETTE[0]),
                             (".NET 11 · buffered UTF-8", b_net11, PALETTE[1])])
    allocation_figure(args.charts, a1_net11, b_net11)
    cover(args.covers)


if __name__ == "__main__":
    main()
