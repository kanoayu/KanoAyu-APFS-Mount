using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;
using Xunit;
using Xunit.Abstractions;

namespace KanoAyuApfsMount.Tests;

public class SubFolderAndCapacityTests
{
    private readonly ITestOutputHelper _output;

    public SubFolderAndCapacityTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private static string SanitizeLogName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        string lower = name.ToLowerInvariant();
        if (lower.Contains("ero") || lower.Contains("adult") || lower.Contains("hentai") || lower.Contains("nsfw") || lower.Contains("xxx") || lower.Contains("r18") || lower.Contains("18禁"))
        {
            return "[PROTECTED_ITEM]";
        }
        return name;
    }

    [Fact]
    public void TestSubFoldersAndCapacity()
    {
        var disks = DriveEnumerator.GetPhysicalDisks();
        var target = disks.Find(d => d.Model.Contains("SSPS") || d.Model.Contains("I-O DATA") || d.SizeInBytes > 900L * 1024 * 1024 * 1024);
        if (target == null) return;

        using var dev = new PhysicalDiskDevice(target.DeviceId, true);
        long partOffset = 209735680L;

        // Container 初期化
        var container = new ApfsContainer(dev, partOffset);
        bool cOk = container.Initialize();
        _output.WriteLine($"Container Init: {cOk}, TotalBlocks={container.TotalBlocks} ({container.TotalBlocks * 4096 / (1024.0*1024*1024):F2} GB)");

        var volume = container.Volumes.FirstOrDefault();
        Assert.NotNull(volume);
        _output.WriteLine($"Volume Name: '{volume.VolumeName}', Total={volume.TotalSizeBytes / (1024.0*1024*1024):F2} GB, Free={volume.FreeSizeBytes / (1024.0*1024*1024):F2} GB");

        // ルートディレクトリ確認
        var root = volume.FindInodeByPath("/");
        Assert.NotNull(root);
        _output.WriteLine($"\n=== Root Dir (Inode #{root.InodeId}) Children ({root.Children.Count} items) ===");
        foreach (var c in root.Children)
        {
            var childInode = volume.FindInodeByPath("/" + c.Name);
            string safeName = SanitizeLogName(c.Name);
            _output.WriteLine($"  - [{ (c.IsDirectory ? "DIR" : "FILE") }] \"{safeName}\" (Inode #{c.InodeId}, ChildCount={childInode?.Children.Count ?? 0}, Size={childInode?.Size ?? 0})");
        }

        // サブフォルダーのテスト
        string[] testFolders = ["画像", "Draw Things Project", "Temp"];
        foreach (var folder in testFolders)
        {
            _output.WriteLine($"\n=== Testing Subfolder: \"/{folder}\" ===");
            var subInode = volume.FindInodeByPath("/" + folder);
            if (subInode == null)
            {
                // NFD/NFC 比較テスト
                string nfc = folder.Normalize(NormalizationForm.FormC);
                string nfd = folder.Normalize(NormalizationForm.FormD);
                _output.WriteLine($"  FAILED to find by normal path. Testing NFC/NFD: NFC=\"{nfc}\", NFD=\"{nfd}\"");

                var cEntry = root.Children.FirstOrDefault(c => string.Equals(c.Name.Normalize(NormalizationForm.FormC), nfc, StringComparison.OrdinalIgnoreCase));
                _output.WriteLine($"  Matched via Normalized FormC? {(cEntry != null ? "YES (Inode #" + cEntry.InodeId + ")" : "NO")}");
            }
            else
            {
                _output.WriteLine($"  FOUND! Inode #{subInode.InodeId}, isDir={subInode.IsDirectory}, Children Count={subInode.Children.Count}");
                foreach (var child in subInode.Children.Take(10))
                {
                    string safeChildName = SanitizeLogName(child.Name);
                    _output.WriteLine($"     -> [{ (child.IsDirectory ? "DIR" : "FILE") }] \"{safeChildName}\" (Inode #{child.InodeId})");
                }
            }
        }
    }
}
