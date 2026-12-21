using System;
using System.Runtime.Versioning;
using DokanNet;
using DokanNet.Logging;

namespace KanoAyuApfsMount.Core.Vfs;

/// <summary>
/// アプリ全体で1つだけ Dokan ライブラリを初期化・共有するホスト
/// （状態確認のたびに DokanInit / DokanShutdown を繰り返すとマウント中に不安定になるため）
/// </summary>
[SupportedOSPlatform("windows")]
public static class DokanHost
{
    private static readonly object SyncLock = new();
    private static Dokan? _instance;

    /// <summary>
    /// 共有 Dokan インスタンスを取得する（未導入・初期化失敗時は null）
    /// </summary>
    public static Dokan? TryGet()
    {
        lock (SyncLock)
        {
            if (_instance != null)
            {
                return _instance;
            }

            try
            {
                _instance = new Dokan(new NullLogger());
                return _instance;
            }
            catch
            {
                _instance = null;
                return null;
            }
        }
    }

    /// <summary>
    /// ドライバ新規導入後などに、次回 TryGet で再初期化させる
    /// </summary>
    public static void Reset()
    {
        lock (SyncLock)
        {
            DisposeInstance();
        }
    }

    /// <summary>
    /// アプリ終了時に1回だけ呼び出す
    /// </summary>
    public static void Shutdown()
    {
        lock (SyncLock)
        {
            DisposeInstance();
        }
    }

    private static void DisposeInstance()
    {
        try
        {
            _instance?.Dispose();
        }
        catch
        {
            // 終了時の例外は無視
        }

        _instance = null;
    }
}
