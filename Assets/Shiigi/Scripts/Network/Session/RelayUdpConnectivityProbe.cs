using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using System.Threading.Tasks;
using Unity.Collections;
using Unity.Networking.Transport;
using Unity.Networking.Transport.Relay;
using Unity.Services.Multiplayer;
using UnityEngine;

/// <summary>
/// ゲーム起動時に Unity Relay サーバーへ UDP(DTLS) で疎通できるかをバックグラウンドで 1 回テストし、
/// 起動中のプロセス全体で WebSocket(WSS) を優先すべきかどうかのフラグを保持する。
/// シーン上の NetworkManager には一切触れず、一時的な低レベル NetworkDriver のみで検証する。
/// </summary>
public static class RelayUdpConnectivityProbe
{
    public const string EditorForceWssPrefKey = "ShotGunOnline.Network.ForceWssInEditor";

    private const float ProbeTimeoutSeconds = 3.0f;
    private const float PollIntervalSeconds = 0.05f;
    private static readonly TimeSpan LeaveTimeout = TimeSpan.FromSeconds(4);

    private static bool _isProbed;
    private static bool _isRunning;
    private static bool _preferWebSockets;
    private static Task _probeTask;
#if UNITY_EDITOR
    private static bool _loggedEditorForceWss;
#endif

#if UNITY_EDITOR
    /// <summary>エディタデバッグメニュー（Tools/Network/Force WSS (TCP) in Editor）で TCP/WSS が強制有効か。</summary>
    public static bool IsEditorForceWssEnabled => UnityEditor.EditorPrefs.GetBool(EditorForceWssPrefKey, false);
#else
    public static bool IsEditorForceWssEnabled => false;
#endif

    /// <summary>疎通テストが完了（または実行時フォールバック・エディタ強制設定で確定）しているか。</summary>
    public static bool IsProbed => IsEditorForceWssEnabled || _isProbed;

    /// <summary>現在バックグラウンドで疎通テストを実行中か。</summary>
    public static bool IsRunning => _isRunning;

    /// <summary>UDP(DTLS) が利用不可（またはエディタ強制設定）と判定され、起動中は WSS(WebSocket) を優先すべきか。</summary>
    public static bool PreferWebSockets => IsEditorForceWssEnabled || _preferWebSockets;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatic()
    {
        _isProbed = false;
        _isRunning = false;
        _preferWebSockets = false;
        _probeTask = null;
#if UNITY_EDITOR
        _loggedEditorForceWss = false;
#endif
    }

    /// <summary>
    /// 実行時の DTLS → WSS フォールバック発生時に呼び出し、以降の接続では最初から WSS を使用するよう記憶する。
    /// </summary>
    public static void MarkWebSocketsRequired(string reason = null)
    {
        if (!_preferWebSockets)
        {
            Debug.Log($"[RelayProbe] 以降の Relay 接続は WSS を優先します{(string.IsNullOrEmpty(reason) ? "" : $" ({reason})")}");
        }
        _preferWebSockets = true;
        _isProbed = true;
    }

    /// <summary>
    /// バックグラウンドで Relay UDP(DTLS) 疎通テストを開始する（既に開始済み・完了済みの場合は何もしない）。
    /// </summary>
    public static void StartProbeInBackground()
    {
#if UNITY_EDITOR
        if (IsEditorForceWssEnabled)
        {
            if (!_loggedEditorForceWss)
            {
                _loggedEditorForceWss = true;
                Debug.Log("[RelayProbe] エディタデバッグ設定（Force WSS (TCP) in Editor）により WSS(TCP) を強制使用します。");
            }
            return;
        }
#endif

        if (_isProbed || _isRunning || DedicatedServerBootstrap.IsDedicatedServerMode)
        {
            return;
        }

        _isRunning = true;
        _probeTask = RunProbeCoreAsync();
    }

