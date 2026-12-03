using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using KanoAyuApfsMount.Core.Enums;
using KanoAyuApfsMount.Core.IO;
using KanoAyuApfsMount.Core.Parser;

namespace KanoAyuApfsMount.App.Models;

/// <summary>
/// UI表示用のAPFSボリューム項目モデル
/// </summary>
public partial class DisplayVolumeItem : ObservableObject
{
    [ObservableProperty]
    private string _volumeName = string.Empty;

    [ObservableProperty]
    private string _sizeDescription = string.Empty;

    [ObservableProperty]
    private string _uuid = string.Empty;

    [ObservableProperty]
    private bool _isEncrypted;

    [ObservableProperty]
    private bool _isMounted;

    [ObservableProperty]
    private string _mountedDriveLetter = string.Empty;

    public ApfsContainer Container { get; set; } = null!;
    public ApfsVolume Volume { get; set; } = null!;
    public ApfsPartitionInfo Partition { get; set; } = null!;
    public string DevicePath { get; set; } = string.Empty;
}

/// <summary>
/// ログメッセージモデル
/// </summary>
public sealed class LogItem
{
    public string Time { get; set; } = string.Empty;
    public string Level { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}
