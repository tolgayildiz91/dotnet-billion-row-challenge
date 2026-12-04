using System.Buffers.Binary;
using System.Runtime.CompilerServices;

internal static class PackedStationKey
{
    private const ulong HashMultiplier = 0x9E3779B97F4A7C15UL;

    // The high byte stores length 1..7, making all short encodings nonzero and injective.
    // Bytes from the rest of the record are in bounds and removed by the mask.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryPack(ReadOnlySpan<byte> record, int stationLength, out ulong key, out uint hash)
    {
        if (stationLength is < 1 or > 7 || stationLength > record.Length)
        {
            key = 0;
            hash = 0;
            return false;
        }

        ulong data;
        if (record.Length >= 8)
        {
            ulong mask = (1UL << (stationLength * 8)) - 1;
            data = BinaryPrimitives.ReadUInt64LittleEndian(record) & mask;
        }
        else if (stationLength >= 4)
        {
            // Two overlapping reads inside the station key. Shared bytes are identical.
            ulong low = BinaryPrimitives.ReadUInt32LittleEndian(record);
            ulong high = BinaryPrimitives.ReadUInt32LittleEndian(record[(stationLength - 4)..]);
            data = low | (high << ((stationLength - 4) * 8));
        }
        else if (record.Length >= 4)
        {
            uint mask = (1u << (stationLength * 8)) - 1;
            data = BinaryPrimitives.ReadUInt32LittleEndian(record) & mask;
        }
        else
        {
            data = 0;
            for (int i = 0; i < stationLength; i++)
                data |= (ulong)record[i] << (i * 8);
        }

        key = data | ((ulong)stationLength << 56);
        hash = (uint)(unchecked((key ^ (key >> 32)) * HashMultiplier) >> 32);
        return true;
    }
}
