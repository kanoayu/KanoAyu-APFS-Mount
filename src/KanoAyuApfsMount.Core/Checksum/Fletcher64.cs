using System;
using System.Buffers.Binary;

namespace KanoAyuApfsMount.Core.Checksum;

/// <summary>
/// APFS用 Fletcher64 チェックサム計算機
/// </summary>
public static class Fletcher64
{
    private const ulong ModVal = 0xFFFFFFFF;

    /// <summary>
    /// APFSブロックのFletcher64チェックサムを計算
    /// </summary>
    public static ulong Calculate(ReadOnlySpan<byte> blockData)
    {
        if (blockData.Length < 8)
        {
            return 0;
        }

        ulong sum1 = 0;
        ulong sum2 = 0;

        int words = blockData.Length / 4;

        for (int i = 2; i < words; i++)
        {
            uint word = BinaryPrimitives.ReadUInt32LittleEndian(blockData.Slice(i * 4, 4));
            sum1 = (sum1 + word) % ModVal;
            sum2 = (sum2 + sum1) % ModVal;
        }

        ulong check0 = ModVal - ((sum1 + sum2) % ModVal);
        ulong check1 = ModVal - ((sum1 + check0) % ModVal);

        return (check1 << 32) | check0;
    }

    /// <summary>
    /// ブロックデータのチェックサムが有効かを検証
    /// </summary>
    public static bool VerifyBlock(ReadOnlySpan<byte> blockData)
    {
        if (blockData.Length < 8)
        {
            return false;
        }

        ulong expected = BinaryPrimitives.ReadUInt64LittleEndian(blockData.Slice(0, 8));
        ulong computed = Calculate(blockData);

        return expected == computed;
    }
}
