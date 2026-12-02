using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;
using System.Text.Json;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = new UTF8Encoding(false);
if (args.Length == 1 && args[0] == "identity")
{
    Console.WriteLine(JsonSerializer.Serialize(Identity()));
    return;
}

if (args.Length is < 2 or > 4)
    throw new ArgumentException("Usage: Experiment [reference|a|b] FILE [WORKERS=1] [BUFFER_BYTES=1048576]");
int workers = args.Length >= 3 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 1;
int bufferBytes = args.Length == 4 ? int.Parse(args[3], CultureInfo.InvariantCulture) : 1024 * 1024;
if (workers <= 0 || workers > 256 || bufferBytes < 128 || bufferBytes > 32 * 1024 * 1024)
    throw new ArgumentOutOfRangeException(nameof(args));

using var process = Process.GetCurrentProcess();
var timer = Stopwatch.StartNew();
long beforeAllocations = GC.GetTotalAllocatedBytes(precise: true);
int[] beforeCollections = Enumerable.Range(0, 3).Select(GC.CollectionCount).ToArray();
(string output, long rows, int stations) = args[0] switch
{
    "reference" when workers == 1 => Reference.Run(args[1]),
    "a" when workers == 1 => Conventional.Run(args[1]),
    "b" => Buffered.Run(args[1], workers, bufferBytes),
    _ => throw new ArgumentException("Unknown implementation or invalid worker count.")
};
Console.Write(output);
Console.Out.Flush();
double workSeconds = timer.Elapsed.TotalSeconds;
long allocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - beforeAllocations;
int[] gcCollections = Enumerable.Range(0, 3).Select(i => GC.CollectionCount(i) - beforeCollections[i]).ToArray();
process.Refresh();
Console.Error.WriteLine(JsonSerializer.Serialize(new
{
    identity = Identity(), rows, stations, workers, bufferBytes, workSeconds, allocatedBytes, gcCollections,
    peakWorkingSetBytes = process.PeakWorkingSet64, cpuSeconds = process.TotalProcessorTime.TotalSeconds
}));

static object Identity()
{
    Assembly core = typeof(object).Assembly;
    return new
    {
        framework = RuntimeInformation.FrameworkDescription,
        runtimeVersion = Environment.Version.ToString(),
        coreLibrary = core.GetName().Version!.ToString(),
        coreInformationalVersion = core.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
        coreFileVersion = core.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version,
        corePath = core.Location,
        architecture = RuntimeInformation.ProcessArchitecture.ToString(),
        targetFramework = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<System.Runtime.Versioning.TargetFrameworkAttribute>()?.FrameworkName,
        serverGc = GCSettings.IsServerGC,
        instructionSets = new { sse2 = Sse2.IsSupported, sse42 = Sse42.IsSupported, avx2 = Avx2.IsSupported, avx512F = typeof(Avx2).Assembly.GetType("System.Runtime.Intrinsics.X86.Avx512F")?.GetProperty("IsSupported")?.GetValue(null) as bool? }
    };
}
