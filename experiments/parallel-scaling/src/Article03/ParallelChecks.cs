using System.Text;

internal static class ParallelChecks
{
    private const string Tag = "opt-packed-tag-hit-v512";
    private const string FastTag = "opt-packed-fast-tag-v512";

    public static object Run()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "checks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "fixture.txt");
        int parity = 0, coverage = 0, malformed = 0, overflow = 0;
        try
        {
            string longest = new('é', 50);
            var fixtures = new[]
            {
                "", "tiny;-0.0",
                $"Mean;0.0\r\nMean;0.1\nNegative;-0.1\nNegative;-0.2\r\n{longest};-99.9\n\U0001F600;99.9",
                "costarring;2.0\nliquid;-2.0\n" + string.Concat(Enumerable.Range(0, 700)
                    .Select(i => $"{(i % 2 == 0 ? "s" : "longstation")}{i};{i % 10}.0\r\n")) +
                    string.Concat(Enumerable.Repeat("hotspot;-2.0\nhotspot;1.0\n", 1000))
            };
            int pinnedWorkers = WorkerAffinity.GetProcessors().Length;
            var strategies = new[] { (Tag, 1, 1), (Tag, 32, 3), (Tag + "-dedicated", 32, 4),
                (Tag + "-pinned", pinnedWorkers, pinnedWorkers), (Tag + "-locked", 32, 8),
                (Tag + "-dynamic-128", 8, 8), (Tag + "-dynamic-129", 8, 3),
                (Tag + "-dynamic-257", 8, 4), (Tag + "-dynamic-65536", 4, 4),
                (Tag + "-fixed-128", 8, 4), (Tag + "-fixed-257", 8, 4),
                (FastTag, 1, 1), (FastTag, 32, 8), (FastTag + "-dynamic-257", 8, 3),
                (FastTag + "-locked", 32, 8), (FastTag + "-pinned", pinnedWorkers, pinnedWorkers) };
            foreach (string fixture in fixtures)
            {
                File.WriteAllText(path, fixture, new UTF8Encoding(false, true));
                var expected = Reference.Run(path);
                foreach (var (mode, partitions, workers) in strategies)
                {
                    foreach (int buffer in new[] { 128, 129, 257 })
                    {
                        var diagnostics = new PartitionDiagnostics();
                        var actual = Reader.Run(path, partitions, workers, buffer, Reader.Strategy.Parse(mode), diagnostics);
                        if (actual != expected)
                            throw new InvalidOperationException($"Canonical mismatch in {mode}/{partitions}/{buffer}.");
                        parity++;
                        long next = 0;
                        long rows = 0;
                        foreach (var sample in diagnostics.Partitions)
                        {
                            if (sample.StartByte != next || sample.EndByte < next || sample.Rows < 0)
                                throw new InvalidOperationException("Partition ranges overlap or leave uncovered bytes.");
                            next = sample.EndByte;
                            rows += sample.Rows;
                        }
                        if (rows != expected.Rows || next != new FileInfo(path).Length)
                            throw new InvalidOperationException("Partition totals do not match the input.");
                        coverage++;
                    }
                }
            }

            foreach (byte[] invalid in new[] { Encoding.UTF8.GetBytes("a;1.0\nx;bad;1.0\n"),
                         Encoding.UTF8.GetBytes("a;1.0\nx;100.0\n"), new byte[] { 0xc0, 59, 48, 46, 48 } })
            {
                File.WriteAllBytes(path, invalid);
                foreach (var (mode, partitions, workers) in strategies)
                {
                    try
                    {
                        Reader.Run(path, partitions, workers, 128, Reader.Strategy.Parse(mode), null);
                        throw new InvalidOperationException($"Malformed input passed in {mode}.");
                    }
                    catch (Exception error) when (error is InvalidDataException or DecoderFallbackException ||
                        error is AggregateException aggregate && aggregate.Flatten().InnerExceptions
                            .All(inner => inner is InvalidDataException or DecoderFallbackException))
                    {
                        malformed++;
                    }
                }
            }
            try
            {
                var value = new Summary { Sum = long.MaxValue, Count = 1, Min = 1, Max = 1 };
                value.Merge(new Summary { Sum = 1, Count = 1, Min = 1, Max = 1 });
                throw new InvalidOperationException("Aggregate overflow passed.");
            }
            catch (OverflowException)
            {
                overflow++;
            }
            return new { parity, coverage, malformed, overflow, passed = parity + coverage + malformed + overflow,
                runtime = Environment.Version.ToString(), pinnedWorkers };
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(directory);
        }
    }
}
