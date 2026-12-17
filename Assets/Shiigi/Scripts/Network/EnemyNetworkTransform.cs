using Unity.Netcode.Components;
using UnityEngine;

/// <summary>
/// 雑魚敵用のサーバー権限NetworkTransform。
/// UseBatchPositionSync 有効時は、標準 NetworkTransform の個別位置送信を停止し、
/// EnemyBatchPositionSync による1パケットまとめ送信（バッチ同期）へ委譲する。
/// ローカルシミュレーション有効時、クライアントではサーバーから届いた位置を ServerPosition として保持し、
/// 実際の表示位置は EnemyMove 側のクライアント予測移動が決定する。
/// </summary>
[DisallowMultipleComponent]
public class EnemyNetworkTransform : NetworkTransform
{
    /// <summary>
    /// true の場合、全雑魚敵の位置を EnemyBatchPositionSync で1パケットにまとめて同期する。
    /// false に戻すと従来の個別 NetworkTransform（間引き付き）へフォールバックする。
    /// </summary>
    public static bool UseBatchPositionSync = true;

    // 従来方式フォールバック時の送信間隔（秒）
    private const float UdpNormalMoveSyncInterval = 0.125f;
    private const float WssNormalMoveSyncInterval = 0.25f;
    private const float WssHighFreqSyncInterval = 0.066f;
    private const float NormalMovePositionThreshold = 0.05f;
    private const float HighFreqPositionThreshold = 0.03f;
    private const float SuppressPositionThreshold = 100000f;
    private const float NonLocalSimFollowRate = 20f;
    private static int s_throttleOffsetCounter = 0;

    /// <summary>
    /// クライアントでローカルシミュレーションを行うか
    /// </summary>
    public bool LocalSimulation { get; set; } = false;

    /// <summary>
    /// サーバーから届いた最新の位置(クライアントのローカルシミュレーション時・バッチ同期時に有効)
    /// </summary>
    public Vector2 ServerPosition { get; private set; }

    // バッチ同期用の内部状態（EnemyBatchPositionSync から参照・更新）
    internal int BatchListIndex { get; set; } = -1;
    internal Transform CachedTransform { get; private set; }
    internal float NextBatchSendTime { get; set; }
    internal Vector2 LastBatchSentPosition { get; set; }
    internal bool ForceNextBatchSend { get; set; }

    private bool _hasInitialPosition = false;
    private bool _hasBatchPosition = false;
    private EnemyMove _enemyMove;
    private float _nextSyncTime = 0f;
    private bool _wasHighFreqMode = false;
    private bool _isWebSocketTransport = false;

    protected override void Awake()
    {
        // パケットロス時のHead-of-Lineブロッキング（敵移動のまとめて遅延）を防ぐためUnreliableデルタ同期を有効化
        UseUnreliableDeltas = true;
        UseHalfFloatPrecision = true;

        if (UseBatchPositionSync)
        {
            // バッチ同期モードでは標準 NetworkTransform からの個別送信を完全停止する
            // （enabled=false にするとNGOの無効Behaviour警告が出るため、全軸同期OFFで抑制する）
            SyncPositionX = false;
            SyncPositionY = false;
            SyncPositionZ = false;
        }
        else
        {
            SyncPositionX = true;
            SyncPositionY = true;
            SyncPositionZ = false;
        }

        SyncRotAngleX = false;
        SyncRotAngleY = false;
        SyncRotAngleZ = false;
        SyncScaleX = false;
        SyncScaleY = false;
        SyncScaleZ = false;
        PositionThreshold = HighFreqPositionThreshold;

        _enemyMove = GetComponent<EnemyMove>();
        base.Awake();
    }

    protected override bool OnIsServerAuthoritative()
    {
        return true;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _wasHighFreqMode = false;
        _hasBatchPosition = false;
        ServerPosition = transform.position;
        _hasInitialPosition = true;

        if (UseBatchPositionSync)
        {
            EnemyBatchPositionSync.Register(this);
            return;
        }

        _isWebSocketTransport = NetworkManager != null
            && NetworkManager.NetworkConfig?.NetworkTransport is Unity.Netcode.Transports.UTP.UnityTransport utp
            && utp.UseWebSockets;

        if (CanCommitToTransform)
        {
            float normalInterval = _isWebSocketTransport ? WssNormalMoveSyncInterval : UdpNormalMoveSyncInterval;
            // 複数体が同時に同じTickで送信しないよう、個体ごとに初期オフセットを16スロットに分散する
            int slot = (s_throttleOffsetCounter++ & 15);
            _nextSyncTime = Time.unscaledTime + (normalInterval * slot / 16f);
            PositionThreshold = HighFreqPositionThreshold;
        }
    }

    public override void OnNetworkDespawn()
    {
        if (UseBatchPositionSync)
        {
            EnemyBatchPositionSync.Unregister(this);
        }
        _hasInitialPosition = false;
        _hasBatchPosition = false;
        _wasHighFreqMode = false;
        base.OnNetworkDespawn();
    }

    public override void OnDestroy()
    {
        if (UseBatchPositionSync)
        {
            EnemyBatchPositionSync.Unregister(this);
        }
        base.OnDestroy();
    }

