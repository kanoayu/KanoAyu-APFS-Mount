using System;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using KanoAyuApfsMount.App.Services;
using KanoAyuApfsMount.App.ViewModels;
using KanoAyuApfsMount.Core.Enums;

namespace KanoAyuApfsMount.App;

[SupportedOSPlatform("windows")]
public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\KanoAyuApfsMount_SingleInstance_Mutex";
    private const string WakeEventName = @"Local\KanoAyuApfsMount_SingleInstance_Wake";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _wakeEvent;
    private CancellationTokenSource? _wakeLoopCts;
    private TrayIconService? _trayIcon;
    private MainWindow? _mainWindow;
    private MainViewModel? _viewModel;
    private bool _shownHideBalloonOnce;
    private bool _isExiting;

    /// <summary>
    /// コマンドライン引数から起動時のウィンドウ表示モードを判定する
    /// </summary>
    public static LaunchVisibility ResolveLaunchMode(string[] args)
    {
        foreach (string arg in args)
        {
            if (arg.Equals("--startup", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("/startup", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--tray", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--minimized", StringComparison.OrdinalIgnoreCase))
            {
                return LaunchVisibility.HiddenInTray;
            }
        }

        return LaunchVisibility.ShowWindow;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(
                $"予期しないエラーが発生しました:\n{args.Exception.Message}",
                "KanoAyu APFS Mount エラー",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };

        LaunchVisibility launchMode = ResolveLaunchMode(e.Args);

        if (!AcquireSingleInstance(launchMode))
        {
            Shutdown();
            return;
        }

        _mainWindow = new MainWindow();
        _viewModel = _mainWindow.DataContext as MainViewModel;
        MainWindow = _mainWindow;

        _mainWindow.HiddenToTrayByUser += OnWindowHiddenToTray;
        _mainWindow.FullExitRequested += () => _ = ExitApplicationAsync();

        if (_viewModel != null)
        {
            _viewModel.HideToTrayRequested += () =>
            {
                _mainWindow?.HideToTray();
                OnWindowHiddenToTray();
            };
        }

        InitializeTrayIcon();
        StartWakeListener();

        if (launchMode == LaunchVisibility.HiddenInTray)
        {
            _mainWindow.ShowInTaskbar = false;
            return;
        }

        _mainWindow.ShowFromTray();
    }

    private bool AcquireSingleInstance(LaunchVisibility launchMode)
    {
        _instanceMutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
        if (createdNew)
        {
            _wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
            return true;
        }

        // 既にトレイ常駐しているプロセスが存在し、通常起動された場合は既存ウィンドウを前面表示
        if (launchMode == LaunchVisibility.ShowWindow)
        {
            try
            {
                using var existingWake = EventWaitHandle.OpenExisting(WakeEventName);
                existingWake.Set();
            }
            catch
            {
                // 通知失敗時はそのまま終了
            }
        }

        _instanceMutex.Dispose();
        _instanceMutex = null;
        return false;
    }

    private void InitializeTrayIcon()
    {
        _trayIcon = new TrayIconService(
            () => _viewModel?.HasMountedVolumes == true ? TrayMountState.HasActiveMounts : TrayMountState.NoActiveMounts,
            () => _mainWindow?.IsVisible == true ? LaunchVisibility.ShowWindow : LaunchVisibility.HiddenInTray);

        _trayIcon.ShowWindowRequested += () => _mainWindow?.ShowFromTray();
        _trayIcon.HideWindowRequested += () => _mainWindow?.HideToTray();
        _trayIcon.UnmountAllRequested += () => _ = UnmountAllFromTrayAsync();
        _trayIcon.ExitRequested += () => _ = ExitApplicationAsync();
    }

    private void StartWakeListener()
    {
        if (_wakeEvent == null)
        {
            return;
        }

        _wakeLoopCts = new CancellationTokenSource();
        CancellationToken ct = _wakeLoopCts.Token;

        _ = Task.Run(() =>
        {
            WaitHandle[] handles = [_wakeEvent, ct.WaitHandle];
            while (!ct.IsCancellationRequested)
            {
                int signaled = WaitHandle.WaitAny(handles);
                if (signaled != 0)
                {
                    break;
                }

                Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => _mainWindow?.ShowFromTray());
            }
        }, ct);
    }

    private void OnWindowHiddenToTray()
    {
        if (_shownHideBalloonOnce)
        {
            return;
        }

        _shownHideBalloonOnce = true;
        _trayIcon?.ShowBalloon(
            "KanoAyu APFS Mount",
            "タスクトレイに常駐しています。アイコンをクリックで再表示、右クリックから終了できます。");
    }

    private async Task UnmountAllFromTrayAsync()
    {
        if (_viewModel == null)
        {
            return;
        }

        await _viewModel.UnmountAllDrivesAsync();
        _trayIcon?.ShowBalloon("KanoAyu APFS Mount", "すべての APFS ドライブを安全にアンマウントしました。");
    }

    private async Task ExitApplicationAsync()
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;

        if (_mainWindow != null)
        {
            _mainWindow.IsEnabled = false;
        }

        if (_viewModel != null)
        {
            await _viewModel.ShutdownAsync();
        }

        _trayIcon?.Dispose();
        _trayIcon = null;

        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _wakeLoopCts?.Cancel();
        _wakeLoopCts?.Dispose();
        _wakeEvent?.Dispose();
        _trayIcon?.Dispose();

        if (_instanceMutex != null)
        {
            try
            {
                _instanceMutex.ReleaseMutex();
            }
            catch
            {
                // 解放済みは無視
            }

            _instanceMutex.Dispose();
        }

        base.OnExit(e);
    }
}
