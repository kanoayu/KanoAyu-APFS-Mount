using System;
using CommunityToolkit.Mvvm.ComponentModel;
using KanoAyuApfsMount.App.Converters;
using KanoAyuApfsMount.Core.Enums;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;

namespace KanoAyuApfsMount.App.Models;

/// <summary>
/// 左ペインに表示する検出済み APFS ボリュームカードモデル
/// </summary>
public partial class VolumeCardItem : ObservableObject
{
    [ObservableProperty]
    private string _volumeName = string.Empty;

    [ObservableProperty]
    private string _deviceLabel = string.Empty;

    [ObservableProperty]
    private string _capacitySummary = string.Empty;

    [ObservableProperty]
    private double _usedPercent;

    [ObservableProperty]
    private string _statsSummary = string.Empty;

    [ObservableProperty]
    private string _roleSummary = string.Empty;

    [ObservableProperty]
    private string _uuid = string.Empty;

    [ObservableProperty]
    private bool _isEncrypted;

    [ObservableProperty]
    private bool _isMounted;

    [ObservableProperty]
    private string _mountedDriveText = string.Empty;

    [ObservableProperty]
    private char _mountedDriveLetter;

    public ApfsContainer Container { get; init; } = null!;

    public ApfsVolume Volume { get; init; } = null!;

    public ApfsPartitionInfo Partition { get; init; } = null!;

    public string DevicePath { get; init; } = string.Empty;

    public static VolumeCardItem Create(
        ApfsContainer container,
        ApfsVolume volume,
        ApfsPartitionInfo partition,
        string devicePath,
        string deviceModel)
    {
        long total = Math.Max(1L, volume.TotalSizeBytes);
        long free = Math.Clamp(volume.FreeSizeBytes, 0L, total);
        long used = total - free;
        double pct = Math.Clamp((double)used * 100.0 / total, 0.0, 100.0);

        return new VolumeCardItem
        {
            VolumeName = volume.VolumeName,
            DeviceLabel = $"{deviceModel} ({devicePath})",
            CapacitySummary = $"{ByteSizeConverter.FormatBytes((ulong)total)} / 空き {ByteSizeConverter.FormatBytes((ulong)free)}",
            UsedPercent = pct,
            StatsSummary = $"ファイル: {volume.NumFiles:N0} / フォルダ: {volume.NumDirectories:N0}",
            RoleSummary = $"{volume.RoleDisplayName} | {(volume.IsCaseInsensitive ? "大文字小文字区別なし" : "大文字小文字区別あり")}",
            Uuid = volume.VolumeUuid.ToString(),
            IsEncrypted = volume.IsEncrypted,
            Container = container,
            Volume = volume,
            Partition = partition,
            DevicePath = devicePath
        };
    }
}

/// <summary>
/// 内蔵 APFS エクスプローラーの1行モデル
/// </summary>
public sealed class BrowserEntryItem
{
    public ulong InodeId { get; init; }

    public string Name { get; init; } = string.Empty;

    public ApfsItemType ItemType { get; init; }

    public ulong SizeBytes { get; init; }

    public string SizeText => ItemType == ApfsItemType.Directory ? "<フォルダ>" : ByteSizeConverter.FormatBytes(SizeBytes);

    public DateTime ModifiedTime { get; init; }

    public bool IsHidden { get; init; }

    public bool IsCompressed { get; init; }

    public bool IsOverlayItem { get; init; }

    public string? LocalOverlayPath { get; init; }

    public string TypeLabel => ItemType switch
    {
        ApfsItemType.Directory => IsOverlayItem ? "フォルダ (差分)" : "フォルダ",
        ApfsItemType.SymbolicLink => "リンク",
        ApfsItemType.File => IsOverlayItem ? "ファイル (差分)" : (IsCompressed ? "ファイル (圧縮)" : "ファイル"),
        _ => "特殊"
    };
}

/// <summary>
/// 診断詳細ペイン用の Key-Value 行モデル
/// </summary>
public sealed record DiagnosticPropertyItem(string Category, string Name, string Value);

/// <summary>
/// ログ一覧の1エントリ
/// </summary>
public sealed record LogEntryItem(string Timestamp, string Level, string Message);
