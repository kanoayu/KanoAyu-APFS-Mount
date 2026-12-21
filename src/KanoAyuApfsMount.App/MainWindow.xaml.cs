using System;
using System.ComponentModel;
using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Input;
using KanoAyuApfsMount.App.Models;
using KanoAyuApfsMount.App.ViewModels;
using KanoAyuApfsMount.Core.Enums;

namespace KanoAyuApfsMount.App;

[SupportedOSPlatform("windows")]
public partial class MainWindow : Window
{
    private readonly WindowClosePolicy _closePolicy = WindowClosePolicy.HideToTray;

    public event Action? HiddenToTrayByUser;

    public event Action? FullExitRequested;

    public MainWindow()
    {
        InitializeComponent();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ClampToWorkArea();
    }

    /// <summary>
    /// タスクトレイからメインウィンドウを前面表示する
    /// </summary>
    public void ShowFromTray()
    {
        ShowInTaskbar = true;

        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    /// <summary>
    /// メインウィンドウを非表示にしてタスクトレイへ格納する
    /// </summary>
    public void HideToTray()
    {
        ShowInTaskbar = false;
        Hide();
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

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        e.Cancel = true;

        // 自動起動オンまたはマウント中のドライブがある場合はタスクトレイへ非表示格納
        if (_closePolicy == WindowClosePolicy.HideToTray && (vm.IsRunAtStartup || vm.HasMountedVolumes))
        {
            HideToTray();
            HiddenToTrayByUser?.Invoke();
            return;
        }

        FullExitRequested?.Invoke();
    }
}
