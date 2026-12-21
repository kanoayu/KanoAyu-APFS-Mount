using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Windows.Interop;
using KanoAyuApfsMount.Core.Enums;

namespace KanoAyuApfsMount.App.Services;

/// <summary>
/// System.Windows.Forms 非依存の純粋 Win32 タスクトレイ常駐サービス（ダークメニュー＆TaskbarCreated再登録対応）
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class TrayIconService : IDisposable
{
    private const uint TrayIconId = 1;
    private const int WmApp = 0x8000;
    private const int WmTrayCallback = WmApp + 1;
    private const int WmNull = 0x0000;
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;

    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;
    private const uint NiifInfo = 0x00000001;

    private const uint MfString = 0x00000000;
    private const uint MfGrayed = 0x00000001;
    private const uint MfSeparator = 0x00000800;

    private const uint TpmRightButton = 0x0002;
    private const uint TpmNonotify = 0x0080;
    private const uint TpmReturnCmd = 0x0100;

    private const uint CmdShowWindow = 1;
    private const uint CmdHideWindow = 2;
    private const uint CmdUnmountAll = 3;
    private const uint CmdExitApp = 4;

    private readonly HwndSource _hwndSource;
    private readonly uint _taskbarCreatedMsg;
    private readonly Func<TrayMountState> _mountStateProvider;
    private readonly Func<LaunchVisibility> _windowVisibilityProvider;
    private IntPtr _iconHandle;
    private bool _iconAdded;
    private bool _disposed;

    public event Action? ShowWindowRequested;

    public event Action? HideWindowRequested;

    public event Action? UnmountAllRequested;

    public event Action? ExitRequested;

    public TrayIconService(
        Func<TrayMountState> mountStateProvider,
        Func<LaunchVisibility> windowVisibilityProvider)
    {
        _mountStateProvider = mountStateProvider;
        _windowVisibilityProvider = windowVisibilityProvider;

        TryEnableDarkWin32Menus();

        var parameters = new HwndSourceParameters("KanoAyuApfsMount_TraySink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };

        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
        _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");

        _iconHandle = LoadTrayIconHandle();
        AddOrUpdateIcon($"KanoAyu APFS Mount v{AppSettingsService.AppVersion}");
    }

    /// <summary>
    /// タスクトレイ通知バルーンを表示する
    /// </summary>
    public void ShowBalloon(string title, string message)
    {
        if (_disposed || !_iconAdded)
        {
            return;
        }

        var data = CreateBaseData();
        data.uFlags = NifInfo;
        data.szInfoTitle = Truncate(title, 63);
        data.szInfo = Truncate(message, 255);
        data.dwInfoFlags = NiifInfo;

        Shell_NotifyIconW(NimModify, ref data);
    }

    private void AddOrUpdateIcon(string tooltip)
    {
        if (_disposed)
        {
            return;
        }

        var data = CreateBaseData();
        data.uFlags = NifMessage | NifIcon | NifTip;
        data.uCallbackMessage = WmTrayCallback;
        data.hIcon = _iconHandle;
        data.szTip = Truncate(tooltip, 127);

        uint action = _iconAdded ? NimModify : NimAdd;
        if (Shell_NotifyIconW(action, ref data))
        {
            _iconAdded = true;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg)
        {
            _iconAdded = false;
            AddOrUpdateIcon($"KanoAyu APFS Mount v{AppSettingsService.AppVersion}");
            handled = true;
            return IntPtr.Zero;
        }

        if (msg != WmTrayCallback)
        {
            return IntPtr.Zero;
        }

        int mouseEvent = lParam.ToInt32() & 0xFFFF;
        if (mouseEvent is WmLButtonUp or WmLButtonDblClk)
        {
            ShowWindowRequested?.Invoke();
            handled = true;
            return IntPtr.Zero;
        }

        if (mouseEvent == WmRButtonUp)
        {
            ShowContextMenu();
            handled = true;
            return IntPtr.Zero;
        }

        return IntPtr.Zero;
    }

    private void ShowContextMenu()
    {
        IntPtr hMenu = CreatePopupMenu();
        if (hMenu == IntPtr.Zero)
        {
            return;
        }

        try
        {
            bool isWindowVisible = _windowVisibilityProvider() == LaunchVisibility.ShowWindow;
            bool hasMounts = _mountStateProvider() == TrayMountState.HasActiveMounts;

            AppendMenuW(hMenu, MfString, CmdShowWindow, "KanoAyu APFS Mount を表示");
            SetMenuDefaultItem(hMenu, CmdShowWindow, 0);

            if (isWindowVisible)
            {
                AppendMenuW(hMenu, MfString, CmdHideWindow, "トレイに隠す");
            }

            AppendMenuW(hMenu, MfSeparator, 0, string.Empty);

            uint unmountFlags = hasMounts ? MfString : (MfString | MfGrayed);
            AppendMenuW(hMenu, unmountFlags, CmdUnmountAll, "全ドライブをアンマウント");

            AppendMenuW(hMenu, MfSeparator, 0, string.Empty);
            AppendMenuW(hMenu, MfString, CmdExitApp, "終了 (アンマウントして終了)");

            GetCursorPos(out NativePoint pt);
            SetForegroundWindow(_hwndSource.Handle);

            uint selected = TrackPopupMenuEx(
                hMenu,
                TpmRightButton | TpmReturnCmd | TpmNonotify,
                pt.X,
                pt.Y,
                _hwndSource.Handle,
                IntPtr.Zero);

            PostMessageW(_hwndSource.Handle, WmNull, IntPtr.Zero, IntPtr.Zero);
            DispatchMenuCommand(selected);
        }
        finally
        {
            DestroyMenu(hMenu);
        }
    }

    private void DispatchMenuCommand(uint cmd)
    {
        switch (cmd)
        {
            case CmdShowWindow:
                ShowWindowRequested?.Invoke();
                break;
            case CmdHideWindow:
                HideWindowRequested?.Invoke();
                break;
            case CmdUnmountAll:
                UnmountAllRequested?.Invoke();
                break;
            case CmdExitApp:
                ExitRequested?.Invoke();
                break;
        }
    }

    private NotifyIconData CreateBaseData()
    {
        return new NotifyIconData
        {
            cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            hWnd = _hwndSource.Handle,
            uID = TrayIconId
        };
    }

    private static IntPtr LoadTrayIconHandle()
    {
        string? exePath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
        {
            uint extracted = ExtractIconExW(exePath, 0, out IntPtr largeIcon, out IntPtr smallIcon, 1);
            if (extracted > 0)
            {
                if (smallIcon != IntPtr.Zero)
                {
                    if (largeIcon != IntPtr.Zero)
                    {
                        DestroyIcon(largeIcon);
                    }

                    return smallIcon;
                }

                if (largeIcon != IntPtr.Zero)
                {
                    return largeIcon;
                }
            }
        }

        return LoadIconW(IntPtr.Zero, new IntPtr(32512));
    }

    private static void TryEnableDarkWin32Menus()
    {
        try
        {
            SetPreferredAppMode(1); // AllowDark
            FlushMenuThemes();
        }
        catch
        {
            // 古い Windows ビルドでは未実装のため無視
        }
    }

    private static string Truncate(string text, int maxLength)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxLength)
        {
            return text;
        }

        return text.Substring(0, maxLength);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_iconAdded)
        {
            var data = CreateBaseData();
            Shell_NotifyIconW(NimDelete, ref data);
            _iconAdded = false;
        }

        if (_iconHandle != IntPtr.Zero)
        {
            DestroyIcon(_iconHandle);
            _iconHandle = IntPtr.Zero;
        }

        _hwndSource.RemoveHook(WndProc);
        _hwndSource.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;

        public uint dwState;
        public uint dwStateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;

        public uint uTimeoutOrVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;

        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconData lpData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(
        string lpszFile,
        int nIconIndex,
        out IntPtr phiconLarge,
        out IntPtr phiconSmall,
        uint nIcons);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, uint uIDNewItem, string lpNewItem);

    [DllImport("user32.dll")]
    private static extern bool SetMenuDefaultItem(IntPtr hMenu, uint uItem, uint fByPos);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(
        IntPtr hMenu,
        uint uFlags,
        int x,
        int y,
        IntPtr hwnd,
        IntPtr lptpm);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("uxtheme.dll", EntryPoint = "#135", SetLastError = true)]
    private static extern int SetPreferredAppMode(int preferredAppMode);

    [DllImport("uxtheme.dll", EntryPoint = "#136", SetLastError = true)]
    private static extern void FlushMenuThemes();
}
