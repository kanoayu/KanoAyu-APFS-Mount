using System;
using System.Windows;

namespace KanoAyuApfsMount.App;

/// <summary>
/// App.xaml の相互作用ロジック
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (sender, args) =>
        {
            MessageBox.Show(
                $"予期しないエラーが発生しました:\n{args.Exception.Message}\n\n{args.Exception.InnerException?.Message}",
                "KanoAyu APFS Mount エラー",
                MessageBoxButton.OK,
                MessageBoxImage.Error);

            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (sender, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                MessageBox.Show(
                    $"致命的なエラーが発生しました:\n{ex.Message}",
                    "KanoAyu APFS Mount 致命的エラー",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        };
    }
}
