using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;

BenchmarkSwitcher.FromAssembly(typeof(TemperatureParsing).Assembly).Run(args);

[MemoryDiagnoser]
public class TemperatureParsing
{
    private const int Size = 4096;
    private string[] text = null!;
    private byte[][] utf8 = null!;

    [GlobalSetup]
    public void Prepare()
    {
        text = new string[Size];
        utf8 = new byte[Size][];
        for (int index = 0; index < Size; index++)
        {
            int input = index * 647 % 1999 - 999;
            text[index] = (input / 10m).ToString("0.0", CultureInfo.InvariantCulture);
            utf8[index] = Encoding.UTF8.GetBytes(text[index]);
        }
        if (ParseDouble() != ParseUtf8Digits())
            throw new InvalidOperationException("The parser checksums disagree.");
    }

    [Benchmark(Baseline = true, OperationsPerInvoke = Size)]
    public long ParseDouble()
    {
        long sum = 0;
        foreach (string field in text)
            sum += (int)Math.Round(double.Parse(field.AsSpan(),
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture) * 10.0);
        return sum;
    }

    [Benchmark(OperationsPerInvoke = Size)]
    public long ParseUtf8Digits()
    {
        long sum = 0;
        foreach (byte[] field in utf8)
        {
            ReadOnlySpan<byte> digits = field;
            bool signed = digits[0] == '-';
            if (signed)
                digits = digits[1..];
            int integral = digits[0] - '0';
            if (digits.Length == 4)
                integral = integral * 10 + digits[1] - '0';
            int value = integral * 10 + digits[^1] - '0';
            sum += signed ? -value : value;
        }
        return sum;
    }
}
