using System.Buffers;
using System.Text;

internal static class Buffered
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private const int MaxLineBytes = 107;

    public static (string Output, long Rows, int Stations) Run(string path, int workers, int bufferBytes)
    {
        long size = new FileInfo(path).Length;
        var partitions = new (ByteStations Stations, long Rows)[workers];
        if (workers == 1)
            partitions[0] = ReadPartition(path, 0, size, bufferBytes);
        else
            Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, index =>
            {
                long start = size / workers * index;
                long end = index == workers - 1 ? size : size / workers * (index + 1);
                partitions[index] = ReadPartition(path, start, end, bufferBytes);
            });

        var merged = new Dictionary<string, Summary>(StringComparer.Ordinal);
        long rows = 0;
        foreach (var partition in partitions)
        {
            rows = checked(rows + partition.Rows);
            foreach (var entry in partition.Stations.Entries)
            {
                merged.TryGetValue(entry.Name, out Summary existing);
                existing.Merge(entry.Value);
                merged[entry.Name] = existing;
            }
        }
        return (Canonical.Format(merged), rows, merged.Count);
    }

    private static (ByteStations Stations, long Rows) ReadPartition(string path, long start, long end, int bufferBytes)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
        start = Align(input, start);
        end = Align(input, end);
        input.Position = start;
        long remaining = end - start;
        long rows = 0;
        var stations = new ByteStations();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(bufferBytes + MaxLineBytes);
        try
        {
            int carry = 0;
            while (remaining > 0)
            {
                int read = input.Read(buffer, carry, (int)Math.Min(remaining, bufferBytes));
                if (read == 0)
                    throw new EndOfStreamException("Input changed during the partition read.");
                remaining -= read;
                ReadOnlySpan<byte> data = buffer.AsSpan(0, carry + read);
                int newline;
                while ((newline = data.IndexOf((byte)'\n')) >= 0)
                {
                    AddLine(data[..newline], stations);
                    rows++;
                    data = data[(newline + 1)..];
                }
                carry = data.Length;
                if (carry > MaxLineBytes)
                    throw new InvalidDataException("Measurement exceeds maximum length.");
                data.CopyTo(buffer);
            }
            if (carry != 0)
            {
                AddLine(buffer.AsSpan(0, carry), stations);
                rows++;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        return (stations, rows);
    }

    private static long Align(FileStream input, long offset)
    {
        if (offset == 0 || offset == input.Length)
            return offset;
        input.Position = offset - 1;
        for (int i = 0; i <= MaxLineBytes; i++)
        {
            int next = input.ReadByte();
            if (next == '\n' || next == -1)
                return input.Position;
        }
        throw new InvalidDataException("Could not find a row boundary within maximum length.");
    }

    private static void AddLine(ReadOnlySpan<byte> line, ByteStations stations)
    {
        if (!line.IsEmpty && line[^1] == '\r')
            line = line[..^1];
        int separator = line.IndexOf((byte)';');
        if (separator is < 1 or > 100)
            throw new InvalidDataException("Invalid station name.");
        ReadOnlySpan<byte> temperature = line[(separator + 1)..];
        if (temperature.IsEmpty)
            throw new InvalidDataException("Missing temperature.");
        bool negative = temperature[0] == '-';
        if (negative)
            temperature = temperature[1..];
        if (temperature.Length is < 3 or > 4 || temperature[^2] != '.')
            throw new InvalidDataException("Invalid temperature format.");
        int integral = Digit(temperature[0]);
        if (temperature.Length == 4)
            integral = integral * 10 + Digit(temperature[1]);
        int tenth = integral * 10 + Digit(temperature[^1]);
        stations.Add(line[..separator], negative ? -tenth : tenth);
    }

    private static int Digit(byte character)
    {
        int digit = character - '0';
        if ((uint)digit > 9)
            throw new InvalidDataException("Invalid temperature digit.");
        return digit;
    }

    private sealed class ByteStations
    {
        internal sealed class Entry
        {
            public readonly byte[] Key;
            public readonly string Name;
            public readonly uint Hash;
            public Summary Value;

            public Entry(ReadOnlySpan<byte> key, uint hash)
            {
                Key = key.ToArray();
                Name = Utf8.GetString(Key);
                Hash = hash;
            }
        }

        private Entry?[] slots = new Entry?[256];
        private int count;
        public IEnumerable<Entry> Entries => slots.OfType<Entry>();

        public void Add(ReadOnlySpan<byte> key, int value)
        {
            uint hash = 2166136261;
            foreach (byte b in key)
                hash = unchecked((hash ^ b) * 16777619);
            int index = Find(slots, hash, key);
            if (slots[index] is { } entry)
            {
                entry.Value.Add(value);
                return;
            }
            if (count >= slots.Length * 3 / 4)
            {
                var bigger = new Entry?[slots.Length * 2];
                foreach (Entry existing in Entries)
                    bigger[Find(bigger, existing.Hash, existing.Key)] = existing;
                slots = bigger;
                index = Find(slots, hash, key);
            }
            var created = new Entry(key, hash);
            created.Value.Add(value);
            slots[index] = created;
            count++;
        }

        private static int Find(Entry?[] table, uint hash, ReadOnlySpan<byte> key)
        {
            int mask = table.Length - 1;
            int index = (int)(hash & (uint)mask);
            while (table[index] is { } entry && (entry.Hash != hash || !key.SequenceEqual(entry.Key)))
                index = (index + 1) & mask;
            return index;
        }
    }
}
