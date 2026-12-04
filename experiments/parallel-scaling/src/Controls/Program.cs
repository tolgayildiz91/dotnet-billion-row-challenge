using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

if (args.Length != 4)
    throw new ArgumentException("Controls read FILE WORKERS BUFFER_BYTES | sharing WORD_SPACING LINE_BYTES ITERATIONS");

object result = args[0] switch
{
    "read" => ReadInput(args[1], Parse(args[2]), Parse(args[3])),
    "sharing" => CheckSharing(Parse(args[1]), Parse(args[2]), Parse(args[3])),
    _ => throw new ArgumentException("Unknown diagnostic control.")
};
Console.WriteLine(JsonSerializer.Serialize(result));

static int Parse(string value) => int.Parse(value, CultureInfo.InvariantCulture);

static object ReadInput(string path, int workers, int bufferBytes)
{
    if (workers is < 1 or > 32 || bufferBytes is < 4096 or > 4 * 1024 * 1024)
        throw new ArgumentOutOfRangeException(nameof(workers));
    long size = new FileInfo(path).Length;
    var counts = new long[workers];
    var timer = Stopwatch.StartNew();
    void Read(int i)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
        long first = size / workers * i;
        long end = i + 1 == workers ? size : size / workers * (i + 1);
        stream.Position = first;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(bufferBytes);
        try
        {
            while (stream.Position < end)
            {
                int actual = stream.Read(buffer, 0, (int)Math.Min(bufferBytes, end - stream.Position));
                if (actual == 0)
                    throw new EndOfStreamException();
                counts[i] += actual;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    if (workers == 1)
        Read(0);
    else
        Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, Read);
    long bytes = counts.Sum();
    if (bytes != size)
        throw new InvalidOperationException("Observed input bytes did not match file length.");
    return new { bytes, workers, bufferBytes, workSeconds = timer.Elapsed.TotalSeconds, runtime = Environment.Version.ToString() };
}

static unsafe object CheckSharing(int spacing, int line, int iterations)
{
    int[] cpus = WorkerAffinity.GetProcessors();
    if (cpus.Length != 2 || line is < 32 or > 256 || (line & (line - 1)) != 0 ||
        (spacing != sizeof(long) && spacing != line) || iterations < 1)
        throw new ArgumentOutOfRangeException(nameof(spacing));
    void* allocation = NativeMemory.AlignedAlloc((nuint)(line * cpus.Length), (nuint)line);
    if (allocation is null)
        throw new OutOfMemoryException();
    using var gate = new ManualResetEventSlim();
    var threads = new Thread[cpus.Length];
    var failures = new Exception?[cpus.Length];
    var actual = new long[cpus.Length];
    try
    {
        for (int i = 0; i < cpus.Length; i++)
        {
            int worker = i;
            threads[i] = new Thread(() =>
            {
                try
                {
                    WorkerAffinity.RunPinned(cpus[worker], () =>
                    {
                        ref long slot = ref *(long*)((byte*)allocation + worker * spacing);
                        gate.Wait();
                        for (int value = 0; value < iterations; value++)
                            Volatile.Write(ref slot, (long)value + 1);
                        actual[worker] = Volatile.Read(ref slot);
                    });
                }
                catch (Exception error)
                {
                    failures[worker] = error;
                }
            });
        }
        int started = 0;
        var timer = Stopwatch.StartNew();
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
            gate.Set();
            for (int i = 0; i < started; i++)
                threads[i].Join();
        }
        if (failures.Any(error => error is not null))
            throw new AggregateException(failures.OfType<Exception>());
        if (actual.Any(value => value != iterations))
            throw new InvalidOperationException("Writer did not complete its private slot.");
        return new { cpus, spacing, line, iterations, actual, workSeconds = timer.Elapsed.TotalSeconds,
            runtime = Environment.Version.ToString() };
    }
    finally
    {
        NativeMemory.AlignedFree(allocation);
    }
}
