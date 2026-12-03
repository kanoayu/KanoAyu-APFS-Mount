using System;
using System.Buffers.Binary;
using System.IO;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Structs;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class CheckpointMapTests
{
    private readonly ITestOutputHelper _output;

    public CheckpointMapTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void ParseCheckpointMap()
    {
        using var dev = new PhysicalDiskDevice(@"\\.\PHYSICALDRIVE3", true);
        long partOffset = 209735680L;

        // Block 28 (CCMP)
        long ccmpOffset = partOffset + (28L * 4096);
        byte[] buf = new byte[4096];
        dev.Read(ccmpOffset, buf);

        _output.WriteLine("=== Checkpoint Map (Block 28) ===");
        for (int i = 0; i < 128; i += 16)
        {
            string hex = BitConverter.ToString(buf, i, 16).Replace("-", " ");
            _output.WriteLine($"0x{i:X3}: {hex}");
        }

        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(32, 4));
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(36, 4));
        _output.WriteLine($"CCMP Flags: 0x{flags:X8}, Count: {count}");

        int entryStart = 40;
        int entrySize = 32;

        for (int i = 0; i < count; i++)
        {
            int pos = entryStart + (i * entrySize);
            if (pos + entrySize > buf.Length)
            {
                break;
            }

            uint type = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos, 4));
            uint subtype = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos + 4, 4));
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos + 8, 4));
            uint eFlags = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos + 12, 4));
            ulong oid = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(pos + 16, 8));
            ulong paddr = BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(pos + 24, 8));

            uint rawType = type & 0xFFFF;
            _output.WriteLine($"Entry #{i}: RawType=0x{rawType:X2} (Type=0x{type:X8}), SubType=0x{subtype:X8}, OID=0x{oid:X} ({oid}) => Paddr={paddr} (Block {paddr})");

            // もしボリュームファイルシステム (0x0D) の場合
            if (rawType == 0x0D || rawType == 0x01)
            {
                // そのブロックを読み取ってマジックを確認
                byte[] volBuf = new byte[4096];
                long volOffset = partOffset + (long)(paddr * 4096);
                dev.Read(volOffset, volBuf);
                string magic = $"{(char)volBuf[32]}{(char)volBuf[33]}{(char)volBuf[34]}{(char)volBuf[35]}";
                _output.WriteLine($"   *** Found Object: Magic=\"{magic}\" at Block {paddr} (Offset {volOffset}) ***");
            }
        }
    }
}
