using System;
using System.Buffers.Binary;

namespace KanoAyuApfsMount.Core.Checksum;

/// <summary>
/// APFS ブロックヘッダー用 Fletcher-64 チェックサム計算・検証器
/// </summary>
public static class Fletcher64
{
    private const ulong Modulus = 0xFFFFFFFFUL;

    /// <summary>
    /// ブロックデータ（先頭8バイトのチェックサム領域を除く）から Fletcher-64 を算出する
    /// </summary>
    public static ulong Calculate(ReadOnlySpan<byte> blockData)
    {
        if (blockData.Length < 12 || (blockData.Length & 3) != 0)
        {
            return 0;
        }

        ulong sum1 = 0;
        ulong sum2 = 0;
        int wordCount = blockData.Length / 4;

        for (int i = 2; i < wordCount; i++)
        {
            uint word = BinaryPrimitives.ReadUInt32LittleEndian(blockData.Slice(i * 4, 4));
            sum1 = (sum1 + word) % Modulus;
            sum2 = (sum2 + sum1) % Modulus;
        }

        ulong check0 = Modulus - ((sum1 + sum2) % Modulus);
        ulong check1 = Modulus - ((sum1 + check0) % Modulus);

        return (check1 << 32) | check0;
    }

    /// <summary>
    /// ブロック先頭8バイトのチェックサムと計算結果が一致するか検証する
    /// </summary>
    public static bool VerifyBlock(ReadOnlySpan<byte> blockData)
    {
        if (blockData.Length < 12 || (blockData.Length & 3) != 0)
        {
            return false;
        }

        ulong stored = BinaryPrimitives.ReadUInt64LittleEndian(blockData.Slice(0, 8));
        ulong computed = Calculate(blockData);

        return stored == computed;
    }
}
