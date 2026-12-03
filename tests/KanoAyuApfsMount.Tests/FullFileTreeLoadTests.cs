using System;
using System.IO;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class FullFileTreeLoadTests
{
    private readonly ITestOutputHelper _output;

    public FullFileTreeLoadTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void LoadFullFileTree()
    {
        using var dev = new PhysicalDiskDevice(@"\\.\PHYSICALDRIVE3", true);
        long partOffset = 209735680L;

        // Container OMAP
        var containerOmap = new ApfsObjectMap(dev, partOffset, 4096, 1157599);
        containerOmap.Initialize();

        // Volume OMAP: 1156154 (0x11A43A)
        var volOmap = new ApfsObjectMap(dev, partOffset, 4096, 1156154);
        volOmap.Initialize();

        // Root Tree: 1157158 (0x11A826)
        var btree = new ApfsBTree(dev, partOffset, 4096, volOmap);
        var inodes = btree.LoadFileSystemTree(1157158);

        _output.WriteLine($"=== ファイルシステムツリー走査完了: Inode総数={inodes.Count} ===");

        foreach (var (id, inode) in inodes)
        {
            if (inode.IsDirectory || inode.Children.Count > 0)
            {
                _output.WriteLine($"[DIR] Inode #{id} (Parent={inode.ParentId}): \"{inode.Name}\", Children={inode.Children.Count}");
                foreach (var c in inode.Children)
                {
                    _output.WriteLine($"   -> [{c.ItemType}] Inode #{c.InodeId}: \"{c.Name}\"");
                }
            }
            else
            {
                _output.WriteLine($"[FILE] Inode #{id} (Parent={inode.ParentId}): \"{inode.Name}\", Size={inode.Size} bytes, Extents={inode.Extents.Count}");
            }
        }
    }
}
