using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = new UTF8Encoding(false);
if (args.Length == 1 && args[0] == "startup")
{
    Console.WriteLine(RuntimeIdentity());
    return;
}
if (args.Length is < 2 or > 3)
    throw new ArgumentException("Usage: Variants a|span|fixed|ref|runtime|b FILE [WORKERS=1]");
int workers = args.Length == 3 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 1;
if (workers is < 1 or > 256 || (workers > 1 && args[0] != "b"))
    throw new ArgumentOutOfRangeException(nameof(workers));

using var process = Process.GetCurrentProcess();
string? affinityRequest = Environment.GetEnvironmentVariable("BILLION_ROW_AFFINITY");
string? appliedAffinity = null;
if (affinityRequest is not null)
{
    long mask = long.Parse(affinityRequest, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    if (!OperatingSystem.IsWindows() || mask <= 0)
        throw new ArgumentException("The affinity control requires a positive Windows x64 mask.");
    process.ProcessorAffinity = new IntPtr(mask);
    appliedAffinity = process.ProcessorAffinity.ToInt64().ToString("x", CultureInfo.InvariantCulture);
}
var start = Stopwatch.StartNew();
long allocated = GC.GetTotalAllocatedBytes(precise: true);
int[] before = Enumerable.Range(0, 3).Select(GC.CollectionCount).ToArray();
(string output, long rows, int stationCount) = args[0] switch
{
    "a" => Conventional.Run(args[1]),
    "span" => TextVariants.Run(args[1], TextStage.Span),
    "fixed" => TextVariants.Run(args[1], TextStage.FixedPoint),
    "ref" => TextVariants.Run(args[1], TextStage.RefUpdate),
    "runtime" => TextVariants.Run(args[1], TextStage.Runtime),
    "b" => Buffered.Run(args[1], workers, 1024 * 1024),
    _ => throw new ArgumentException("Invalid implementation.")
};
Console.Write(output);
Console.Out.Flush();

double elapsed = start.Elapsed.TotalSeconds;
long allocationBytes = GC.GetTotalAllocatedBytes(precise: true) - allocated;
int[] collections = Enumerable.Range(0, 3).Select(i => GC.CollectionCount(i) - before[i]).ToArray();
process.Refresh();
using var metadata = new MemoryStream();
using (var writer = new Utf8JsonWriter(metadata))
{
    writer.WriteStartObject();
    writer.WriteString("identity", RuntimeIdentity());
    writer.WriteString("architecture", RuntimeInformation.ProcessArchitecture.ToString());
    writer.WriteString("variant", args[0]);
    if (appliedAffinity is not null)
        writer.WriteString("appliedAffinity", appliedAffinity);
    writer.WriteNumber("rows", rows);
    writer.WriteNumber("stations", stationCount);
    writer.WriteNumber("workers", workers);
    writer.WriteNumber("workSeconds", elapsed);
    writer.WriteNumber("allocatedBytes", allocationBytes);
    writer.WriteNumber("peakWorkingSetBytes", process.PeakWorkingSet64);
    writer.WriteNumber("cpuSeconds", process.TotalProcessorTime.TotalSeconds);
    writer.WriteStartArray("gcCollections");
    foreach (int count in collections)
        writer.WriteNumberValue(count);
    writer.WriteEndArray();
    writer.WriteEndObject();
}
Console.Error.WriteLine(Encoding.UTF8.GetString(metadata.GetBuffer(), 0, (int)metadata.Length));

static string RuntimeIdentity() => $"{Environment.Version}|{(RuntimeFeature.IsDynamicCodeSupported ? "JIT" : "Native AOT")}";
