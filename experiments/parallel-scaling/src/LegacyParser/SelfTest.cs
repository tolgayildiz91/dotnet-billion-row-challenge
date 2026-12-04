using System.Globalization;
using System.Text;

internal static class SelfTest
{
    private static readonly string[] Modes =
    {
        "opt", "opt-scalar", "opt-v256", "opt-v512", "opt-fnv", "opt-branched", "opt-mmap", "opt-string",
        "opt-suffix", "opt-suffix-v256", "opt-suffix-v512",
        "opt-packed", "opt-packed-suffix-v256", "opt-packed-suffix-v512", "opt-packed-suffix-v512-dedicated",
        "opt-packed-branched-v512", "opt-packed-mmap-v512", "opt-packed-suffix-bcl",
        "opt-packed-fused-v512", "opt-packed-tag-first-v512", "opt-packed-fused-tag-first-v512", "opt-packed-tag-hit-v512"
    };
    private static readonly (int Partitions, int MaxWorkers, int Buffer)[] Shapes =
    {
        (1, 1, 128), (7, 3, 129), (32, 8, 257)
    };

    public static object Run()
    {
        int numericValid = CheckValidTemperatures();
        int numericRejected = CheckInvalidTemperatures();
        int newlineMasks = CheckNewlineMasks();
        int packedKeys = CheckPackedKeys();
        const int aggregation = 3;
        CheckAggregation();
        (int canonical, int malformed) = CheckFiles();
        return new
        {
            runtime = Environment.Version.ToString(),
            avx2 = DelimiterExperiments.Avx2Path,
            avx512bw = DelimiterExperiments.Avx512Path,
            numericValid, numericRejected, newlineMasks, packedKeys, aggregation, canonical, malformed,
            passed = numericValid + numericRejected + newlineMasks + packedKeys + aggregation + canonical + malformed
        };
    }

    private static int CheckPackedKeys()
    {
        int checks = 0;
        var seen = new HashSet<ulong>();
        for (int length = 1; length <= 7; length++)
        {
            var bytes = new byte[length + 7];
            bytes[0] = 0x61;
            var shortRecord = bytes.AsSpan(0, length);
            var longRecord = bytes.AsSpan();
            longRecord[length..].Fill(0xFF);
            Require(PackedStationKey.TryPack(shortRecord, length, out ulong shortKey, out uint shortHash),
                $"Packed short record of {length} bytes was rejected.");
            Require(PackedStationKey.TryPack(longRecord, length, out ulong longKey, out uint longHash) &&
                longKey == shortKey && longHash == shortHash && seen.Add(longKey),
                $"Packed key included temperature bytes or lost its length tag at {length} bytes.");
            checks++;
        }
        Require(!PackedStationKey.TryPack(new byte[8], 8, out _, out _) &&
            !PackedStationKey.TryPack(new byte[2], 3, out _, out _) &&
            !PackedStationKey.TryPack(new byte[2], -1, out _, out _), "Out-of-contract packed length was accepted.");
        return checks + 1;
    }

    private static int CheckValidTemperatures()
    {
        int passed = 0;
        foreach (int width in new[] { 1, 2 })
        {
            int limit = width == 1 ? 10 : 100;
            for (int integral = 0; integral < limit; integral++)
            {
                for (int fraction = 0; fraction < 10; fraction++)
                {
                    string magnitude = integral.ToString(width == 1 ? "D1" : "D2", CultureInfo.InvariantCulture)
                        + "." + fraction.ToString(CultureInfo.InvariantCulture);
                    foreach (bool negative in new[] { false, true })
                    {
                        string spelling = negative ? "-" + magnitude : magnitude;
                        int expected = (negative ? -1 : 1) * (10 * integral + fraction);
                        byte[] bytes = Encoding.ASCII.GetBytes(">" + spelling);
                        ReadOnlySpan<byte> input = bytes.AsSpan(1);
                        Require(DelimiterExperiments.TryParseTemperatureScalar(input, out int scalar) && scalar == expected,
                            $"Scalar temperature mismatch for {spelling}.");
                        Require(DelimiterExperiments.TryParseTemperatureSwar(input, out int swar) && swar == expected,
                            $"SWAR temperature mismatch for {spelling}.");
                        byte[] record = Encoding.ASCII.GetBytes("Test-Key;" + spelling);
                        Require(FusedSuffixParser.TryParse(record, out int separator, out int fused) &&
                            separator == 8 && fused == expected, $"Fused temperature mismatch for {spelling}.");
                        passed++;
                    }
                }
            }
        }
        return passed;
    }

