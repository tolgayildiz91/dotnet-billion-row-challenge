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
    Console.WriteLine(JsonSerializer.Serialize(SelfTest.Run()));
    return;
}

if (args.Length is < 2 or > 5)
    throw new ArgumentException("Phase4 MODE FILE [PARTITIONS] [BUFFER_BYTES] [MAX_CONCURRENCY]");

int partitions = args.Length < 3 ? 1 : int.Parse(args[2], CultureInfo.InvariantCulture);
int bufferBytes = args.Length < 4 ? 1048576 : int.Parse(args[3], CultureInfo.InvariantCulture);
int maxWorkers = args.Length < 5 ? partitions : int.Parse(args[4], CultureInfo.InvariantCulture);
if (partitions is < 1 or > 256 || bufferBytes is < 128 or > 32 * 1024 * 1024 || maxWorkers < 1 || maxWorkers > partitions)
    throw new ArgumentOutOfRangeException(nameof(args));

string mode = args[0];
if (mode == "b" && maxWorkers != partitions)
    throw new ArgumentException("The baseline uses one scheduling limit per requested partition.");
bool collect = Environment.GetEnvironmentVariable("BILLION_ROW_PARTITION_DIAGNOSTICS") == "1";
using var process = Process.GetCurrentProcess();
var timer = Stopwatch.StartNew();
long beforeAllocations = GC.GetTotalAllocatedBytes(precise: true);
int[] beforeCollections = Enumerable.Range(0, 3).Select(GC.CollectionCount).ToArray();
PartitionDiagnostics? diagnostics = collect ? new(partitions) : null;
(string output, long rows, int stations) = mode == "b"
    ? Buffered.Run(args[1], partitions, bufferBytes)
    : OptimizedReader.Run(args[1], partitions, maxWorkers, bufferBytes, mode, diagnostics);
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
    avx2 = DelimiterExperiments.Avx2Path, avx512bw = DelimiterExperiments.Avx512Path,
    peakWorkingSetBytes = process.PeakWorkingSet64, cpuSeconds = process.TotalProcessorTime.TotalSeconds,
    diagnostics
}));
