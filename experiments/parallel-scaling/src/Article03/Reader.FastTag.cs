using System.Numerics;
using System.Runtime.CompilerServices;

internal static partial class Reader
{
    private static int ProcessFastTag(ReadOnlySpan<byte> data, StationTable stations, ref long rows)
    {
        const int width = 64;
        int count = 0;
        int lineStart = 0;
        int offset = 0;
        for (; data.Length - offset >= width; offset += width)
        {
            ulong mask = DelimiterExperiments.NewlineMask64(data.Slice(offset, width));
            while (mask != 0)
            {
                int newline = offset + BitOperations.TrailingZeroCount(mask);
                AddFastLine(data[lineStart..newline], stations);
                count++;
                lineStart = newline + 1;
                mask &= mask - 1;
            }
        }

        int distance;
        while ((distance = data[offset..].IndexOf((byte)'\n')) >= 0)
        {
            int newline = offset + distance;
            AddFastLine(data[lineStart..newline], stations);
            count++;
            lineStart = offset = newline + 1;
        }
        rows += count;
        return lineStart;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddFastLine(ReadOnlySpan<byte> line, StationTable stations)
    {
        if (!line.IsEmpty && line[^1] == '\r')
            line = line[..^1];
        int separator = FindSuffixSeparator(line);
        if (separator is < 1 or > 100)
            throw new InvalidDataException("Invalid station name.");
        if (!DelimiterExperiments.TryParseTemperatureSwar(line[(separator + 1)..], out int tenths))
            throw new InvalidDataException("Invalid temperature.");
        stations.AddFastTag(line, separator, tenths);
    }

    private sealed partial class StationTable
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddFastTag(ReadOnlySpan<byte> line, int keyLength, int value)
        {
            if (PackedStationKey.TryPack(line, keyLength, out ulong tag, out uint hash))
            {
                ulong[] packed = packedKeys!;
                int index = (int)(hash & (uint)(packed.Length - 1));
                if (packed[index] == tag)
                {
                    values[index].Add(value);
                    return;
                }
            }

            // Collisions, first insertions and long keys share the canonical fallback.
            Add(line, keyLength, value, false);
        }
    }
}
