using System;
using System.IO;
using System.Runtime.Versioning;
using System.Text.Json;
using KanoAyuApfsMount.Core.Enums;
using Microsoft.Win32;

namespace KanoAyuApfsMount.App.Services;

/// <summary>
/// ユーザー設定データモデル
/// </summary>
public sealed class AppSettings
{
    public string PreferredDriveLetter { get; set; } = "Z";

    public MountMode DefaultMountMode { get; set; } = MountMode.ReadOnly;

    public HiddenItemPolicy HiddenItemPolicy { get; set; } = HiddenItemPolicy.HideHidden;

    public string LastImageDirectory { get; set; } = string.Empty;

    public StartupState StartupOption { get; set; } = StartupState.Disabled;
}

/// <summary>
/// 設定ファイル (%APPDATA%) および HKCU レジストリ設定の管理サービス
/// </summary>
[SupportedOSPlatform("windows")]
public static class AppSettingsService
{
    public const string AppVersion = "2.0.3";
    public const string RegistrySubKey = @"Software\KanoAyuTools\KanoAyuApfsMount";

    public static string SettingsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "KanoAyuApfsMount");

    public static string SettingsFilePath => Path.Combine(SettingsDirectory, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                string json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded != null)
                {
                    return loaded;
                }
            }
        }
        catch
        {
            // 読み込み失敗時はデフォルト設定へフォールバック
        }

        return new AppSettings();
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsFilePath, json);
            SyncRegistry(settings);
        }
        catch
        {
            // 設定保存失敗時は動作継続
        }
    }

    private static void SyncRegistry(AppSettings settings)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.CreateSubKey(RegistrySubKey);
            if (key == null)
            {
                return;
            }

            key.SetValue("Version", AppVersion, RegistryValueKind.String);
            key.SetValue("PreferredDriveLetter", settings.PreferredDriveLetter, RegistryValueKind.String);
            key.SetValue("DefaultMountMode", settings.DefaultMountMode.ToString(), RegistryValueKind.String);
            key.SetValue("HiddenItemPolicy", settings.HiddenItemPolicy.ToString(), RegistryValueKind.String);
            key.SetValue("StartupOption", settings.StartupOption.ToString(), RegistryValueKind.String);
            key.SetValue("LastUpdatedUtc", DateTime.UtcNow.ToString("O"), RegistryValueKind.String);
        }
        catch
        {
            // レジストリ書き込み不可環境では無視
        }
    }
}
