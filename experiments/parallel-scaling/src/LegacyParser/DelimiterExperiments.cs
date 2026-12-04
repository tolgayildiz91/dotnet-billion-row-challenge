using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

internal static class DelimiterExperiments
{
    // Normalized layout (little-endian uint): lane0 = tens ('0' if absent), lane1 = ones, lane2 = '.', lane3 = tenth.
    private const uint DotLane = 0x00FF0000u;
    private const uint DotExpected = 0x002E0000u;
    private const uint DigitLaneMask = 0xFF00FFFFu;
    private const uint DotAsZero = 0x00300000u;
    private const uint HighNibbles = 0xF0F0F0F0u;
    private const uint AsciiZeroes = 0x30303030u;
    private const uint NineGuard = 0x06060606u;
    private const uint DigitValues = 0x0F000F0Fu;
    private const ulong Weights = 0x640A0001UL; // 100 << 24 | 10 << 16 | 1

    // Input is the temperature field only: after ';', with '\r' already stripped by the caller.
    // Accepts exactly what TryParseTemperatureScalar accepts and yields the same value in tenths.
    public static bool TryParseTemperatureSwar(ReadOnlySpan<byte> text, out int tenths)
    {
        tenths = 0;
        if (text.Length is < 3 or > 5)
            return false;
        bool negative = text[0] == (byte)'-';
        ReadOnlySpan<byte> body = negative ? text.Slice(1) : text;

        uint word;
        if (body.Length == 4)
            word = BinaryPrimitives.ReadUInt32LittleEndian(body);
        else if (body.Length == 3)
            word = 0x30u | (uint)BinaryPrimitives.ReadUInt16LittleEndian(body) << 8 | (uint)body[2] << 24;
        else
            return false;

        return TryParseTemperatureWord(word, negative, out tenths);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool TryParseTemperatureWord(uint word, bool negative, out int tenths)
    {
        tenths = 0;
        if ((word & DotLane) != DotExpected)
            return false;
        uint digits = (word & DigitLaneMask) | DotAsZero;
        // High nibble must be 3; adding 6 must not carry out of the low nibble (rejects ':'..'?').
        // Once the first check holds, each lane is <= 0x3F, so +6 cannot carry across lanes.
        if ((digits & HighNibbles) != AsciiZeroes || ((digits + NineGuard) & HighNibbles) != AsciiZeroes)
            return false;

        // Product bits 24..33 = 100*tens + 10*ones + tenth; the ones*100 term lands at +2^8 (25600 = 25*1024),
        // so it vanishes under the 10-bit mask, and lower terms sum below 2^24.
        int magnitude = (int)(((ulong)(digits & DigitValues) * Weights >> 24) & 0x3FFu);
        tenths = negative ? -magnitude : magnitude;
        return true;
    }

    // Reference contract, equivalent to Buffered.AddLine's temperature rules but non-throwing.
    public static bool TryParseTemperatureScalar(ReadOnlySpan<byte> text, out int tenths)
    {
        tenths = 0;
        if (text.IsEmpty)
            return false;
        bool negative = text[0] == (byte)'-';
        if (negative)
            text = text.Slice(1);
        if (text.Length is < 3 or > 4 || text[text.Length - 2] != (byte)'.')
            return false;
        int first = text[0] - '0';
        int second = text.Length == 4 ? text[1] - '0' : 0;
        int fraction = text[text.Length - 1] - '0';
        if ((uint)first > 9 || (uint)second > 9 || (uint)fraction > 9)
            return false;
        int integral = text.Length == 4 ? first * 10 + second : first;
        int magnitude = integral * 10 + fraction;
        tenths = negative ? -magnitude : magnitude;
        return true;
    }

    public static bool Avx2Path => Avx2.IsSupported;

#if NET8_0_OR_GREATER
    public static bool Avx512Path => Avx512BW.IsSupported;
#else
    public static bool Avx512Path => false;
#endif

    // Bit i set <=> block[i] == '\n'. Reads exactly the first 32 bytes; throws if fewer are available.
    public static uint NewlineMask32(ReadOnlySpan<byte> block)
    {
        if (block.Length < 32)
            throw new ArgumentOutOfRangeException(nameof(block), "A complete 32-byte block is required.");
        if (Avx2.IsSupported)
        {
            Vector256<byte> data = MemoryMarshal.Read<Vector256<byte>>(block);
            return (uint)Avx2.MoveMask(Avx2.CompareEqual(data, Vector256.Create((byte)'\n')));
        }
        return (uint)NewlineMaskScalar(block, 32);
    }

    // Bit i set <=> block[i] == '\n'. Reads exactly the first 64 bytes; throws if fewer are available.
    public static ulong NewlineMask64(ReadOnlySpan<byte> block)
    {
        if (block.Length < 64)
            throw new ArgumentOutOfRangeException(nameof(block), "A complete 64-byte block is required.");
#if NET8_0_OR_GREATER
        if (Avx512BW.IsSupported)
        {
            Vector512<byte> data = MemoryMarshal.Read<Vector512<byte>>(block);
            return Avx512BW.CompareEqual(data, Vector512.Create((byte)'\n')).ExtractMostSignificantBits();
        }
#endif
        if (Avx2.IsSupported)
        {
            Vector256<byte> newline = Vector256.Create((byte)'\n');
            Vector256<byte> low = MemoryMarshal.Read<Vector256<byte>>(block);
            Vector256<byte> high = MemoryMarshal.Read<Vector256<byte>>(block.Slice(32));
            uint lowMask = (uint)Avx2.MoveMask(Avx2.CompareEqual(low, newline));
            uint highMask = (uint)Avx2.MoveMask(Avx2.CompareEqual(high, newline));
            return lowMask | (ulong)highMask << 32;
        }
        return NewlineMaskScalar(block, 64);
    }

    // Portable fallback; also the oracle for tests.
    public static ulong NewlineMaskScalar(ReadOnlySpan<byte> block, int width)
    {
        if (width is not (32 or 64))
            throw new ArgumentOutOfRangeException(nameof(width));
        if (block.Length < width)
            throw new ArgumentOutOfRangeException(nameof(block), "A complete block is required.");
        ulong mask = 0;
        for (int i = 0; i < width; i++)
            if (block[i] == (byte)'\n')
                mask |= 1UL << i;
        return mask;
    }

}

// Edge-case test suggestions:
// 1. Exhaustive equivalence: enumerate every byte string of length 0..6 over the alphabet
//    { '-', '.', '0', '5', '9', '/', ':', '\r', 0xB0, 0xB9 } and assert TryParseTemperatureSwar and
//    TryParseTemperatureScalar agree on both the bool result and the tenths value.
// 2. Range and sign corners: "-99.9" -> -999, "99.9" -> 999, "0.0" -> 0, "-0.0" -> 0, "5.5" -> 55,
//    "-5.5" -> -55, "09.1" -> 91; plus every value -999..999 formatted both with and without a leading
//    zero where legal, round-tripped through the SWAR parser.
// 3. Rejections and caller contract: "", "-", "1.", ".5", "-.5", "1.23", "123.4", "--1.2", "1,2",
//    "1.2\r" (CR not stripped), digit-boundary bytes '/' (0x2F) and ':' (0x3A) and 0xB5 in each digit lane.
//    Slice each valid input from the END of a larger array so any overread would throw.
// 4. Mask parity: for blocks of all '\n', no '\n', '\n' at bits 0, 31, 32, 63, and alternating "\r\n",
//    assert NewlineMask32/64 equal NewlineMaskScalar ('\r' bits must stay clear). Re-run the suite with
//    DOTNET_EnableAVX512F=0 and DOTNET_EnableAVX2=0 to force each fallback path on the same machine.
// 5. Bounds: spans of length 31/63 throw ArgumentOutOfRangeException.
