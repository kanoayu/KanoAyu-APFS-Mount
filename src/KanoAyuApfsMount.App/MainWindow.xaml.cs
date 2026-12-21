using System;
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

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ClampToWorkArea();
    }

    private void ClampToWorkArea()
    {
        Rect work = SystemParameters.WorkArea;
        double maxW = Math.Floor(work.Width * 0.90);
        double maxH = Math.Floor(work.Height * 0.88);

        if (Width > maxW && maxW >= MinWidth)
        {
            Width = maxW;
        }

        if (Height > maxH && maxH >= MinHeight)
        {
            Height = maxH;
        }

        Left = work.Left + ((work.Width - Width) / 2.0);
        Top = work.Top + ((work.Height - Height) / 2.0);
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
