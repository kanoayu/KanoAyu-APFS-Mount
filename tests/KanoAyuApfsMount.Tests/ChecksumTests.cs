using System;
using System.Buffers.Binary;
using KanoAyuApfsMount.Core.Checksum;
using Xunit;

namespace KanoAyuApfsMount.Tests;

public class ChecksumTests
{
    [Fact]
    public void TestFletcher64Calculation()
    {
        // 4096バイトのテストブロックデータ作成
        byte[] block = new byte[4096];
        new Random(42).NextBytes(block);

        // チェックサム計算
        ulong checksum = Fletcher64.Calculate(block);
        BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(0, 8), checksum);

        // 検証テスト
        bool isValid = Fletcher64.VerifyBlock(block);
        Assert.True(isValid, "Fletcher64チェックサム検証が成功すること");
    }

    [Fact]
    public void TestCorruptedBlockDetection()
    {
        byte[] block = new byte[4096];
        new Random(100).NextBytes(block);

        ulong checksum = Fletcher64.Calculate(block);
        BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(0, 8), checksum);

        // データを1バイト破壊
        block[100] ^= 0xFF;

        bool isValid = Fletcher64.VerifyBlock(block);
        Assert.False(isValid, "データ改ざん・破損時に検証が失敗すること");
    }
}
