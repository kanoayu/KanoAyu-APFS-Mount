using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;

namespace KanoAyuApfsMount.App.Helpers;

/// <summary>
/// Dokan 2 ドライバの自動ダウンロード＆インストールヘルパー
/// </summary>
public static class DokanInstallerHelper
{
    private const string DokanDownloadUrl = "https://github.com/dokan-dev/dokany/releases/download/v2.1.0.1000/DokanSetup.exe";

    /// <summary>
    /// 必要に応じてDokan 2のインストールを案内・自動実行
    /// </summary>
    public static async Task CheckAndPromptInstallAsync(Action<string, string> logAction)
    {
        var result = MessageBox.Show(
            "【Dokan 2 ドライバが必要です】\n\n" +
            "Windows のドライブレター（例: Z:）として APFS を直接マウントするには、" +
            "ファイルシステムドライバ「Dokan 2」が必要です。\n\n" +
            "今すぐ Dokan 2 インストーラーを自動ダウンロードして起動しますか？\n\n" +
            "（※「いいえ」を選んだ場合でも、内蔵ファイルブラウザ機能で APFS の閲覧・抽出が可能です）",
            "Dokan 2 セットアップ案内",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes)
        {
            logAction("INFO", "Dokan 2 のインストールがスキップされました。内蔵ブラウザをご利用いただけます。");
            return;
        }

        logAction("INFO", "Dokan 2 インストーラーのダウンロードを開始します...");

        try
        {
            string tempExe = Path.Combine(Path.GetTempPath(), "DokanSetup.exe");

            using (var client = new HttpClient())
            {
                client.Timeout = TimeSpan.FromMinutes(5);
                byte[] data = await client.GetByteArrayAsync(DokanDownloadUrl);
                await File.WriteAllBytesAsync(tempExe, data);
            }

            logAction("INFO", $"ダウンロード完了: {tempExe}");
            logAction("INFO", "Dokan 2 インストーラーを起動します。画面の指示に従ってインストールを完了してください。");

            Process.Start(new ProcessStartInfo
            {
                FileName = tempExe,
                UseShellExecute = true
            });

            MessageBox.Show(
                "Dokan 2 のインストーラーを起動しました。\nインストール完了後、アプリを再起動するか「ドライブ再スキャン」をお試しください。",
                "インストール準備完了",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            logAction("ERROR", $"Dokan 2 のダウンロードに失敗しました: {ex.Message}");
            
            var openWeb = MessageBox.Show(
                $"ダウンロード中にエラーが発生しました: {ex.Message}\n\nブラウザで Dokan 2 配布ページを開きますか？",
                "ダウンロード失敗",
                MessageBoxButton.YesNo,
                MessageBoxImage.Error);

            if (openWeb == MessageBoxResult.Yes)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "https://github.com/dokan-dev/dokany/releases",
                    UseShellExecute = true
                });
            }
        }
    }
}
