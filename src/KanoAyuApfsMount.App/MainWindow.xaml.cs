using System.ComponentModel;
using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Input;
using KanoAyuApfsMount.App.Models;
using KanoAyuApfsMount.App.ViewModels;

namespace KanoAyuApfsMount.App;

[SupportedOSPlatform("windows")]
public partial class MainWindow : Window
{
    private bool _isShuttingDown;
    private bool _isShutdownComplete;

    public MainWindow()
    {
        InitializeComponent();
    }

    private void BrowserListView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (BrowserListView.SelectedItem is BrowserEntryItem entry)
        {
            vm.OpenBrowserItemCommand.Execute(entry);
        }
    }

    private async void Window_Closing(object sender, CancelEventArgs e)
    {
        if (_isShutdownComplete)
        {
            return;
        }

        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        // UI メッセージポンプを生かしたまま非同期で全アンマウントを完了させる
        e.Cancel = true;

        if (_isShuttingDown)
        {
            return;
        }

        _isShuttingDown = true;
        IsEnabled = false;

        try
        {
            await vm.ShutdownAsync();
        }
        finally
        {
            _isShutdownComplete = true;
            Close();
        }
    }
}
