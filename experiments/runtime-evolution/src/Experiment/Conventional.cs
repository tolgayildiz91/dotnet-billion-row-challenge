using System.Globalization;
using System.Text;

internal static class Conventional
{
    public static (string Output, long Rows, int Stations) Run(string path)
    {
        var stations = new Dictionary<string, Summary>(StringComparer.Ordinal);
        using var reader = new StreamReader(path, new UTF8Encoding(false, true), false, 64 * 1024);
        string? line;
        long rows = 0;
        while ((line = reader.ReadLine()) != null)
        {
            string[] fields = line.Split(';');
            if (fields.Length != 2 || fields[0].Length == 0 || Encoding.UTF8.GetByteCount(fields[0]) > 100 ||
                !TryTemperature(fields[1], out double temp))
                throw new InvalidDataException($"Invalid measurement at row {rows + 1}.");

            int temperature = (int)Math.Round(temp * 10.0);
            stations.TryGetValue(fields[0], out Summary summary);
            summary.Add(temperature);
            stations[fields[0]] = summary;
            rows++;
        }
        return (Canonical.Format(stations), rows, stations.Count);
    }

    private static bool TryTemperature(string text, out double value)
    {
        value = 0;
        int first = text.StartsWith('-') ? 1 : 0;
        int digits = text.Length - first;
        return digits is 3 or 4 && text[^2] == '.' &&
            text[first] is >= '0' and <= '9' && text[^1] is >= '0' and <= '9' &&
            (digits != 4 || text[first + 1] is >= '0' and <= '9') &&
            double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out value);
    }
}
