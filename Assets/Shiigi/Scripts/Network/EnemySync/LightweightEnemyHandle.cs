using Unity.Netcode;
using UnityEngine;

/// <summary>
/// EnemySyncManager により NetworkObject.Spawn() を使わず軽量 ID 管理されている雑魚敵に付与されるハンドル。
/// このコンポーネントが付いており IsLightweightActive == true の場合、
/// EnemyMove / EnemyTakeDamage / EnemyKnockBack / BombProtocol 等は
/// NGO の NetworkVariable / RPC の代わりに EnemySyncManager の圧縮バッチ通信を使用する。
/// </summary>
[DisallowMultipleComponent]
public class LightweightEnemyHandle : MonoBehaviour
{
    public ushort EnemyId { get; private set; }
    public byte PrefabId { get; private set; }
    public bool IsLightweightActive => EnemyId != 0;

    /// <summary>
    /// サーバー（ホスト）権限で動作しているか。オフライン時も true。
    /// </summary>
    public static bool IsServerOrOffline
    {
        get
        {
            var nm = NetworkManager.Singleton;
            return nm == null || !nm.IsListening || nm.IsServer;
        }
    }

    // --- サーバー側 位置・状態バッチ同期用キャッシュ ---
    internal int ActiveListIndex { get; set; } = -1;
    internal Transform CachedTransform { get; private set; }
    internal float NextPosSendTime { get; set; }
    internal Vector2 LastSentPosition { get; set; }
    internal bool ForceNextPosSend { get; set; }
    internal bool IsStateDirty { get; set; }
    internal bool DeathReportedToClients { get; set; }

    // --- クライアント側 受信サーバー位置キャッシュ ---
    public Vector2 ServerPosition { get; private set; }
    public bool HasServerPosition { get; private set; }

    private EnemyMove _enemyMove;
    private EnemyTakeDamage _takeDamage;
    private EnemyKnockBack _knockBack;
    private BombProtocol _bombProtocol;
    private bool _wasHighFreqMode = false;

    internal EnemyMove CachedEnemyMove => _enemyMove;
    internal EnemyTakeDamage CachedTakeDamage => _takeDamage;
    internal EnemyKnockBack CachedKnockBack => _knockBack;
    internal BombProtocol CachedBombProtocol => _bombProtocol;

    internal void Initialize(ushort enemyId, byte prefabId, Vector2 initialPosition, float initialNextPosSendTime)
    {
        EnemyId = enemyId;
        PrefabId = prefabId;
        ServerPosition = initialPosition;
        HasServerPosition = true;
        LastSentPosition = initialPosition;
        NextPosSendTime = initialNextPosSendTime;
        ForceNextPosSend = false;
        IsStateDirty = false;
        DeathReportedToClients = false;
        _wasHighFreqMode = false;
        CachedTransform = transform;

        _enemyMove = GetComponent<EnemyMove>();
        _takeDamage = GetComponent<EnemyTakeDamage>();
        _knockBack = GetComponent<EnemyKnockBack>();
        _bombProtocol = GetComponent<BombProtocol>();
    }

    internal void ApplyServerPositionFromBatch(Vector2 pos)
    {
        ServerPosition = pos;
        HasServerPosition = true;
    }

    internal void MarkStateDirty()
    {
        if (!IsLightweightActive || !IsServerOrOffline) return;
        IsStateDirty = true;
    }

    internal bool IsHighFrequencyPositionRequired()
    {
        bool highFreq = _enemyMove == null
                        || _enemyMove.EnemyState != EnemyState.move
                        || _enemyMove.IsFloating;

        if (highFreq)
        {
            _wasHighFreqMode = true;
            return true;
        }

        if (_wasHighFreqMode)
        {
            _wasHighFreqMode = false;
            ForceNextPosSend = true;
            NextPosSendTime = 0f;
        }

        return false;
    }

    private void OnDestroy()
    {
        if (EnemyId != 0)
        {
            // サーバー側で ReportEnemyDeathServer を経由せず直接 Destroy された場合でも、
            // クライアント側にゴースト敵が残らないよう消滅通知を確実に積む
            if (!DeathReportedToClients && IsServerOrOffline)
            {
                EnemySyncManager.ReportEnemySilentDespawnServer(this);
            }
            EnemySyncManager.UnregisterHandle(this);
            EnemyId = 0;
        }
    }

    /// <summary>
    /// Collider2D から敵（または一般 NetworkObject）のルート GameObject を統一的に解決する。
    /// 軽量同期敵（NetworkObject 未スポーン）と通常 NGO 敵の両方を正しく取得できる。
    /// </summary>
    public static GameObject ResolveRootObject(Collider2D col)
    {
        if (col == null) return null;

        var handle = col.GetComponentInParent<LightweightEnemyHandle>();
        if (handle != null) return handle.gameObject;

        var takeDamage = col.GetComponentInParent<EnemyTakeDamage>();
        if (takeDamage != null) return takeDamage.gameObject;

        var netObj = col.GetComponentInParent<NetworkObject>();
        if (netObj != null) return netObj.gameObject;

        return col.gameObject;
    }
}
