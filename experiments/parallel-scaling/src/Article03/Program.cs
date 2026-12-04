using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = new UTF8Encoding(false);

if (args.Length == 1 && args[0] == "self-test")
{
    Console.WriteLine(JsonSerializer.Serialize(ParallelChecks.Run()));
    return;
}

if (args.Length is < 2 or > 5)
    throw new ArgumentException("Article03 MODE FILE [PARTITIONS] [BUFFER_BYTES] [MAX_CONCURRENCY]");

int partitions = args.Length < 3 ? 1 : int.Parse(args[2], CultureInfo.InvariantCulture);
int bufferBytes = args.Length < 4 ? 1048576 : int.Parse(args[3], CultureInfo.InvariantCulture);
int maxWorkers = args.Length < 5 ? partitions : int.Parse(args[4], CultureInfo.InvariantCulture);
if (partitions is < 1 or > 256 || bufferBytes is < 128 or > 32 * 1024 * 1024 || maxWorkers < 1 || maxWorkers > partitions)
    throw new ArgumentOutOfRangeException(nameof(args));

string mode = args[0];
Reader.Strategy strategy = Reader.Strategy.Parse(mode);
bool collect = Environment.GetEnvironmentVariable("BILLION_ROW_PARTITION_DIAGNOSTICS") == "1";
using var process = Process.GetCurrentProcess();
var timer = Stopwatch.StartNew();
long beforeAllocations = GC.GetTotalAllocatedBytes(precise: true);
long beforeContentions = collect ? Monitor.LockContentionCount : 0;
int[] beforeCollections = Enumerable.Range(0, 3).Select(GC.CollectionCount).ToArray();
PartitionDiagnostics? diagnostics = collect ? new() : null;
(string output, long rows, int stations) = Reader.Run(args[1], partitions, maxWorkers, bufferBytes, strategy, diagnostics);
Console.Write(output);
Console.Out.Flush();
double workSeconds = timer.Elapsed.TotalSeconds;
long allocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - beforeAllocations;
int[] gcCollections = Enumerable.Range(0, 3).Select(i => GC.CollectionCount(i) - beforeCollections[i]).ToArray();
process.Refresh();
Assembly core = typeof(object).Assembly;
Console.Error.WriteLine(JsonSerializer.Serialize(new
{
    identity = new
    {
        runtimeVersion = Environment.Version.ToString(),
        architecture = RuntimeInformation.ProcessArchitecture.ToString(),
        targetFramework = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<System.Runtime.Versioning.TargetFrameworkAttribute>()?.FrameworkName,
        corePath = core.Location,
        coreInformationalVersion = core.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
    },
    mode, rows, stations, workers = partitions, maxWorkers, bufferBytes, workSeconds, allocatedBytes, gcCollections,
    strategy.Parser, strategy.Schedule, strategy.ChunkBytes, verifiedWorkerAffinity = strategy.Schedule == "pinned",
    serverGc = System.Runtime.GCSettings.IsServerGC,
    processorCount = Environment.ProcessorCount,
    lockContentions = collect ? (long?)(Monitor.LockContentionCount - beforeContentions) : null,
    threadPoolThreadCount = collect ? (int?)ThreadPool.ThreadCount : null,
    avx2 = DelimiterExperiments.Avx2Path, avx512bw = DelimiterExperiments.Avx512Path,
    peakWorkingSetBytes = process.PeakWorkingSet64, cpuSeconds = process.TotalProcessorTime.TotalSeconds,
    diagnostics
}));
