using System;
using System.IO;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class RecursiveTreeTraverseTests
{
    private readonly ITestOutputHelper _output;

    public RecursiveTreeTraverseTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void TraverseTreeRecursively()
    {
        using var dev = new PhysicalDiskDevice(@"\\.\PHYSICALDRIVE3", true);
        long partOffset = 209735680L;

        // Volume OMAP: 1157158 (0x11A826) - 先ほど判明したOMAPブロック！
        var volOmap = new ApfsObjectMap(dev, partOffset, 4096, 1157158);
        bool omapOk = volOmap.Initialize();
        _output.WriteLine($"Volume OMAP Initialize: {omapOk}");

        // Root Tree OID: 0x11A828 (1157160)
        ulong rootPhys = volOmap.ResolvePaddr(0x11A828);
        _output.WriteLine($"Root Tree (OID 0x11A828) resolved to Block: {rootPhys}");

        var btree = new ApfsBTree(dev, partOffset, 4096, volOmap);
        var inodes = btree.LoadFileSystemTree(rootPhys);

        _output.WriteLine($"=== ファイルツリーロード成功: 総Inode数={inodes.Count} ===");

        foreach (var (id, inode) in inodes)
        {
            if (inode.IsDirectory)
            {
                _output.WriteLine($"📁 [DIR] Inode #{id} (Parent={inode.ParentId}): \"{inode.Name}\", 子要素数={inode.Children.Count}");
                foreach (var c in inode.Children)
                {
                    _output.WriteLine($"    -> [{c.ItemType}] Inode #{c.InodeId}: \"{c.Name}\"");
                }
            }
            else
            {
                _output.WriteLine($"📄 [FILE] Inode #{id} (Parent={inode.ParentId}): \"{inode.Name}\", サイズ={inode.Size} bytes");
            }
        }
    }
}
