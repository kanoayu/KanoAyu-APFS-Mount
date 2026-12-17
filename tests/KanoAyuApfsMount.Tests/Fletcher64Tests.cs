using System;
using System.Buffers.Binary;
using KanoAyuApfsMount.Core.Checksum;

namespace KanoAyuApfsMount.Tests;

public sealed class Fletcher64Tests
{
    [Fact]
    public void VerifyBlock_ValidChecksum_ReturnsTrue()
    {
        byte[] block = new byte[4096];
        for (int i = 8; i < block.Length; i++)
        {
            block[i] = (byte)((i * 31 + 7) & 0xFF);
        }

        ulong checksum = Fletcher64.Calculate(block);
        BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(0, 8), checksum);

        Assert.NotEqual(0UL, checksum);
        Assert.True(Fletcher64.VerifyBlock(block));
    }

    [Fact]
    public void VerifyBlock_CorruptedBit_ReturnsFalse()
    {
        byte[] block = new byte[4096];
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(32, 4), 0x4253584E);
        ulong checksum = Fletcher64.Calculate(block);
        BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(0, 8), checksum);

        // 1ビット改ざん
        block[100] ^= 0x01;

        Assert.False(Fletcher64.VerifyBlock(block));
    }
}
