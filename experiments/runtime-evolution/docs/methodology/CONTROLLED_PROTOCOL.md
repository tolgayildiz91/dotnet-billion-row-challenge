# Controlled follow-up

The original six-runtime, one-billion-row matrix is the reference campaign. The follow-up changes process placement and repeats selected conditions. Each campaign has its own data, schedule and outcome checks.

## Windows CPU placement

The Python runner uses `GetLogicalProcessorInformationEx` to find physical core and L3-sharing masks on a single Windows processor group. The Ryzen 9 9950X3D used here reported two eight-core groups with 96 and 32 MiB of L3. Both expose two logical processors per core. The following labels describe the eligible processors for the whole child process.

| Label | Eligible CPUs on this host | Placement |
|---|---:|---|
| `default` | 32 | Inherit the launching process's original Windows mask |
| `l3-32` | 1 | One logical processor from the 32 MiB L3 group |
| `l3-96` | 1 | One logical processor from the 96 MiB L3 group |
| `ccd-32` | 16 | Full group sharing 32 MiB L3 |
| `ccd-96` | 16 | Full group sharing 96 MiB L3 |

The launcher temporarily narrows its own affinity before creating a child and restores it afterward. Windows inherits that affinity on creation. The runner checks the child process mask via its handle before reading output. The default and pinned arms use the same launcher. The fixed single-CPU arms change eligible processor count and make helper threads share one CPU. Whole-CCD masks allow migration within a group. The two CCDs also differ in characteristics such as boost behavior. Treat the comparison as placement sensitivity. [Windows affinity API](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-setprocessaffinitymask) · [AMD CPU specifications](https://www.amd.com/en/products/processors/desktops/ryzen/9000-series/amd-ryzen-9-9950x3d.html)

## Timing and validation

One child runs at a time. A block contains each scheduled condition once, in a deterministic shuffled order. The timed interval starts immediately before process creation and ends after exit and pipe collection. Environment overrides to .NET and CoreCLR are removed, preserving the framework defaults. The dataset hash, expected dimensions, exact runtime patch, artifact hashes and output hash are checked. Track A2 uses the same DLL, runtime config and dependency manifest throughout.

Reference reads and hashing are outside the timed blocks and touch the whole file. OS file residency was uncontrolled. The runner records system busy CPU time and optional Windows processor MHz snapshots around each child. Aggregate CPU time contains workload and background work. Those observations cannot quantify per-thread migration, effective MHz throughout the run, thermal throttling, filesystem residency or time in GC pauses.

`results/controlled/summary.csv` contains sample median, mean, minimum, maximum, sample standard deviation and CV. `paired.json` gives right/left wall-time ratios by matching block and distribution-free order-statistic median intervals when sample size supports at least 95% coverage under exchangeable independent blocks. Small-sample pair ratios remain descriptive. See the individual runs for arrangement and dispersion.

## Reproduce a controlled campaign

From this experiment directory, build with the pinned SDK and generate the inputs as in the repository README. Install Python 3.11 or later. First inspect the available placement labels:

    python benchmarks/controlled.py --topology

Save a plan beside the generated dataset or edit the relative input path. Set a future local deadline. The labels refer to observed cache capacities on the test machine, so check the topology before reusing this plan.

    {
      "deadline": "2099-12-31T23:00:00+00:00",
      "repeats": 5,
      "seed": 20261202,
      "datasets": { "synthetic": "datasets/measurements.txt" },
      "conditions": [
        ["A2", "6.0.36", "ccd-96", "synthetic"],
        ["A2", "11.0.0", "ccd-96", "synthetic"],
        ["A1", "11.0.0", "ccd-96", "synthetic"],
        ["B", "11.0.0", "ccd-96", "synthetic"]
      ]
    }

    python benchmarks/controlled.py plan.json reproduction/controlled
    python scripts/summarize-controlled.py reproduction/curated reproduction/controlled

The reproduction commands produce local session manifests containing the randomized schedule, dataset hashes, runner hash, build-artifact hashes and topology. The reported campaign is summarized in the [condition results](../../results/controlled/summary.csv) and [paired-block comparisons](../../results/controlled/paired.json).

## Input sensitivity

The alternative dataset uses the unmodified upstream generator pinned at `db064194be375edc02d6dbcd21268ad40f7e2869`. It chooses stations uniformly from a fixed catalog and uses station-specific Gaussian temperatures with a standard deviation of 10 °C before rounding to tenths. It uses `ThreadLocalRandom` and exposes no seed. Regeneration produces another sample from the same generator. The archived hash identifies this specific input. Its station catalog, temperature distribution, name bytes and file size all differ from the synthetic workload, so the comparison tests those input changes together. [Upstream generator source and Apache-2.0 header](https://github.com/gunnarmorling/1brc/blob/db064194be375edc02d6dbcd21268ad40f7e2869/src/main/java/dev/morling/onebrc/CreateMeasurements.java)

With Java 21, fetch that pinned source and run it from a fresh output directory. It writes `measurements.txt` to the current directory.

    java '-Dfile.encoding=UTF-8' '-Duser.language=en' '-Duser.country=US' --source 21 CreateMeasurements.java 100000000
    node path/to/experiment/scripts/InspectDataset.mjs measurements.txt

The observed dimensions, input SHA-256 and canonical output SHA-256 are in the [upstream sample manifest](../../results/datasets/upstream-java-100m.json).
