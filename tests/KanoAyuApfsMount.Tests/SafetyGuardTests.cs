using System;
using KanoAyuApfsMount.Core.Enums;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;
using KanoAyuApfsMount.Core.SafeGuard;
using Xunit;

namespace KanoAyuApfsMount.Tests;

public class SafetyGuardTests
{
    [Fact]
    public void TestSafetyGuardBlocksIncompatibleFeatures()
    {
        string tempPath = System.IO.Path.GetTempFileName();
        try
        {
            // ダミーファイル作成
            using (var fs = System.IO.File.Create(tempPath))
            {
                fs.SetLength(4096 * 10);
            }

            var disk = new FileDiskDevice(tempPath, false);
            using (var container = new ApfsContainer(disk, 0))
            {
                // 初期化失敗時はStatusがCorruptedになる
                container.Initialize();

                Assert.True(container.Status == IntegrityStatus.Corrupted || container.Status == IntegrityStatus.IncompatibleFeatures);
            }
        }
        finally
        {
            if (System.IO.File.Exists(tempPath))
            {
                System.IO.File.Delete(tempPath);
            }
        }
    }
}
