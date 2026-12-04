using System.Globalization;
using System.Text;

internal struct Summary
{
    public int Min;
    public int Max;
    public long Sum;
    public long Count;

    public void Add(int value)
    {
        Min = Count == 0 ? value : Math.Min(Min, value);
        Max = Count == 0 ? value : Math.Max(Max, value);
        Sum = checked(Sum + value);
        Count = checked(Count + 1);
    }

    public void Merge(Summary other)
    {
        Min = Count == 0 ? other.Min : Math.Min(Min, other.Min);
        Max = Count == 0 ? other.Max : Math.Max(Max, other.Max);
        Sum = checked(Sum + other.Sum);
        Count = checked(Count + other.Count);
    }

    public long MeanTenths()
    {
        long quotient = Math.DivRem(Sum, Count, out long remainder);
        if (remainder < 0)
        {
            quotient--;
            remainder += Count;
        }
        return quotient + (remainder >= Count - remainder ? 1 : 0);
    }
}

internal static class Canonical
{
    public static string Format(Dictionary<string, Summary> stations)
    {
        var result = new StringBuilder("{");
        bool first = true;
        foreach (var pair in stations.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (!first)
                result.Append(", ");
            first = false;
            Summary value = pair.Value;
            result.Append(pair.Key).Append('=').Append(FormatTenths(value.Min))
                .Append('/').Append(FormatTenths(value.MeanTenths()))
                .Append('/').Append(FormatTenths(value.Max));
        }
        return result.Append("}\n").ToString();
    }

    private static string FormatTenths(long value) =>
        (value / 10m).ToString("0.0", CultureInfo.InvariantCulture);
}
