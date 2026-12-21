using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DokanNet;
using DokanNet.Logging;
using KanoAyuApfsMount.Core.Enums;

namespace KanoAyuApfsMount.Core.Vfs;

/// <summary>
/// Dokan 2 (v2.3.1.1000) ランタイム検出・SHA-256検証付き公式MSI導入ヘルパー
/// </summary>
[SupportedOSPlatform("windows")]
public static class DokanRuntimeHelper
{
    public const string RecommendedVersion = "2.3.1.1000";

    public const string MsiUrlX64 =
        "https://github.com/dokan-dev/dokany/releases/download/v2.3.1.1000/Dokan_x64.msi";
    public const string MsiSha256X64 =
        "69ff8cb37bfec3a75921c85ffd1c6370b50a9ec4ecef2cf3a009d488dcbf5465";

    public const string MsiUrlArm64 =
        "https://github.com/dokan-dev/dokany/releases/download/v2.3.1.1000/Dokan_ARM64.msi";
    public const string MsiSha256Arm64 =
        "f812a5bf11c15bc3910a1f0f53830ff771ceb3c80458f10686b0f45b0db91d2e";

    public sealed record DokanStatus(bool IsInstalled, int DllVersion, int DriverVersion, string Summary);

    public sealed record InstallResult(bool Success, bool RebootRequired, string Message);

    public static DokanStatus CheckStatus()
    {
        try
        {
            Dokan? dokan = DokanHost.TryGet();
            if (dokan == null)
            {
                return new DokanStatus(false, 0, 0, $"Dokan 2 (v{RecommendedVersion}) 未導入");
            }

            int dllVer = dokan.Version;
            int drvVer = dokan.DriverVersion;

            if (dllVer >= 230 && drvVer >= 230)
            {
                return new DokanStatus(true, dllVer, drvVer, $"Dokan 2 稼働中 (DLL: {dllVer}, Driver: {drvVer})");
            }

            if (dllVer > 0)
            {
                return new DokanStatus(false, dllVer, drvVer, $"Dokan バージョンが旧式です (DLL: {dllVer}, Driver: {drvVer})。v{RecommendedVersion} を導入してください。");
            }
        }
        catch
        {
            // dokan2.dll 未導入またはドライバ未起動
        }

        return new DokanStatus(false, 0, 0, $"Dokan 2 (v{RecommendedVersion}) 未導入");
    }

    public static (string Url, string ExpectedSha256, string FileName) GetMsiPackageInfo()
    {
        if (RuntimeInformation.OSArchitecture == Architecture.Arm64)
        {
            return (MsiUrlArm64, MsiSha256Arm64, "Dokan_ARM64.msi");
        }

        return (MsiUrlX64, MsiSha256X64, "Dokan_x64.msi");
    }

    public static async Task<InstallResult> DownloadAndInstallAsync(
        DriverInstallChoice installChoice,
        Action<string, string>? logCallback = null,
        CancellationToken ct = default)
    {
        var (url, expectedHash, fileName) = GetMsiPackageInfo();
        string tempPath = Path.Combine(Path.GetTempPath(), fileName);

        try
        {
            logCallback?.Invoke("INFO", $"公式 Dokan v{RecommendedVersion} ({fileName}) をダウンロード中...");

            using (var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("KanoAyuApfsMount/2.0");
                byte[] msiBytes = await client.GetByteArrayAsync(url, ct);

                string actualHash = Convert.ToHexString(SHA256.HashData(msiBytes)).ToLowerInvariant();
                if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    return new InstallResult(
                        false,
                        false,
                        $"ダウンロードファイルの SHA-256 検証に失敗しました。\n期待値: {expectedHash}\n実際値: {actualHash}");
                }

                await File.WriteAllBytesAsync(tempPath, msiBytes, ct);
            }

            logCallback?.Invoke("INFO", "SHA-256 ハッシュ検証 OK。Dokan 2 ドライバをインストールします...");

            string uiFlag = installChoice == DriverInstallChoice.SilentMsi ? "/qn" : "/passive";
            var psi = new ProcessStartInfo
            {
                FileName = "msiexec.exe",
                Arguments = $"/i \"{tempPath}\" {uiFlag} /norestart",
                UseShellExecute = true
            };

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                return new InstallResult(false, false, "msiexec.exe の起動に失敗しました。");
            }

            await proc.WaitForExitAsync(ct);
            DokanHost.Reset();

            if (proc.ExitCode == 3010)
            {
                return new InstallResult(true, true, "Dokan 2 のインストールが完了しました（ドライバ有効化のため Windows の再起動が必要です）。");
            }

            if (proc.ExitCode == 0)
            {
                return new InstallResult(true, false, "Dokan 2 ドライバのインストールが完了しました！");
            }

            return new InstallResult(false, false, $"Dokan 2 インストーラーが終了コード {proc.ExitCode} で終了しました。");
        }
        catch (Exception ex)
        {
            return new InstallResult(false, false, $"Dokan 2 導入エラー: {ex.Message}");
        }
        finally
        {
            TryDeleteTemp(tempPath);
        }
    }

    private static void TryDeleteTemp(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 一時ファイル削除失敗は無視
        }
    }
}
