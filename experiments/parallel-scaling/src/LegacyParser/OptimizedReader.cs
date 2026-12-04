using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;

internal static class OptimizedReader
{
    private const int MaxLineBytes = 107;
    private const int MapWindowBytes = 64 * 1024 * 1024;

    private enum ScanMode { Bcl, ScalarMask, Vector256, Vector512 }
    private enum PackedProbe : byte { Standard, TagFirst, TagHit }

    private readonly record struct Options(ScanMode Scan, bool Branched, bool Fnv, bool Mapped, bool StringLookup, bool Suffix, bool Packed)
    {
        public bool FusedSuffix { get; init; } = false;
        public PackedProbe Probe { get; init; } = PackedProbe.Standard;

        public static Options For(string mode) => mode switch
        {
            "opt" => default,
            "opt-scalar" => new() { Scan = ScanMode.ScalarMask },
            "opt-v256" => new() { Scan = ScanMode.Vector256 },
            "opt-v512" => new() { Scan = ScanMode.Vector512 },
            "opt-fnv" => new() { Fnv = true },
            "opt-branched" => new() { Branched = true },
            "opt-mmap" => new() { Mapped = true },
            "opt-string" => new() { StringLookup = true },
            "opt-suffix" => new() { Suffix = true },
            "opt-suffix-v512" => new() { Suffix = true, Scan = ScanMode.Vector512 },
            "opt-suffix-v256" => new() { Suffix = true, Scan = ScanMode.Vector256 },
            "opt-packed" => new() { Packed = true },
            "opt-packed-suffix-v256" => new() { Suffix = true, Scan = ScanMode.Vector256, Packed = true },
            "opt-packed-suffix-v512" => new() { Suffix = true, Scan = ScanMode.Vector512, Packed = true },
            "opt-packed-suffix-bcl" => new() { Suffix = true, Packed = true },
            "opt-packed-fused-v512" => new() { Suffix = true, Scan = ScanMode.Vector512, Packed = true, FusedSuffix = true },
            "opt-packed-tag-first-v512" => new() { Suffix = true, Scan = ScanMode.Vector512, Packed = true, Probe = PackedProbe.TagFirst },
            "opt-packed-fused-tag-first-v512" => new() { Suffix = true, Scan = ScanMode.Vector512, Packed = true, FusedSuffix = true, Probe = PackedProbe.TagFirst },
            "opt-packed-tag-hit-v512" => new() { Suffix = true, Scan = ScanMode.Vector512, Packed = true, Probe = PackedProbe.TagHit },
            "opt-packed-branched-v512" => new() { Suffix = true, Scan = ScanMode.Vector512, Packed = true, Branched = true },
            "opt-packed-mmap-v512" => new() { Suffix = true, Scan = ScanMode.Vector512, Packed = true, Mapped = true },
            _ => throw new ArgumentException("Unknown Phase IV mode.", nameof(mode))
        };
    }

    public static (string Output, long Rows, int Stations) Run(string path, int partitions, int maxWorkers,
        int bufferBytes, string mode, PartitionDiagnostics? diagnostics)
    {
        const string dedicatedSuffix = "-dedicated";
        bool dedicated = mode.EndsWith(dedicatedSuffix, StringComparison.Ordinal);
        var options = Options.For(dedicated ? mode[..^dedicatedSuffix.Length] : mode);
        long size = new FileInfo(path).Length;
        var parts = new (StationTable Stations, long Rows)[partitions];
        void Read(int index)
        {
            var sample = diagnostics?.Begin();
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
            long start = Align(input, size / partitions * index);
            long end = Align(input, index + 1 == partitions ? size : size / partitions * (index + 1));
            var stations = new StationTable(options.StringLookup, options.Packed, options.Probe);
            long rows = options.Mapped
                ? ReadMapped(input, start, end, options, stations)
                : ReadBuffered(input, start, end, bufferBytes, options, stations);
            parts[index] = (stations, rows);
            if (sample is { } active)
                diagnostics!.End(index, active, rows, end - start);
        }

        if (partitions == 1)
            Read(0);
        else if (dedicated)
            ReadDedicated(partitions, maxWorkers, Read);
        else
            Parallel.For(0, partitions, new ParallelOptions { MaxDegreeOfParallelism = maxWorkers }, Read);

        long mergeStart = diagnostics is null ? 0 : Stopwatch.GetTimestamp();
        var merged = new Dictionary<string, Summary>(StringComparer.Ordinal);
        long totalRows = 0;
        foreach (var part in parts)
        {
            totalRows = checked(totalRows + part.Rows);
            part.Stations.MergeInto(merged);
        }
        if (diagnostics is not null)
            diagnostics.MergeSeconds = (Stopwatch.GetTimestamp() - mergeStart) / (double)Stopwatch.Frequency;
        return (Canonical.Format(merged), totalRows, merged.Count);
    }

