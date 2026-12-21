using System;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Principal;
using KanoAyuApfsMount.Core.Enums;

namespace KanoAyuApfsMount.App.Services;

/// <summary>
/// 管理者権限アプリを Windows ログオン時にブロックされず起動するタスクスケジューラ管理サービス
/// </summary>
[SupportedOSPlatform("windows")]
public static class StartupService
{
    public const string TaskName = "KanoAyuApfsMount_AutoStart";

    private const int TaskTriggerLogon = 9;
    private const int TaskActionExec = 0;
    private const int TaskCreateOrUpdate = 6;
    private const int TaskLogonInteractiveToken = 3;
    private const int TaskRunLevelHighest = 1;

    /// <summary>
    /// 現在のスタートアップ自動起動タスク登録状態を取得する
    /// </summary>
    public static StartupState QueryState()
    {
        try
        {
            dynamic? service = CreateConnectedService();
            if (service == null)
            {
                return StartupState.Disabled;
            }

            dynamic rootFolder = service.GetFolder("\\");
            object? taskObj = rootFolder.GetTask(TaskName);
            if (taskObj == null)
            {
                return StartupState.Disabled;
            }

            dynamic task = taskObj;
            return (bool)task.Enabled ? StartupState.Enabled : StartupState.Disabled;
        }
        catch
        {
            return StartupState.Disabled;
        }
    }

    /// <summary>
    /// Windows ログオン時の自動起動タスクを登録または解除する
    /// </summary>
    public static bool ApplyState(StartupState desiredState, string exePath, out string message)
    {
        if (desiredState == StartupState.Disabled)
        {
            return RemoveTask(out message);
        }

        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            message = "実行ファイルパスが見つからないため、自動起動を登録できませんでした。";
            return false;
        }

        return RegisterTask(exePath, out message);
    }

    private static bool RegisterTask(string exePath, out string message)
    {
        try
        {
            dynamic? service = CreateConnectedService();
            if (service == null)
            {
                message = "Windows タスクスケジューラに接続できませんでした。";
                return false;
            }

            dynamic rootFolder = service.GetFolder("\\");
            dynamic taskDef = service.NewTask(0);

            taskDef.RegistrationInfo.Description = "KanoAyu APFS Mount を Windows ログオン時に管理者権限で自動起動します。";
            taskDef.RegistrationInfo.Author = "KanoAyu / Hiyorin";

            string userId = WindowsIdentity.GetCurrent().Name;
            taskDef.Principal.UserId = userId;
            taskDef.Principal.LogonType = TaskLogonInteractiveToken;
            taskDef.Principal.RunLevel = TaskRunLevelHighest;

            taskDef.Settings.Enabled = true;
            taskDef.Settings.DisallowStartIfOnBatteries = false;
            taskDef.Settings.StopIfGoingOnBatteries = false;
            taskDef.Settings.ExecutionTimeLimit = "PT0S";
            taskDef.Settings.AllowDemandStart = true;

            dynamic trigger = taskDef.Triggers.Create(TaskTriggerLogon);
            trigger.UserId = userId;
            trigger.Delay = "PT5S";
            trigger.Enabled = true;

            dynamic action = taskDef.Actions.Create(TaskActionExec);
            action.Path = exePath;
            action.Arguments = "--startup";
            action.WorkingDirectory = Path.GetDirectoryName(exePath) ?? string.Empty;

            rootFolder.RegisterTaskDefinition(
                TaskName,
                taskDef,
                TaskCreateOrUpdate,
                null,
                null,
                TaskLogonInteractiveToken,
                null);

            message = "Windows 起動時の自動起動を有効にしました（タスクスケジューラ登録完了）。";
            return true;
        }
        catch (Exception ex)
        {
            message = $"スタートアップ登録に失敗しました: {ex.Message}";
            return false;
        }
    }

    private static bool RemoveTask(out string message)
    {
        try
        {
            dynamic? service = CreateConnectedService();
            if (service == null)
            {
                message = "Windows タスクスケジューラに接続できませんでした。";
                return false;
            }

            dynamic rootFolder = service.GetFolder("\\");

            try
            {
                rootFolder.DeleteTask(TaskName, 0);
            }
            catch (FileNotFoundException)
            {
                // 未登録でも正常
            }

            message = "Windows 起動時の自動起動を無効にしました。";
            return true;
        }
        catch (Exception ex)
        {
            message = $"スタートアップ解除に失敗しました: {ex.Message}";
            return false;
        }
    }

    private static dynamic? CreateConnectedService()
    {
        Type? comType = Type.GetTypeFromProgID("Schedule.Service");
        if (comType == null)
        {
            return null;
        }

        dynamic? service = Activator.CreateInstance(comType);
        service?.Connect();
        return service;
    }
}