    /// <summary>
    /// プローブが実行中の場合、最大 maxWaitSeconds 秒だけ完了を待機する（常にメインスレッドへ復帰する）。
    /// </summary>
    public static async UniTask WaitIfRunningAsync(float maxWaitSeconds = 2.5f, CancellationToken cancellationToken = default)
    {
        var task = _probeTask;
        if (!_isRunning || task == null || task.IsCompleted)
        {
            return;
        }

        try
        {
            var delayTask = UniTask.Delay(
                TimeSpan.FromSeconds(Mathf.Clamp(maxWaitSeconds, 0.2f, 5f)),
                ignoreTimeScale: true,
                cancellationToken: cancellationToken);
            await UniTask.WhenAny(task.AsUniTask(), delayTask).SuppressCancellationThrow();
        }
        catch
        {
            // 待機タイムアウト・キャンセル時はそのまま続行
        }
        finally
        {
            await UniTask.SwitchToMainThread();
        }
    }

    private static async Task RunProbeCoreAsync()
    {
        ISession probeSession = null;
        try
        {
            var handler = new ProbeNetworkHandler();
            var options = new SessionOptions
            {
                Name = "udp-probe",
                MaxPlayers = 2,
                IsPrivate = true,
                IsLocked = true
            }
            .WithRelayNetwork()
            .WithNetworkOptions(new NetworkOptions { RelayProtocol = RelayProtocol.DTLS })
            .WithNetworkHandler(handler);

            probeSession = await MultiplayerService.Instance.CreateSessionAsync(options);

            if (!handler.HasRelayData)
            {
                Debug.LogWarning("[RelayProbe] RelayServerData を取得できなかったため、プローブ結果を保留します。");
                return;
            }

            bool udpReachable = await VerifyRelayDtlsReachabilityAsync(handler.RelayData);
            _preferWebSockets = !udpReachable;
            _isProbed = true;

            Debug.Log(udpReachable
                ? "[RelayProbe] Relay UDP(DTLS) 疎通テスト成功: DTLS を優先使用します。"
                : "[RelayProbe] Relay UDP(DTLS) 疎通テスト失敗: 起動中は WSS(TCP) を優先使用します。");
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[RelayProbe] 起動時 UDP 疎通テストで例外が発生しました（通常フォールバックを使用します）: {ex.Message}");
        }
        finally
        {
            if (probeSession != null)
            {
                try
                {
                    await probeSession.LeaveAsync().AsUniTask().Timeout(LeaveTimeout, DelayType.Realtime);
                }
                catch
                {
                    // テスト用セッション退出例外は無視
                }
            }

            _isRunning = false;
            _probeTask = null;
        }
    }

    private static async UniTask<bool> VerifyRelayDtlsReachabilityAsync(RelayServerData serverData)
    {
        await UniTask.SwitchToMainThread();

        var settings = new NetworkSettings(Allocator.Persistent);
        settings.WithRelayParameters(ref serverData);
        var driver = NetworkDriver.Create(new UDPNetworkInterface(), settings);

        try
        {
            if (driver.Bind(NetworkEndpoint.AnyIpv4) != 0)
            {
                return false;
            }
            if (driver.Listen() != 0)
            {
                return false;
            }

            float startTime = Time.unscaledTime;
            while (Time.unscaledTime - startTime < ProbeTimeoutSeconds)
            {
                driver.ScheduleUpdate().Complete();

                var status = driver.GetRelayConnectionStatus();
                if (status == RelayConnectionStatus.Established)
                {
                    return true;
                }
                if (status == RelayConnectionStatus.AllocationInvalid)
                {
                    return false;
                }

                await UniTask.Delay(TimeSpan.FromSeconds(PollIntervalSeconds), ignoreTimeScale: true);
            }

            return false;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[RelayProbe] DTLS 疎通確認中に例外: {ex.Message}");
            return false;
        }
        finally
        {
            if (driver.IsCreated)
            {
                driver.Dispose();
            }
            settings.Dispose();
        }
    }

    private sealed class ProbeNetworkHandler : INetworkHandler
    {
        public bool HasRelayData { get; private set; }
        public RelayServerData RelayData { get; private set; }

        public Task StartAsync(NetworkConfiguration configuration)
        {
            RelayData = configuration.RelayServerData;
            HasRelayData = true;
            return Task.CompletedTask;
        }

        public Task StopAsync()
        {
            return Task.CompletedTask;
        }
    }
}
