using System;
using KanoAyuApfsMount.Core.Enums;
using KanoAyuApfsMount.Core.Parser;

namespace KanoAyuApfsMount.Core.SafeGuard;

/// <summary>
/// ディスク破損を未然に防ぐ安全保護ガード
/// </summary>
public static class ApfsSafetyGuard
{
    /// <summary>
    /// 書き込みモードで安全にマウント可能かを検証
    /// </summary>
    public static (bool CanWrite, string Reason) ValidateWriteSafety(ApfsContainer container, ApfsVolume volume)
    {
        // 1. コンテナの整合性チェック
        if (container.Status == IntegrityStatus.Corrupted)
        {
            return (false, "コンテナスーパーブロックが破損しているため、書き込みは禁止されています。");
        }

        // 2. 非互換フィーチャーフラグの検出
        if (container.IncompatibleFeatures != 0)
        {
            return (false, $"未対応のAPFS機能 (0x{container.IncompatibleFeatures:X}) が存在するため、データ破損防止のため読み取り専用となります。");
        }

        // 3. 暗号化ボリュームの保護
        if (volume.IsEncrypted)
        {
            return (false, "暗号化されたAPFSボリュームへの直接書き込みは安全のため保護されています。");
        }

        // 4. 空き容量チェック
        if (volume.FreeBlocks < 100)
        {
            return (false, "ボリュームの空き容量が不足しているため、書き込みを許可できません。");
        }

        return (true, "安全基準を満たしています。");
    }

    /// <summary>
    /// マウントモードを安全基準に基づいて決定
    /// </summary>
    public static MountMode DetermineSafeMode(ApfsContainer container, ApfsVolume volume, MountMode requestedMode)
    {
        if (requestedMode == MountMode.ReadOnly)
        {
            return MountMode.ReadOnly;
        }

        var (canWrite, _) = ValidateWriteSafety(container, volume);
        if (!canWrite)
        {
            return MountMode.ForcedReadOnly;
        }

        return MountMode.ReadWriteSafe;
    }
}