    private static int CheckInvalidTemperatures()
    {
        string[] invalid = { "", "-", ".", "--1.2", "+1.2", "1,2", " 1.2", "1.2 ", "100.0", "-100.0", "1.24", "1.2\r", "1.", ".5" };
        foreach (string spelling in invalid)
            RejectTemperature(Encoding.ASCII.GetBytes(spelling));
        int passed = invalid.Length;

        // Every byte outside the ASCII digit range is rejected in each digit lane.
        byte[] value = Encoding.ASCII.GetBytes("-12.3");
        foreach (int index in new[] { 1, 2, 4 })
        {
            byte original = value[index];
            for (int replacement = 0; replacement < 256; replacement++)
            {
                if (replacement is >= '0' and <= '9')
                    continue;
                value[index] = (byte)replacement;
                RejectTemperature(value);
                passed++;
            }
            value[index] = original;
        }
        return passed;
    }

    private static void RejectTemperature(ReadOnlySpan<byte> input)
    {
        Require(!DelimiterExperiments.TryParseTemperatureScalar(input, out _), "Scalar accepted malformed temperature.");
        Require(!DelimiterExperiments.TryParseTemperatureSwar(input, out _), "SWAR accepted malformed temperature.");
        // Embedded delimiters are rejected when the selected station key is admitted to the table.
        if (input.IndexOf((byte)';') < 0)
        {
            byte[] record = new byte[9 + input.Length];
            Encoding.ASCII.GetBytes("Test-Key;").CopyTo(record, 0);
            input.CopyTo(record.AsSpan(9));
            Require(!FusedSuffixParser.TryParse(record, out _, out _), "Fused suffix accepted malformed temperature.");
        }
    }

    private static int CheckNewlineMasks()
    {
        var block = new byte[65];
        Span<byte> data = block.AsSpan(1);
        for (int position = 0; position < 64; position++)
        {
            data.Fill((byte)'\r');
            data[position] = (byte)'\n';
            ulong mask = 1UL << position;
            Require(DelimiterExperiments.NewlineMask64(data) == mask, $"Wrong 64-byte mask at bit {position}.");
            Require(DelimiterExperiments.NewlineMask32(data) == (uint)mask, $"Wrong 32-byte mask at bit {position}.");
            Require(DelimiterExperiments.NewlineMaskScalar(data, 64) == mask, $"Wrong scalar mask at bit {position}.");
        }
        data.Fill((byte)'\n');
        Require(DelimiterExperiments.NewlineMask64(data) == ulong.MaxValue, "All-LF 64-byte mask lost bits.");
        Require(DelimiterExperiments.NewlineMask32(data) == uint.MaxValue, "All-LF 32-byte mask lost bits.");
        data.Fill((byte)'\r');
        Require(DelimiterExperiments.NewlineMask64(data) == 0 && DelimiterExperiments.NewlineMask32(data) == 0,
            "CR was treated as LF.");
        ExpectThrows<ArgumentOutOfRangeException>(() => DelimiterExperiments.NewlineMask32(block.AsSpan(0, 31)));
        ExpectThrows<ArgumentOutOfRangeException>(() => DelimiterExperiments.NewlineMask64(block.AsSpan(0, 63)));
        return 68;
    }

    private static void CheckAggregation()
    {
        var left = new Summary { Min = 999, Max = 999, Sum = 2_997_000_000, Count = 3_000_000 };
        left.Merge(new Summary { Min = -1, Max = -1, Sum = -1, Count = 1 });
        Require(left.Sum == 2_996_999_999 && left.Count == 3_000_001 && left.Min == -1 && left.Max == 999 &&
            left.MeanTenths() == 999, "64-bit summary merge lost data.");
        ExpectThrows<OverflowException>(() =>
        {
            var sum = new Summary { Min = 1, Max = 1, Count = 1, Sum = long.MaxValue };
            sum.Add(1);
        });
        ExpectThrows<OverflowException>(() =>
        {
            var count = new Summary { Count = long.MaxValue };
            count.Add(0);
        });
    }

