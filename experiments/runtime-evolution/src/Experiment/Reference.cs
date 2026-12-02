using System.Globalization;
using System.Text;

internal static class Reference
{
    private sealed class Values
    {
        public decimal Minimum = decimal.MaxValue;
        public decimal Maximum = decimal.MinValue;
        public decimal Total;
        public long Count;
    }

    public static (string Output, long Rows, int Stations) Run(string path)
    {
        var records = new SortedDictionary<string, Values>(StringComparer.Ordinal);
        using var reader = new StreamReader(path, new UTF8Encoding(false, true), false, 128 * 1024);
        long row = 0;
        while (reader.ReadLine() is { } text)
        {
            row++;
            int delimiter = text.IndexOf(';');
            if (delimiter < 1 || Encoding.UTF8.GetByteCount(text.AsSpan(0, delimiter)) > 100 ||
                !TryReadDecimal(text.AsSpan(delimiter + 1), out decimal temperature))
                throw new InvalidDataException($"Invalid reference measurement at row {row}.");

            string name = text[..delimiter];
            if (!records.TryGetValue(name, out Values? values))
            {
                values = new Values();
                records.Add(name, values);
            }
            values.Minimum = Math.Min(values.Minimum, temperature);
            values.Maximum = Math.Max(values.Maximum, temperature);
            values.Total += temperature;
            values.Count++;
        }

        string formatted = string.Join(", ", records.Select(entry =>
        {
            var values = entry.Value;
            // Multiplying the exact total first also keeps the division error away from exact ties.
            decimal roundedMean = decimal.Floor(values.Total * 10m / values.Count + 0.5m) / 10m;
            return FormattableString.Invariant(
                $"{entry.Key}={Zero(values.Minimum):0.0}/{Zero(roundedMean):0.0}/{Zero(values.Maximum):0.0}");
        }));
        return ($"{{{formatted}}}\n", row, records.Count);
    }

    private static decimal Zero(decimal value) => value == 0 ? 0m : value;

    private static bool TryReadDecimal(ReadOnlySpan<char> text, out decimal temperature)
    {
        temperature = 0;
        if (text.IsEmpty)
            return false;
        int integral = text[0] == '-' ? 1 : 0;
        int dot = text.IndexOf('.');
        if (dot - integral is < 1 or > 2 || dot != text.Length - 2)
            return false;
        for (int index = integral; index < text.Length; index++)
            if (index != dot && text[index] is < '0' or > '9')
                return false;
        return decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out temperature);
    }
}
