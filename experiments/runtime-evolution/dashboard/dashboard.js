"use strict";

const { rows: results = [], host } = globalThis.billionRowMeasurements ?? {};
const { rows: controlled = [], campaigns = {}, datasets = {} } = globalThis.billionRowControlled ?? {};
const byId = id => document.getElementById(id);
const simple = number => new Intl.NumberFormat("en", { maximumFractionDigits: 2 }).format(number);
const elements = ["dataset", "mode", "runtime", "metric", "placement", "view"].map(byId);
const [dataset, mode, runtime, metric, placement, view] = elements;
const campaign = byId("campaign");
const originalDatasets = [["1000000000", "1 billion rows"], ["100000000", "100 million rows"], ["10000000", "10 million rows"]];
function placementName(label) {
    if (label === "default") return "Default scheduling";
    const [kind, cache] = label.split("-");
    return (kind === "ccd" ? "Whole CCD" : "One logical CPU") + " · " + cache + " MiB L3";
}
const units = {
    wall: value => value,
    throughput: value => value / 1e6,
    peakWorkingSet: value => value / 2 ** 20,
    allocations: value => value,
    parallelEfficiency: value => value * 100,
    startup: value => value * 1000,
    executableBytes: value => value / 1024
};

function element(tag, content, className) {
    const node = document.createElement(tag);
    if (content !== undefined) node.textContent = content;
    if (className) node.className = className;
    return node;
}
function conditionLabel(row) {
    if (row.placement) return ".NET " + row.runtime + " · " + placementName(row.placement);
    if (row.mode === "Scale") return row.workers + (row.workers === 1 ? " requested partition" : " requested partitions");
    if (row.mode === "D") return row.variant + " " + row.runtime;
    if (row.mode === "Ladder") return row.variant;
    if (row.mode === "C") return row.variant + " " + row.runtime;
    return ".NET " + row.runtime;
}

function allocation(value) {
    if (!Number.isFinite(value)) return "—";
    for (const [size, label] of [[2 ** 30, "GiB"], [2 ** 20, "MiB"], [2 ** 10, "KiB"]]) {
        if (value >= size) return simple(value / size) + " " + label;
    }
    return simple(value) + " B";
}

function addOption(select, value, text) {
    const option = element("option", text);
    option.value = value;
    select.append(option);
}

function changeCampaign() {
    const entry = campaigns[campaign.value];
    dataset.replaceChildren();
    const choices = entry ? entry.datasets.map(key => [key, datasets[key].label]) : originalDatasets;
    for (const [value, label] of choices) addOption(dataset, value, label);
    dataset.value = choices[0][0];
    placement.replaceChildren();
    addOption(placement, "", "All placements");
    for (const label of entry?.placements ?? []) addOption(placement, label, placementName(label));
    placement.value = "";
    placement.disabled = !entry;
    render();
}

function render() {
    const entry = campaigns[campaign.value];
    const selected = (entry ? controlled : results).filter(row => row.mode === mode.value &&
        (entry ? row.session === campaign.value && row.dataset === dataset.value : row.rows === Number(dataset.value)) &&
        (!runtime.value || row.runtime === runtime.value) && (!placement.value || row.placement === placement.value));
    const output = byId("rows");
    const plot = byId("plot");
    const table = byId("table-wrap");
    plot.hidden = view.value === "table";
    table.hidden = view.value === "chart";
    const datasetInfo = datasets[entry ? dataset.value : "synthetic-" + dataset.value];
    byId("dataset-summary").textContent = datasetInfo
        ? simple(datasetInfo.rows) + " rows · " + simple(datasetInfo.bytes) + " bytes · " +
          simple(datasetInfo.stations) + " stations · " + datasetInfo.distribution
        : "";
    output.replaceChildren();
    plot.replaceChildren();
    byId("coverage").textContent = selected.length
        ? selected.reduce((total, row) => total + row.n, 0) + " verified process runs"
        : "No verified measurements for this selection.";

    for (const row of selected) {
        const tr = element("tr");
        for (const value of [conditionLabel(row), row.n, simple(row.wall.median),
            simple(row.wall.min) + "–" + simple(row.wall.max),
            Number.isFinite(row.wall.cvPercent) ? simple(row.wall.cvPercent) + "%" : "—",
            simple(row.throughput.median / 1e6), simple(row.peakWorkingSet.median / 2 ** 20),
            allocation(row.allocations?.median)])
            tr.append(element("td", value));
        output.append(tr);
    }
    const values = selected.map(row => {
        const raw = row[metric.value];
        const value = typeof raw === "number" ? raw : raw?.median;
        return Number.isFinite(value) ? units[metric.value](value) : null;
    });
    const scale = metric.value === "allocations" && values.some(value => value > 0)
        ? value => Math.log10(value + 1)
        : value => value;
    const maximum = Math.max(0, ...values.map(scale));
    if (!selected.length || values.every(value => value === null)) {
        plot.append(element("p", selected.length ? "This metric is unavailable for the selected experiment."
            : "Choose another dataset or experiment to explore measured results."));
        return;
    }
    for (const [index, row] of selected.entries()) {
        const value = values[index];
        if (value === null) continue;
        const item = element("div", undefined, "bar");
        const rail = element("div");
        rail.setAttribute("aria-hidden", "true");
        const fill = element("i");
        fill.style.setProperty("--bar-width", (maximum ? 100 * scale(value) / maximum : 0) + "%");
        rail.append(fill);
        const label = metric.value === "allocations" ? allocation(value) : metric.value === "wall"
            ? simple(value) + " (" + simple(row.wall.min) + "–" + simple(row.wall.max) + ")"
            : simple(value);
        item.append(element("span", conditionLabel(row)), rail, element("strong", label));
        plot.append(item);
    }
    if (metric.value === "allocations") plot.append(element("small", "Bars use log₁₀(bytes + 1). Labels show the measured allocation volume."));
}

for (const version of [...new Set(results.map(row => row.runtime))].sort((a, b) => parseInt(a) - parseInt(b)))
    addOption(runtime, version, ".NET " + version);
for (const [key, entry] of Object.entries(campaigns)) addOption(campaign, key, entry.label);
placement.disabled = true;
campaign.addEventListener("change", changeCampaign);
for (const control of elements) control.addEventListener("change", render);
if (host) byId("host").textContent = host;
render();