    private static (int Canonical, int Malformed) CheckFiles()
    {
        // The build output is inside the workspace even if the harness runs from another current directory.
        string directory = Path.Combine(AppContext.BaseDirectory, "phase4-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "input.txt");
        try
        {
            var utf8 = new UTF8Encoding(false, true);
            int canonical = CheckFixture(path, Array.Empty<byte>(), "{}\n", 0, 0);
            canonical += CheckFixture(path, utf8.GetBytes("tiny;0.0"), "{tiny=0.0/0.0/0.0}\n", 1, 1);

            string longest = new('é', 50);
            string mixed = "\uFEFFStation;0.0\r\nGate;-0.1\r\nGate;-0.0\r\nMid;0.0\nMid;0.1\n"
                + "s\U0001F600;09.9\ns\uE000;-9.9\n\u00E4;99.9\n\u00E4;-99.9\n"
                + longest + ";-99.9\r\n" + longest + ";0.0";
            string expected = "{Gate=-0.1/0.0/0.0, Mid=0.0/0.1/0.1, s\U0001F600=9.9/9.9/9.9, "
                + "s\uE000=-9.9/-9.9/-9.9, \u00E4=-99.9/0.0/99.9, " + longest
                + "=-99.9/-49.9/0.0, \uFEFFStation=0.0/0.0/0.0}\n";
            canonical += CheckFixture(path, utf8.GetBytes(mixed), expected, 11, 7);
            canonical += CheckFixture(path, utf8.GetBytes("a;-1.0\na\0;1.0\nabcdefg;2.0\nabcdefgh;3.0\n"),
                "{a=-1.0/-1.0/-1.0, a\0=1.0/1.0/1.0, abcdefg=2.0/2.0/2.0, abcdefgh=3.0/3.0/3.0}\n", 4, 4);

            // 640 keys trigger rehashing. costarring and liquid also collide on the full FNV-1a hash.
            var many = new StringBuilder("costarring;2.0\nliquid;-2.0\n");
            var repeats = new StringBuilder();
            var entries = new List<string> { "costarring=2.0/2.0/2.0", "liquid=-2.0/-2.0/-2.0" };
            for (int index = 0; index < 640; index++)
            {
                string station = (index % 2 == 0 ? "st" : "longstation") + index.ToString("D3", CultureInfo.InvariantCulture);
                many.Append(station).Append(";1.0\r\n");
                repeats.Append(station).Append(";2.0\n");
                entries.Add(station + "=1.0/1.5/2.0");
            }
            many.Append(repeats);
            entries.Sort(StringComparer.Ordinal);
            canonical += CheckFixture(path, utf8.GetBytes(many.ToString()), "{" + string.Join(", ", entries) + "}\n", 1282, 642);

            byte[][] malformed =
            {
                utf8.GetBytes(";1.0\n"), utf8.GetBytes("a;1.2.3\n"), utf8.GetBytes("a;100.0\n"),
                utf8.GetBytes("x;bad;1.0\n"),
                utf8.GetBytes("a\rb;1.0\n"),
                utf8.GetBytes("a;1.\u0662\n"), utf8.GetBytes(longest + "x;1.0\n"),
                new byte[] { 0xC0, (byte)';', (byte)'1', (byte)'.', (byte)'0', (byte)'\n' }
            };
            foreach (byte[] fixture in malformed)
            {
                File.WriteAllBytes(path, fixture);
                foreach (string mode in Modes)
                {
                    try
                    {
                        OptimizedReader.Run(path, 1, 1, 128, mode, null);
                    }
                    catch (Exception error) when (error is InvalidDataException or DecoderFallbackException)
                    {
                        continue;
                    }
                    throw new InvalidOperationException($"{mode} accepted malformed fixture {Convert.ToHexString(fixture)}.");
                }
            }
            File.WriteAllBytes(path, utf8.GetBytes("a;1.0\nb;2.0\nc;bad\nd;3.0\n"));
            try
            {
                OptimizedReader.Run(path, 7, 3, 128, "opt-packed-suffix-v512-dedicated", null);
            }
            catch (AggregateException error) when (error.InnerExceptions.Any(inner => inner is InvalidDataException))
            {
                return (canonical, malformed.Length * Modes.Length + 1);
            }
            throw new InvalidOperationException("Dedicated worker did not forward the invalid-input exception.");
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(directory);
        }
    }

    private static int CheckFixture(string path, byte[] input, string expected, long rows, int stations)
    {
        File.WriteAllBytes(path, input);
        var canonical = (expected, rows, stations);
        foreach (var (partitions, maxWorkers, buffer) in Shapes)
        {
            Require(Buffered.Run(path, partitions, buffer) == canonical, "Baseline disagreed with expected canonical output.");
            foreach (string mode in Modes)
                Require(OptimizedReader.Run(path, partitions, maxWorkers, buffer, mode, null) == canonical,
                    $"{mode} disagreed with expected canonical output ({rows} rows, {partitions} partitions, buffer {buffer}).");
        }
        return Shapes.Length * (1 + Modes.Length);
    }

    private static void ExpectThrows<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
