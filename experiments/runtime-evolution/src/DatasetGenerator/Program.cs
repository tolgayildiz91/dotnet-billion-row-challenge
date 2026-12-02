using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

if (args.Length is < 2 or > 4 || !long.TryParse(args[1], out long rows) || rows <= 0 ||
    (args.Length >= 3 && !ulong.TryParse(args[2], out _)) ||
    (args.Length == 4 && !long.TryParse(args[3], out _)))
{
    Console.Error.WriteLine("Usage: DatasetGenerator OUTPUT ROWS [SEED=20261201] [RESERVE_BYTES=2147483648]");
    return 2;
}

string destination = Path.GetFullPath(args[0]);
ulong seed = args.Length >= 3 ? ulong.Parse(args[2], CultureInfo.InvariantCulture) : 20261201;
long reserve = args.Length == 4 ? long.Parse(args[3], CultureInfo.InvariantCulture) : 2L << 30;
if (reserve < 0 || reserve > long.MaxValue - (16L << 20))
    throw new ArgumentOutOfRangeException(nameof(reserve));
if (File.Exists(destination) || File.Exists(destination + ".json"))
    throw new IOException("The destination already exists.");

var drive = new DriveInfo(Path.GetPathRoot(destination)!);
if (drive.AvailableFreeSpace < reserve)
    throw new IOException("Insufficient disk reserve before generation.");
const int stationCount = 512;
const int temperatures = 16;
var templates = new byte[stationCount * temperatures][];
for (int station = 0; station < stationCount; station++)
{
    string prefix = station % 32 == 0 ? "Météo" : station % 29 == 0 ? "地點" : "Site";
    string name = FormattableString.Invariant($"{prefix}{station:D3}");
    int center = (station * 709 % 660) - 280;
    for (int offset = 0; offset < temperatures; offset++)
    {
        int tenth = center + offset - 8;
        string temperature = ((decimal)tenth / 10m).ToString("0.0", CultureInfo.InvariantCulture);
        templates[station * temperatures + offset] = Encoding.UTF8.GetBytes($"{name};{temperature}\n");
    }
}

string partial = destination + ".partial";
string metadata = destination + ".json";
if (File.Exists(partial) || File.Exists(metadata + ".partial"))
    throw new IOException("A partial dataset exists. Inspect it before retrying.");
try
{
    byte[] buffer = new byte[8 * 1024 * 1024];
    bool[] distinct = new bool[stationCount];
    int position = 0;
    long bytes = 0;
    ulong state = seed;
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None,
               64 * 1024, FileOptions.SequentialScan))
    {
        for (long row = 0; row < rows; row++)
        {
            ulong random = Next(ref state);
            int station = (int)(random & (stationCount - 1));
            int offset = (int)((random >> 21) & (temperatures - 1));
            distinct[station] = true;
            byte[] record = templates[station * temperatures + offset];
            if (position + record.Length > buffer.Length)
                Flush(file);
            record.CopyTo(buffer.AsSpan(position));
            position += record.Length;
        }
        if (position > 0)
            Flush(file);
        file.Flush(flushToDisk: true);
    }
    string sha256 = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    var manifest = new
    {
        generator = "synthetic-stations-v2-splitmix64", seed, rows, bytes,
        uniqueStations = distinct.Count(seen => seen), encoding = "UTF-8 without BOM",
        lineEnding = "LF", sha256
    };
    File.WriteAllText(metadata + ".partial", JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }) + "\n");
    File.Move(partial, destination);
    File.Move(metadata + ".partial", metadata);
    Console.WriteLine(JsonSerializer.Serialize(manifest));

    void Flush(FileStream file)
    {
        if (drive.AvailableFreeSpace < reserve + 2L * buffer.Length)
            throw new IOException($"Disk reserve would be breached after {bytes} logical bytes.");
        file.Write(buffer, 0, position);
        hash.AppendData(buffer, 0, position);
        bytes += position;
        position = 0;
    }
}
catch
{
    if (File.Exists(partial))
        File.Delete(partial);
    if (File.Exists(metadata + ".partial"))
        File.Delete(metadata + ".partial");
    throw;
}
return 0;

static ulong Next(ref ulong state)
{
    unchecked
    {
        ulong x = state += 0x9E3779B97F4A7C15UL;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
        return x ^ (x >> 31);
    }
}
