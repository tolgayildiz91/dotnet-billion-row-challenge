using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

internal enum TextStage
{
    Span,
    FixedPoint,
    RefUpdate,
    Runtime
}

internal static class TextVariants
{
    public static (string Output, long Rows, int Stations) Run(string path, TextStage stage)
    {
        var stations = new Dictionary<string, Summary>(StringComparer.Ordinal);
#if NET9_0_OR_GREATER
        var alternative = stations.GetAlternateLookup<ReadOnlySpan<char>>();
#endif
        using var reader = new StreamReader(path, new UTF8Encoding(false, true), false, 64 * 1024);
        long rows = 0;
        while (reader.ReadLine() is { } line)
        {
            rows++;
            ReadOnlySpan<char> record = line.AsSpan();
            int delimiter = record.IndexOf(';');
            if (delimiter < 1 || Encoding.UTF8.GetByteCount(record[..delimiter]) > 100)
                throw new InvalidDataException($"Invalid station at row {rows}.");
            ReadOnlySpan<char> station = record[..delimiter];
            ReadOnlySpan<char> temperature = record[(delimiter + 1)..];
            int first = temperature.Length > 0 && temperature[0] == '-' ? 1 : 0;
            int width = temperature.Length - first;
            if (width is not (3 or 4) || temperature[^2] != '.' ||
                !IsDigit(temperature[first]) || !IsDigit(temperature[^1]) ||
                (width == 4 && !IsDigit(temperature[first + 1])))
                throw new InvalidDataException($"Invalid temperature at row {rows}.");

            int value = stage == TextStage.Span
                ? (int)Math.Round(double.Parse(temperature, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture) * 10.0)
                : FixedPoint(temperature, first, width);
#if NET9_0_OR_GREATER
            if (stage == TextStage.Runtime)
            {
                ref Summary positioned = ref CollectionsMarshal.GetValueRefOrAddDefault(alternative, station, out _);
                positioned.Add(value);
                continue;
            }
#endif
            string name = station.ToString();
            if (stage is TextStage.RefUpdate or TextStage.Runtime)
            {
                ref Summary positioned = ref CollectionsMarshal.GetValueRefOrAddDefault(stations, name, out _);
                positioned.Add(value);
            }
            else
            {
                stations.TryGetValue(name, out Summary summary);
                summary.Add(value);
                stations[name] = summary;
            }
        }
        return (Canonical.Format(stations), rows, stations.Count);
    }

    private static bool IsDigit(char value) => (uint)(value - '0') <= 9;

    private static int FixedPoint(ReadOnlySpan<char> text, int first, int width)
    {
        int whole = text[first] - '0';
        if (width == 4)
            whole = whole * 10 + text[first + 1] - '0';
        int tenths = whole * 10 + text[^1] - '0';
        return first == 0 ? tenths : -tenths;
    }
}
