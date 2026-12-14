using UnityEngine;

public class EnemyFallToCliff : EntityFall
{
    //落とし穴に落ちたら操作不可能＋初期地点(0,0)に移動
    [SerializeField] protected Animator _animator;
    [SerializeField] protected EnemyTakeDamage _enemyTakeDamage = default;
    protected SEManager _seManager = default;
    protected PlayTheBombEffect _bombEffect = default; //爆発エフェクト

    //---タグの名前---//
    private readonly string CLIFFTAGNAME = "Cliff";
    private readonly string EFFECTTAG = "EffectManager";
    private readonly string SETAG = "SEManager";
    //---アニメーターのトリガーの名前---//
    private readonly string FALLTRIGGER = "Fall";

    protected EnemyMove _cachedEnemyMove = default;
    protected Collider2D _cachedCollider = default;
    private BombProtocol _cachedBombProtocol = default;
    private bool _hasPlayedFallVisual = false;

    // OnTriggerExit2D 取りこぼし時のサーバー側オフフロア安全チェック
    private const float OFF_FLOOR_CHECK_INTERVAL = 0.15f;
    private float _nextOffFloorCheckTime = 0f;
    private bool _wasOffFloorLastCheck = false;

    protected virtual bool ShouldRunOffFloorSafetyCheck => true;

    protected virtual void Start()
    {
        GameObject effectObj = GameObject.FindWithTag(EFFECTTAG);
        if (effectObj != null)
        {
            _bombEffect = effectObj.GetComponent<PlayTheBombEffect>();
        }
        GameObject seObj = GameObject.FindWithTag(SETAG);
        if (seObj != null)
        {
            _seManager = seObj.GetComponent<SEManager>();
        }

        if (_enemyTakeDamage == null)
        {
            _enemyTakeDamage = GetComponent<EnemyTakeDamage>();
        }
        if (_animator == null)
        {
            _animator = GetComponent<Animator>();
        }
        _cachedEnemyMove = GetComponent<EnemyMove>();
        _cachedCollider = GetComponent<Collider2D>();
        _cachedBombProtocol = GetComponent<BombProtocol>();
        _nextOffFloorCheckTime = Time.time + Random.Range(0.1f, OFF_FLOOR_CHECK_INTERVAL);
    }

    protected virtual void OnEnable()
    {
        _hasPlayedFallVisual = false;
        _wasOffFloorLastCheck = false;
    }

    protected void ResetOffFloorSafetyCheck(float delaySeconds = 0.5f)
    {
        _wasOffFloorLastCheck = false;
        _nextOffFloorCheckTime = Time.time + delaySeconds;
    }

    protected virtual void FixedUpdate()
    {
        if (!ShouldRunOffFloorSafetyCheck) return;
        if (!LightweightEnemyHandle.IsServerOrOffline) return;
        if (!FallToCliff.HasActiveFallToCliff || FallToCliff.IsWaveChanging) return;
        if (Time.time < _nextOffFloorCheckTime) return;

        _nextOffFloorCheckTime = Time.time + OFF_FLOOR_CHECK_INTERVAL;

        if (_cachedCollider == null) _cachedCollider = GetComponent<Collider2D>();
        if (_cachedCollider == null || !_cachedCollider.enabled) return;

        if (_enemyTakeDamage == null) _enemyTakeDamage = GetComponent<EnemyTakeDamage>();
        if (_enemyTakeDamage == null || _enemyTakeDamage.IsDead) return;

        if (_cachedEnemyMove == null) _cachedEnemyMove = GetComponent<EnemyMove>();
        if (_cachedEnemyMove != null)
        {
            if (_cachedEnemyMove is ArmorMove armorMove)
            {
                // 中ボスは ArmorState で行動するため、EnemyState.Wait 残留による誤スキップを防ぎ ArmorState 側で判定する
                if (armorMove.IsFallingOrDead)
                {
                    _wasOffFloorLastCheck = false;
                    return;
                }
            }
            else
            {
                EnemyState st = _cachedEnemyMove.EnemyState;
                if (st == EnemyState.fall || st == EnemyState.roadKill || st == EnemyState.Wait)
                {
                    _wasOffFloorLastCheck = false;
                    return;
                }
            }
        }

        if (_cachedBombProtocol != null && _cachedBombProtocol.IsExplosion) return;

        // m_AutoSyncTransforms=0 環境で transform.position 直接移動（ArmorMove等）が bounds 同期ズレを起こさないよう transform.position を基準にする
        Vector2 checkPos = (Vector2)transform.position + _cachedCollider.offset;
        Bounds bounds = _cachedCollider.bounds;
        bool hasGround = FallToCliff.HasGroundAt(
            checkPos,
            Mathf.Min(bounds.size.x > 0.01f ? bounds.size.x : 0.5f, 0.5f),
            Mathf.Min(bounds.size.y > 0.01f ? bounds.size.y : 0.5f, 0.5f));

        if (hasGround)
        {
            _wasOffFloorLastCheck = false;
            return;
        }

        // 2回連続で床外にいる場合のみ落下を発火（ギミック床切替や一瞬の境界通過での誤発火を防止）
        if (!_wasOffFloorLastCheck)
        {
            _wasOffFloorLastCheck = true;
            return;
        }

        _wasOffFloorLastCheck = false;
        Fall();
    }

    public override void Fall()
    {
        if (!LightweightEnemyHandle.IsServerOrOffline) return;
        FallMethod();
    }

    /// <summary>
    /// 落下アニメーションとSEをローカル再生する（二重再生防止付き）
    /// </summary>
    public void PlayFallVisualLocal(bool playSound = true)
    {
        if (_hasPlayedFallVisual) return;
        _hasPlayedFallVisual = true;

        if (playSound)
        {
            if (_seManager == null)
            {
                GameObject seObj = GameObject.FindWithTag(SETAG);
                if (seObj != null) _seManager = seObj.GetComponent<SEManager>();
            }
            if (_seManager != null)
            {
                _seManager.PlayDropSound();
            }
        }
        if (_animator == null)
        {
            _animator = GetComponent<Animator>();
        }
        if (_animator != null)
        {
            _animator.enabled = true;
            _animator.SetTrigger(FALLTRIGGER);
        }
    }

    /// <summary>
    /// 死亡処理及びアニメーションとSE再生
    /// </summary>
    public virtual void FallMethod()
    {
        if (!LightweightEnemyHandle.IsServerOrOffline) return;
        if (_enemyTakeDamage == null) _enemyTakeDamage = GetComponent<EnemyTakeDamage>();
        if (_enemyTakeDamage != null && _enemyTakeDamage.IsDead) return;

        PlayFallVisualLocal(playSound: true);
        if (_enemyTakeDamage != null)
        {
            _enemyTakeDamage.FallDamage();
        }
    }
}
