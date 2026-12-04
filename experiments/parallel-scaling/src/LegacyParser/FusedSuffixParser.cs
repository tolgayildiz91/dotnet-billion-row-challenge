using System.Buffers.Binary;
using System.Numerics;

internal static class FusedSuffixParser
{
    private const uint Low7Bits = 0x7F7F7Fu;
    private const uint HighBits = 0x808080u;
    private const uint Semicolons = 0x3B3B3Bu;

    // The caller strips CR and uses the original parser for spans shorter than eight bytes.
    public static bool TryParse(ReadOnlySpan<byte> line, out int separator, out int tenths)
    {
        ulong tail = BinaryPrimitives.ReadUInt64LittleEndian(line[^sizeof(ulong)..]);
        uint candidates = (uint)(tail >> 16) ^ Semicolons;
        // In each candidate lane, only an exact zero leaves the high bit clear.
        uint matches = ~(((candidates & Low7Bits) + Low7Bits) | candidates) & HighBits;
        tenths = 0;
        if (matches == 0)
        {
            separator = -1;
            return false;
        }

        // The rightmost match preserves suffix lookup priority. Key validation still happens at insertion.
        int lane = BitOperations.Log2(matches) / 8;
        int fieldLength = 5 - lane;
        separator = line.Length - fieldLength - 1;
        if (separator is < 1 or > 100)
            return false;

        bool negative = (byte)(tail >> (24 + lane * 8)) == (byte)'-';
        int digitsAndDot = fieldLength - (negative ? 1 : 0);
        uint word = (uint)(tail >> 32);
        if (digitsAndDot == 3)
            word = (word & 0xFFFFFF00u) | (byte)'0';
        else if (digitsAndDot != 4)
            return false;

        return DelimiterExperiments.TryParseTemperatureWord(word, negative, out tenths);
    }
}
