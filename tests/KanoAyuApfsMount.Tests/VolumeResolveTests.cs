using System;
using System.IO;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class VolumeResolveTests
{
    private readonly ITestOutputHelper _output;

    public VolumeResolveTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void TestResolveVolume()
    {
        using var dev = new PhysicalDiskDevice(@"\\.\PHYSICALDRIVE3", true);
        long offset = 209735680L; // Partition 2

        ulong omapBlock = 0x11A9DF; // 1157599
        _output.WriteLine($"OMAP Physical Block: {omapBlock}");

        var omap = new ApfsObjectMap(dev, offset, 4096, omapBlock);
        bool omapInit = omap.Initialize();
        _output.WriteLine($"OMAP Initialize: {omapInit}");

        ulong volOid = 0x402; // 1026
        ulong volPhys = omap.ResolvePaddr(volOid);
        _output.WriteLine($"Volume OID 0x402 resolved to Physical Block: {volPhys} (0x{volPhys:X})");

        // ボリュームスーパーブロック読み取り
        byte[] volBuf = new byte[4096];
        long volOffset = offset + (long)(volPhys * 4096);
        int read = dev.Read(volOffset, volBuf);
        _output.WriteLine($"Read volume superblock ({read} bytes from {volOffset})");

        string magic = $"{(char)volBuf[32]}{(char)volBuf[33]}{(char)volBuf[34]}{(char)volBuf[35]}";
        _output.WriteLine($"Volume Magic: \"{magic}\" (expected: \"APFS\")");

        for (int i = 0; i < 256; i += 16)
        {
            string hex = BitConverter.ToString(volBuf, i, 16).Replace("-", " ");
            _output.WriteLine($"Vol 0x{i:X3}: {hex}");
        }
    }
}