    private static void ReadDedicated(int partitions, int workers, Action<int> read)
    {
        var threads = new Thread[workers];
        var failures = new Exception?[workers];
        for (int i = 0; i < workers; i++)
        {
            int worker = i;
            threads[i] = new Thread(() =>
            {
                try
                {
                    for (int partition = worker; partition < partitions; partition += workers)
                        read(partition);
                }
                catch (Exception exception)
                {
                    failures[worker] = exception;
                }
            });
        }
        int started = 0;
        try
        {
            foreach (Thread thread in threads)
            {
                thread.Start();
                started++;
            }
        }
        finally
        {
            for (int i = 0; i < started; i++)
                threads[i].Join();
        }
        if (failures.Any(failure => failure is not null))
            throw new AggregateException(failures.OfType<Exception>());
    }

    private static long ReadBuffered(FileStream input, long start, long end, int bufferBytes, Options options, StationTable stations)
    {
        input.Position = start;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(bufferBytes + MaxLineBytes);
        try
        {
            long rows = 0;
            int carry = 0;
            while (start < end)
            {
                int read = input.Read(buffer, carry, (int)Math.Min(end - start, bufferBytes));
                if (read == 0)
                    throw new EndOfStreamException("Input changed during the partition read.");
                start += read;
                ReadOnlySpan<byte> data = buffer.AsSpan(0, carry + read);
                int consumed = Process(data, options, stations, ref rows);
                ReadOnlySpan<byte> rest = data[consumed..];
                carry = rest.Length;
                if (carry > MaxLineBytes)
                    throw new InvalidDataException("Measurement exceeds maximum length.");
                rest.CopyTo(buffer);
            }
            if (carry > 0)
            {
                AddLine(buffer.AsSpan(0, carry), options, stations);
                rows++;
            }
            return rows;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static unsafe long ReadMapped(FileStream input, long start, long end, Options options, StationTable stations)
    {
        if (start == end)
            return 0;
        using var map = MemoryMappedFile.CreateFromFile(input, null, 0, MemoryMappedFileAccess.Read,
            HandleInheritability.None, leaveOpen: true);
        long rows = 0;
        while (start < end)
        {
            int length = (int)Math.Min(end - start, MapWindowBytes);
            using var view = map.CreateViewAccessor(start, length, MemoryMappedFileAccess.Read);
            byte* pointer = null;
            var handle = view.SafeMemoryMappedViewHandle;
            handle.AcquirePointer(ref pointer);
            try
            {
                var data = new ReadOnlySpan<byte>(pointer + view.PointerOffset, length);
                int consumed = Process(data, options, stations, ref rows);
                if (start + length == end)
                {
                    if (consumed != length)
                    {
                        AddLine(data[consumed..], options, stations);
                        rows++;
                    }
                    break;
                }
                if (consumed == 0 || length - consumed > MaxLineBytes)
                    throw new InvalidDataException("Could not find a row boundary within maximum length.");
                start += consumed;
            }
            finally
            {
                handle.ReleasePointer();
            }
        }
        return rows;
    }

    private static long Align(FileStream input, long offset)
    {
        if (offset == 0 || offset == input.Length)
            return offset;
        input.Position = offset - 1;
        for (int i = 0; i <= MaxLineBytes; i++)
        {
            int next = input.ReadByte();
            if (next is '\n' or -1)
                return input.Position;
        }
        throw new InvalidDataException("Could not find a row boundary within maximum length.");
    }

    private static int Process(ReadOnlySpan<byte> data, Options options, StationTable stations, ref long rows)
    {
        int lineStart = 0;
        if (options.Scan != ScanMode.Bcl)
        {
            int width = options.Scan == ScanMode.Vector256 ? 32 : 64;
            int offset = 0;
            for (; data.Length - offset >= width; offset += width)
            {
                ReadOnlySpan<byte> block = data.Slice(offset, width);
                ulong mask = options.Scan switch
                {
                    ScanMode.Vector256 => DelimiterExperiments.NewlineMask32(block),
                    ScanMode.Vector512 => DelimiterExperiments.NewlineMask64(block),
                    _ => DelimiterExperiments.NewlineMaskScalar(block, width),
                };
                while (mask != 0)
                {
                    int newline = offset + BitOperations.TrailingZeroCount(mask);
                    AddLine(data[lineStart..newline], options, stations);
                    rows++;
                    lineStart = newline + 1;
                    mask &= mask - 1;
                }
            }
            // No newline before offset remains unconsumed. Preserve the preceding partial record.
            ConsumeTail(data, offset, ref lineStart, options, stations, ref rows);
        }
        else
            ConsumeTail(data, 0, ref lineStart, options, stations, ref rows);
        return lineStart;
    }

    private static void ConsumeTail(ReadOnlySpan<byte> data, int offset, ref int lineStart,
        Options options, StationTable stations, ref long rows)
    {
        int distance;
        while ((distance = data[offset..].IndexOf((byte)'\n')) >= 0)
        {
            int newline = offset + distance;
            AddLine(data[lineStart..newline], options, stations);
            rows++;
            lineStart = offset = newline + 1;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddLine(ReadOnlySpan<byte> line, Options options, StationTable stations)
    {
        if (!line.IsEmpty && line[^1] == '\r')
            line = line[..^1];
        if (options.FusedSuffix && line.Length >= sizeof(ulong))
        {
            if (!FusedSuffixParser.TryParse(line, out int keyLength, out int tenths))
                throw new InvalidDataException("Invalid station name or temperature.");
            stations.Add(line, keyLength, tenths, options.Fnv);
            return;
        }
        int separator = options.Suffix ? FindSuffixSeparator(line) : line.IndexOf((byte)';');
        if (separator is < 1 or > 100)
            throw new InvalidDataException("Invalid station name.");
        ReadOnlySpan<byte> temperature = line[(separator + 1)..];
        bool ok = options.Branched
            ? DelimiterExperiments.TryParseTemperatureScalar(temperature, out int tenth)
            : DelimiterExperiments.TryParseTemperatureSwar(temperature, out tenth);
        if (!ok)
            throw new InvalidDataException("Invalid temperature.");
        stations.Add(line, separator, tenth, options.Fnv);
    }

    // Every valid temperature occupies 3–5 bytes. First-seen keys are validated independently.
    private static int FindSuffixSeparator(ReadOnlySpan<byte> line)
    {
        if (line.Length >= 5 && line[^4] == ';')
            return line.Length - 4;
        if (line.Length >= 6 && line[^5] == ';')
            return line.Length - 5;
        if (line.Length >= 7 && line[^6] == ';')
            return line.Length - 6;
        return -1;
    }

    private sealed class StationTable
    {
        private static readonly UTF8Encoding Utf8 = new(false, true);
        private byte[]?[] keys = new byte[256][];
        private uint[] hashes = new uint[256];
        private Summary[] values = new Summary[256];
        private ulong[]? packedKeys;
        private int count;
        private readonly Dictionary<string, Summary>? dictionary;
        private readonly PackedProbe packedProbe;

        public StationTable(bool stringLookup, bool packed, PackedProbe packedProbe)
        {
            this.packedProbe = packedProbe;
            if (stringLookup)
                dictionary = new(StringComparer.Ordinal);
            if (packed)
                packedKeys = new ulong[keys.Length];
        }

        public void Add(ReadOnlySpan<byte> line, int keyLength, int value, bool fnv)
        {
            ReadOnlySpan<byte> key = line[..keyLength];
            if (dictionary is not null)
            {
                string name = Utf8.GetString(key);
                ref Summary summary = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(dictionary, name, out bool found);
                if (!found)
                    ValidateNameDelimiter(key);
                summary.Add(value);
                return;
            }
            ulong tag = 0;
            uint hash;
            int index;
            if (packedKeys is not null && PackedStationKey.TryPack(line, keyLength, out tag, out hash))
            {
                if (packedProbe == PackedProbe.TagHit)
                {
                    int slot = FindPackedHitOrVacancy(tag, hash, keys, packedKeys);
                    if (slot >= 0)
                    {
                        values[slot].Add(value);
                        return;
                    }
                    index = ~slot;
                }
                else
                {
                    index = packedProbe == PackedProbe.TagFirst ? FindPackedTagFirst(tag, hash, keys, packedKeys)
                        : FindPacked(tag, hash, keys, packedKeys);
                }
            }
            else
            {
                hash = fnv ? HashFnv(key) : HashWords(key);
                index = Find(key, hash, keys, hashes);
            }
            if (keys[index] is null)
            {
                // Suffix scanning can skip an earlier delimiter. Reject it before admitting a new key.
                ValidateNameDelimiter(key);
                _ = Utf8.GetCharCount(key);
                if (count >= keys.Length * 3 / 4)
                {
                    Grow();
                    index = tag == 0 ? Find(key, hash, keys, hashes) : FindPacked(tag, hash, keys, packedKeys!);
                }
                hashes[index] = hash;
                keys[index] = key.ToArray();
                if (tag != 0)
                    packedKeys![index] = tag;
                count++;
            }
            values[index].Add(value);
        }

        private static void ValidateNameDelimiter(ReadOnlySpan<byte> key)
        {
            if (key.IndexOfAny((byte)';', (byte)'\r', (byte)'\n') >= 0)
                throw new InvalidDataException("Invalid station delimiter.");
        }

        private void Grow()
        {
            int capacity = checked(keys.Length * 2);
            var newKeys = new byte[]?[capacity];
            var newHashes = new uint[capacity];
            var newValues = new Summary[capacity];
            ulong[]? newPacked = packedKeys is null ? null : new ulong[capacity];
            for (int i = 0; i < keys.Length; i++)
            {
                if (keys[i] is not { } key)
                    continue;
                uint hash = hashes[i];
                ulong tag = packedKeys is null ? 0 : packedKeys[i];
                int position = tag == 0 ? Find(key, hash, newKeys, newHashes) : FindPacked(tag, hash, newKeys, newPacked!);
                newKeys[position] = key;
                newHashes[position] = hash;
                newValues[position] = values[i];
                if (tag != 0)
                    newPacked![position] = tag;
            }
            keys = newKeys;
            hashes = newHashes;
            values = newValues;
            packedKeys = newPacked;
        }

        private static int Find(ReadOnlySpan<byte> key, uint hash, byte[]?[] slots, uint[] codes)
        {
            int mask = slots.Length - 1;
            int index = (int)(hash & (uint)mask);
            while (slots[index] is { } stored && (codes[index] != hash || !key.SequenceEqual(stored)))
                index = (index + 1) & mask;
            return index;
        }

        private static int FindPacked(ulong tag, uint hash, byte[]?[] slots, ulong[] packed)
        {
            int mask = slots.Length - 1;
            int index = (int)(hash & (uint)mask);
            while (slots[index] is not null && packed[index] != tag)
                index = (index + 1) & mask;
            return index;
        }

        private static int FindPackedTagFirst(ulong tag, uint hash, byte[]?[] slots, ulong[] packed)
        {
            int mask = packed.Length - 1;
            int index = (int)(hash & (uint)mask);
            while (packed[index] != tag && slots[index] is not null)
                index = (index + 1) & mask;
            return index;
        }

        // A nonzero packed tag identifies an existing short key. Vacant slots return the complemented index.
        private static int FindPackedHitOrVacancy(ulong tag, uint hash, byte[]?[] slots, ulong[] packed)
        {
            int mask = packed.Length - 1;
            int index = (int)(hash & (uint)mask);
            while (packed[index] != tag)
            {
                if (slots[index] is null)
                    return ~index;
                index = (index + 1) & mask;
            }
            return index;
        }

        public void MergeInto(Dictionary<string, Summary> merged)
        {
            if (dictionary is not null)
            {
                foreach (var pair in dictionary)
                    Merge(merged, pair.Key, pair.Value);
                return;
            }
            for (int i = 0; i < keys.Length; i++)
                if (keys[i] is { } key)
                    Merge(merged, Utf8.GetString(key), values[i]);
        }

        private static void Merge(Dictionary<string, Summary> merged, string name, Summary value)
        {
            ref Summary entry = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(merged, name, out _);
            entry.Merge(value);
        }

        private static uint HashFnv(ReadOnlySpan<byte> key)
        {
            uint hash = 2166136261;
            foreach (byte value in key)
                hash = unchecked((hash ^ value) * 16777619);
            return hash;
        }

        private static uint HashWords(ReadOnlySpan<byte> key)
        {
            unchecked
            {
                const ulong prime = 0x9E3779B185EBCA87UL;
                ulong hash = (uint)key.Length * prime;
                while (key.Length >= 8)
                {
                    hash = BitOperations.RotateLeft(hash ^ BinaryPrimitives.ReadUInt64LittleEndian(key), 27) * prime;
                    key = key[8..];
                }
                if (key.Length >= 4)
                {
                    hash = (hash ^ BinaryPrimitives.ReadUInt32LittleEndian(key)) * prime;
                    key = key[4..];
                }
                if (key.Length >= 2)
                {
                    hash = (hash ^ BinaryPrimitives.ReadUInt16LittleEndian(key)) * prime;
                    key = key[2..];
                }
                if (!key.IsEmpty)
                    hash = (hash ^ key[0]) * prime;
                hash ^= hash >> 33;
                hash *= 0xC2B2AE3D27D4EB4FUL;
                return (uint)(hash ^ (hash >> 32));
            }
        }
    }
}

internal sealed class PartitionDiagnostics
{
    private int active;
    private int peak;
    private readonly long origin = Stopwatch.GetTimestamp();

    public PartitionDiagnostics(int partitions) => Partitions = new PartitionSample[partitions];
    public int PeakActiveCallbacks => peak;
    public double MergeSeconds { get; set; }
    public PartitionSample[] Partitions { get; }

    internal (long Start, int Thread) Begin()
    {
        int current = Interlocked.Increment(ref active);
        int observed = Volatile.Read(ref peak);
        while (current > observed)
        {
            int old = Interlocked.CompareExchange(ref peak, current, observed);
            if (old == observed)
                break;
            observed = old;
        }
        return (Stopwatch.GetTimestamp(), Environment.CurrentManagedThreadId);
    }

    internal void End(int index, (long Start, int Thread) sample, long rows, long bytes)
    {
        long end = Stopwatch.GetTimestamp();
        Interlocked.Decrement(ref active);
        Partitions[index] = new((sample.Start - origin) / (double)Stopwatch.Frequency,
            (end - origin) / (double)Stopwatch.Frequency, sample.Thread, rows, bytes);
    }

    public sealed record PartitionSample(double StartSeconds, double EndSeconds, int ManagedThread, long Rows, long Bytes);
}
