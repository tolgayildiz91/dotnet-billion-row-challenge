using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

if (!OperatingSystem.IsWindows())
    throw new PlatformNotSupportedException("The experiment requires Windows processor affinity.");

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = new UTF8Encoding(false);

if (args is ["identity"])
{
    Console.WriteLine($"{Environment.Version}|{RuntimeInformation.ProcessArchitecture}|{RuntimeFeature.IsDynamicCodeSupported}|{RuntimeFeature.IsDynamicCodeCompiled}|{DelimiterExperiments.Avx512Path}");
    return 0;
}

if (args is ["self-test"])
{
    Console.WriteLine(ParallelChecks.Run());
    return 0;
}

if (args is ["reference", var referencePath])
{
    var expected = Reference.Run(referencePath);
    Console.Write(expected.Output);
    Console.Error.WriteLine($"{expected.Rows}|{expected.Stations}");
    return 0;
}

if (args is not ["run", var input, var count] ||
    !int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out int workers) || workers < 1)
{
    Console.Error.WriteLine("Usage: DeploymentProbe identity | self-test | reference FILE | run FILE WORKERS");
    return 2;
}

return Run(input, workers);

[SupportedOSPlatform("windows")]
static int Run(string input, int workers)
{
    const int bufferBytes = 1024 * 1024;
    const string mode = "opt-packed-fast-tag-v512-pinned";
    if (!DelimiterExperiments.Avx512Path)
        throw new PlatformNotSupportedException("The measured parser requires AVX-512BW.");

    Reader.Strategy strategy = Reader.Strategy.Parse(mode);
    using var process = Process.GetCurrentProcess();
    CollectionCounts beforeCollections = ReadCollections();
    long beforeAllocation = GC.GetTotalAllocatedBytes(precise: true);
    long start = Stopwatch.GetTimestamp();
    var result = Reader.Run(input, workers, workers, bufferBytes, strategy, diagnostics: null);
    Console.Write(result.Output);
    Console.Out.Flush();
    double workSeconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
    long allocated = GC.GetTotalAllocatedBytes(precise: true) - beforeAllocation;
    CollectionCounts afterCollections = ReadCollections();

    process.Refresh();
    var metrics = new Metrics(
        Environment.Version.ToString(), RuntimeInformation.ProcessArchitecture.ToString(),
        RuntimeFeature.IsDynamicCodeSupported, RuntimeFeature.IsDynamicCodeCompiled, DelimiterExperiments.Avx512Path,
        System.Runtime.GCSettings.IsServerGC, mode, workers, bufferBytes, result.Rows, result.Stations,
        workSeconds, allocated, new CollectionCounts(afterCollections.Gen0 - beforeCollections.Gen0,
            afterCollections.Gen1 - beforeCollections.Gen1, afterCollections.Gen2 - beforeCollections.Gen2),
        process.PeakWorkingSet64, process.PrivateMemorySize64, process.TotalProcessorTime.TotalSeconds);
    Console.Error.WriteLine(JsonSerializer.Serialize(metrics, ProbeJsonContext.Default.Metrics));
    return 0;
}

static CollectionCounts ReadCollections() => new(GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));

internal readonly record struct CollectionCounts(int Gen0, int Gen1, int Gen2);

internal sealed record Metrics(string RuntimeVersion, string Architecture, bool DynamicCodeSupported,
    bool DynamicCodeCompiled, bool Avx512Bw, bool ServerGc, string Mode, int Workers, int BufferBytes,
    long Rows, int Stations, double WorkSeconds, long ManagedAllocatedBytes, CollectionCounts GcCollections,
    long PeakWorkingSetBytes, long PrivateBytesAtSample, double CpuSeconds);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Metrics))]
internal sealed partial class ProbeJsonContext : JsonSerializerContext;