    internal void InitializeBatchSyncState(float initialNextSendTime)
    {
        CachedTransform = transform;
        NextBatchSendTime = initialNextSendTime;
        LastBatchSentPosition = CachedTransform.position;
        ForceNextBatchSend = false;
    }

    internal bool IsHighFrequencySyncRequired()
    {
        bool highFreq = _enemyMove == null
                        || _enemyMove.EnemyState != EnemyState.move
                        || _enemyMove.IsFloating;

        if (highFreq)
        {
            _wasHighFreqMode = true;
            return true;
        }

        // ノックバック等から通常移動へ復帰した直後は、最終到達位置を確実に1回同期する
        if (_wasHighFreqMode)
        {
            _wasHighFreqMode = false;
            ForceNextBatchSend = true;
            NextBatchSendTime = 0f;
        }

        return false;
    }

    internal void ApplyBatchServerPosition(Vector2 serverPos)
    {
        ServerPosition = serverPos;
        _hasBatchPosition = true;
    }

    public override void OnUpdate()
    {
        if (UseBatchPositionSync)
        {
            if (!IsSpawned || CanCommitToTransform)
            {
                return;
            }

            // ローカルシミュレーションを行わない敵のみ、ここでバッチ受信したサーバー位置へ滑らかに追従する
            if (!LocalSimulation && _hasBatchPosition)
            {
                Vector3 curPos = transform.position;
                float t = 1f - Mathf.Exp(-NonLocalSimFollowRate * Time.deltaTime);
                Vector2 next = Vector2.Lerp(curPos, ServerPosition, t);
                transform.position = new Vector3(next.x, next.y, curPos.z);
            }
            return;
        }

        if (IsSpawned && CanCommitToTransform)
        {
            UpdateServerSyncThrottle();
            base.OnUpdate();
            return;
        }

        // サーバー(ホスト)、またはローカルシミュレーションを行わない場合は通常のNetworkTransformと同じ挙動
        if (!IsSpawned || CanCommitToTransform || !LocalSimulation)
        {
            base.OnUpdate();
            return;
        }

        Vector3 localPosition = transform.position;
        base.OnUpdate();
        ServerPosition = transform.position;

        if (!_hasInitialPosition)
        {
            // 初回はサーバーの位置をそのまま採用する
            _hasInitialPosition = true;
            return;
        }

        // サーバー位置の反映を取り消し、ローカルシミュレーションの位置を維持する
        transform.position = localPosition;
    }

    private bool _syncWindowOpen;
    private int _syncWindowOpenTick;

    /// <summary>
    /// サーバー側での送信頻度を状態とプロトコル(UDP/WSS)に応じて制御する。
    /// フレームレート低下時にも更新が丸ごとスキップされないよう、NGO の Tick 進行で送信ウィンドウを閉じる。
    /// </summary>
    private void UpdateServerSyncThrottle()
    {
        bool highFreq = _enemyMove == null
                        || _enemyMove.EnemyState != EnemyState.move
                        || _enemyMove.IsFloating;

        float now = Time.unscaledTime;
        int currentTick = NetworkManager != null ? NetworkManager.LocalTime.Tick : Time.frameCount;

        if (highFreq)
        {
            if (!_wasHighFreqMode)
            {
                _wasHighFreqMode = true;
                _nextSyncTime = now;
                _syncWindowOpen = false;
            }

            if (!_isWebSocketTransport)
            {
                PositionThreshold = HighFreqPositionThreshold;
                return;
            }

            // WSS(TCP)時はノックバック中でも約15Hzに間引いて一斉吹き飛ばし時の帯域スパイクを抑える
            ApplyTickBasedSyncWindow(now, currentTick, HighFreqPositionThreshold, WssHighFreqSyncInterval);
            return;
        }

        // ノックバック等から通常移動へ復帰した直後は、到達位置を確実に1回同期してから間引きへ戻る
        if (_wasHighFreqMode)
        {
            _wasHighFreqMode = false;
            _nextSyncTime = now;
            _syncWindowOpen = false;
        }

        float normalInterval = _isWebSocketTransport ? WssNormalMoveSyncInterval : UdpNormalMoveSyncInterval;
        ApplyTickBasedSyncWindow(now, currentTick, NormalMovePositionThreshold, normalInterval);
    }

    private void ApplyTickBasedSyncWindow(float now, int currentTick, float activeThreshold, float interval)
    {
        if (!_syncWindowOpen)
        {
            if (now >= _nextSyncTime)
            {
                _syncWindowOpen = true;
                _syncWindowOpenTick = currentTick;
                PositionThreshold = activeThreshold;
            }
            else
            {
                PositionThreshold = SuppressPositionThreshold;
            }
            return;
        }

        // 少なくとも 1 Tick 経過して送信機会が与えられたら次の送信タイミングまで抑制する
        if (currentTick != _syncWindowOpenTick)
        {
            _syncWindowOpen = false;
            _nextSyncTime = now + interval;
            PositionThreshold = SuppressPositionThreshold;
        }
        else
        {
            PositionThreshold = activeThreshold;
        }
    }
}
