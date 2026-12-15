using Cysharp.Threading.Tasks;
using System.Threading;

/// <summary>
/// Unity Relay / Lobby を経由せず、IP:Port 指定で直接接続・専用サーバー起動を行うためのサービスインターフェース。
/// </summary>
public interface IDirectConnectionService
{
    /// <summary>
    /// 現在、直接接続または専用サーバーモードで稼働中か。
    /// </summary>
    bool IsDirectConnectionMode { get; }

    /// <summary>
    /// 現在の直接接続先・待受エンドポイントの表示文字列（例: "127.0.0.1:7777"）。
    /// </summary>
    string DirectEndpointLabel { get; }

    /// <summary>
    /// 専用サーバー（Dedicated Server / Headless）として待受を開始する。
    /// </summary>
    UniTask<bool> StartDedicatedServerAsync(
        ushort port = 7777,
        string listenAddress = "0.0.0.0",
        string gameModeId = null,
        bool useWebSockets = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 直接接続のホスト（サーバー兼クライアント）として待受を開始する。
    /// </summary>
    UniTask<bool> StartDirectHostAsync(
        ushort port = 7777,
        string listenAddress = "0.0.0.0",
        string gameModeId = null,
        bool useWebSockets = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 指定された IP アドレスとポートへ直接クライアント接続する。
    /// </summary>
    UniTask<bool> StartDirectClientAsync(
        string address,
        ushort port = 7777,
        bool useWebSockets = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 指定された IP アドレスとポートへ直接クライアント接続する（プロトコル指定または UDP→WS/TCP 自動フォールバック）。
    /// </summary>
    UniTask<bool> StartDirectClientAsync(
        string address,
        ushort port,
        DirectConnectionProtocolMode protocolMode,
        System.Action<bool> onProtocolAttempt = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 直接接続／専用サーバー稼働中に、指定ゲームモード（またはシーン）へ全クライアントを一斉遷移させる。
    /// </summary>
    void StartDirectGameScene(string gameModeId = null, string targetSceneName = null);

    /// <summary>
    /// 直接接続（DirectClient / DirectHost / DedicatedServer）から切断する。
    /// ロビーシーンに留まることを想定し、NetworkManager 本体は破棄せず Shutdown のみ行う。
    /// </summary>
    UniTask LeaveDirectConnectionAsync();
}
