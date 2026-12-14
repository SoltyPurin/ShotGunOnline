using System.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Rendering;

public class EnemyKnockBack : NetworkBehaviour
{
    #region 変数
    [SerializeField,Header("敵の移動スクリプト")]
    protected EnemyMove _enemyMove = default;
    [SerializeField, Header("クリティカルの硬直時間")]
    protected float _critStiffnessTime = 0.3f;
    [SerializeField, Header("ウルトの硬直時間")]
    protected float _ultStiffnessTime = 0.5f;
    protected TrenbleEnemy _trenble = default;
    //吹き飛び可能か
    protected bool _canKnockBack = false;
    public bool CanKnockBack
    {
        get { return _canKnockBack; }
    }
    //Powした値を保存
    protected float _powValue = default;
    //実際に吹き飛ぶ力
    protected float _force = default;
    [SerializeField, Header("吹っ飛ばしの最低値")]
    protected float _minForce = 20;
    [SerializeField, Header("吹っ飛ばしの乗算値")]
    protected float _forceMultiplier = 5;
    [SerializeField, Header("減速する値")]
    protected float _decelerationValue = 0.5f;
    //壁にぶつかったときに減速させる割合
    private float _divisionRatio = 0.8f;
    //吹き飛ぶ方向
    protected Vector2 _blowAwayDirection = default;
    //直近の攻撃者のClientId
    protected ulong _attackerClientId = default;
    // RequestHitServerRpc 経由時にノックバック演出RPCへダメージ演出も統合するか
    protected virtual bool CombinesDamageEffectsInKnockBackRpc => true;
    private bool _includeDamageEffectsInNextRpc = false;
    private Coroutine _hitStopCoroutine = null;

    private LightweightEnemyHandle _lightweightHandle;
    protected LightweightEnemyHandle LightweightHandle
    {
        get
        {
            if (_lightweightHandle == null)
            {
                _lightweightHandle = GetComponent<LightweightEnemyHandle>();
            }
            return _lightweightHandle;
        }
    }

    protected bool IsLightweightMode => LightweightHandle != null && LightweightHandle.IsLightweightActive;
    protected bool HasServerAuthority => IsLightweightMode ? LightweightEnemyHandle.IsServerOrOffline : IsServer;
    #endregion
    #region 定数
    private readonly string WALLTAG = "Wall";
    #endregion

    private void Start()
    {
        _trenble = GetComponent<TrenbleEnemy>();
    }
    [ServerRpc(RequireOwnership = false)]
    public void RequestKnockBackServerRpc(Vector2 playerPos, float chargeTime, bool isCrit, bool isUlt, ServerRpcParams rpcParams = default)
    {
        // 攻撃者はローカルで演出を先行再生済みのため、ClientRpcでの二重再生を避けるために記録する
        _attackerClientId = rpcParams.Receive.SenderClientId;
        // サーバー上でノックバックの方向と力を計算・適用する
        SetDirectionAndForce(playerPos, chargeTime, isCrit, isUlt);
    }

    /// <summary>
    /// ノックバックとダメージ計算を1パケットに統合してサーバーへ送信するRPC（通信回数半減・順序保証）
    /// </summary>
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void RequestHitServerRpc(Vector2 playerPos, float chargeTime, PlayerState state, bool isCrit, bool isUlt, RpcParams rpcParams = default)
    {
        ulong senderId = rpcParams.Receive.SenderClientId;
        _attackerClientId = senderId;

        EnemyTakeDamage takeDamage = GetComponent<EnemyTakeDamage>();
        bool combineDamageEffects = CombinesDamageEffectsInKnockBackRpc && takeDamage != null && !takeDamage.IsDead;

        _includeDamageEffectsInNextRpc = combineDamageEffects;
        SetDirectionAndForce(playerPos, chargeTime, state, isCrit, isUlt);
        _includeDamageEffectsInNextRpc = false;

        if (takeDamage != null)
        {
            takeDamage.ApplyDamageFromServerHit(chargeTime, state, senderId, suppressDamageEffectRpc: combineDamageEffects);
        }
    }

    public virtual void SetDirectionAndForce(Vector2 playerPos, float chargeTime, PlayerState state, bool isCrit, bool isUlt)
    {
        SetDirectionAndForce(playerPos, chargeTime, isCrit, isUlt);
    }

    protected float ResolveSurvivalKnockbackMultiplier(bool isLocalPrediction)
    {
        if (SurvivalModeManager.Instance == null) return 1f;
        return isLocalPrediction
            ? SurvivalModeManager.Instance.GetLocalPlayerKnockbackMultiplier()
            : SurvivalModeManager.Instance.GetPlayerKnockbackMultiplier(_attackerClientId);
    }

    /// <summary>
    /// EnemySyncManager のバッチ命中メッセージ経由でサーバー側にノックバック＋ダメージを適用する
    /// </summary>
    public void ApplyServerHitFromBatch(Vector2 playerPos, float chargeTime, PlayerState state, bool isCrit, bool isUlt, ulong senderClientId)
    {
        if (!HasServerAuthority) return;
        _attackerClientId = senderClientId;

        EnemyTakeDamage takeDamage = GetComponent<EnemyTakeDamage>();
        bool combineDamageEffects = CombinesDamageEffectsInKnockBackRpc && takeDamage != null && !takeDamage.IsDead;

        _includeDamageEffectsInNextRpc = combineDamageEffects;
        SetDirectionAndForce(playerPos, chargeTime, state, isCrit, isUlt);
        _includeDamageEffectsInNextRpc = false;

        if (takeDamage != null)
        {
            takeDamage.ApplyDamageFromServerHit(chargeTime, state, senderClientId, suppressDamageEffectRpc: combineDamageEffects);
        }
    }

    /// <summary>
    /// クライアント側で命中瞬間にノックバック速度またはヒットストップ静止をローカル予測する
    /// </summary>
    public virtual void PredictLocalKnockBack(Vector2 playerPos, float chargeTime, PlayerState state, bool isCrit, bool isUlt)
    {
        if (HasServerAuthority || _enemyMove == null) return;

        Vector2 blowDir = ((playerPos - (Vector2)transform.position) * -1f).normalized;
        float predictedForce = 0f;
        if (!isCrit && !isUlt)
        {
            float powVal = Mathf.Pow(chargeTime, _forceMultiplier);
            predictedForce = Mathf.Lerp(_minForce, powVal, 0.5f) * ResolveSurvivalKnockbackMultiplier(true);
        }

        _enemyMove.OnKnockBackPredicted(blowDir, predictedForce, _decelerationValue);
    }

    /// <summary>
    /// 吹き飛ぶ方向と加える力を設定するメソッド
    /// </summary>
    /// <param name="playerPos">プレイヤーの座標</param>
    /// <param name="chargeTime">チャージ時間</param>
    /// <param name="isCrit">クリティカル攻撃</param>
    /// <param name="isUlt">ウルト</param>
    public virtual void SetDirectionAndForce(Vector2 playerPos, float chargeTime, bool isCrit, bool isUlt)
    {
        // 落下中・死亡中はノックバックで EnemyState.fall を上書きしない
        if (_enemyMove != null && _enemyMove.EnemyState == EnemyState.fall)
        {
            return;
        }
        if (TryGetComponent<EnemyTakeDamage>(out var takeDamageCheck) && takeDamageCheck.IsDead)
        {
            return;
        }

        //if (IsServer)
        //{
            _blowAwayDirection = ((playerPos - (Vector2)this.transform.position) * -1).normalized;
            //チャージ時間の乗を求める
            _powValue = Mathf.Pow(chargeTime, _forceMultiplier);
            //最低6からpowValueまでの間で線形補正を行い、チャージ値ごとの吹き飛ばしをなめらかに
            //敵のノックバックは初速最速で瞬間的に最高速度から抵抗に負けて減速するみたいなシステムにする
            //長距離飛ぶわけではないけど沢山飛ぶわけではない
            //3つプレイヤーに気づかせることでプレイヤーは面白いと感じる
            //最後まで気づかれないのは絶対ダメ
            _force = Mathf.Lerp(_minForce, _powValue, 0.5f) * ResolveSurvivalKnockbackMultiplier(false);

            // 通常ショット時も含め、ノックバック開始時は即座にステートを knockback に変更する
            if (_enemyMove != null)
            {
                _enemyMove.EnemyState = EnemyState.knockback;
            }

            if (_trenble != null)
            {
                if (isCrit)
                {
                    StartHitStopCoroutine(_force, _critStiffnessTime);
                    _force = 0;
                    _trenble.TrenbleProtocol(_critStiffnessTime);
                }
                else if (isUlt)
                {
                    StartHitStopCoroutine(_force, _ultStiffnessTime);
                    _force = 0;
                    _trenble.TrenbleProtocol(_ultStiffnessTime);
                }
                else if (!isCrit && !isUlt)
                {
                    _trenble.NormalTrenbleProtocol(0.1f, chargeTime);
                    _canKnockBack = true;
                }
            }
            else
            {
                _canKnockBack = true;
            }

            DamageEffect damageEffect = GetComponentInChildren<DamageEffect>();
            if (damageEffect != null)
            {
                damageEffect.PlayAnim();
            }

            if (IsLightweightMode)
            {
                if (HasServerAuthority)
                {
                    EnemySyncManager.ReportEnemyHitFxServer(LightweightHandle, isCrit, isUlt, chargeTime, _attackerClientId, _includeDamageEffectsInNextRpc);
                }
            }
            else if (IsServer)
            {
                PlayKnockBackEffectsClientRpc(isCrit, isUlt, chargeTime, _attackerClientId, _includeDamageEffectsInNextRpc);
            }
        //}
    }

    /// <summary>
    /// 全クライアント端末上で敵の震え演出・ダメージエフェクトを再生するRPC（ダメージ演出を統合してRPC数を半減）
    /// </summary>
    [ClientRpc(Delivery = RpcDelivery.Unreliable)]
    protected void PlayKnockBackEffectsClientRpc(bool isCrit, bool isUlt, float chargeTime, ulong attackerClientId, bool playDamageEffects = false)
    {
        if (IsServer) return; // サーバー（ホスト）側ではローカルで既に再生済み
        ApplyLightweightKnockBackFxClient(isCrit, isUlt, chargeTime, attackerClientId, playDamageEffects);
    }

    internal void ApplyLightweightKnockBackFxClient(bool isCrit, bool isUlt, float chargeTime, ulong attackerClientId, bool playDamageEffects)
    {
        if (HasServerAuthority) return;

        // クライアント側でも前進移動を即座に停止してノックバック追従に備える
        if (_enemyMove != null)
        {
            _enemyMove.OnKnockBackStarted();
        }

        // ダメージ演出（フラッシュ・アニメ・ノックバックモーション）は攻撃者本人を含め全クライアントで再生する
        if (playDamageEffects && TryGetComponent<EnemyTakeDamage>(out var takeDamage))
        {
            takeDamage.PlayDamageEffectsLocal();
        }

        // 攻撃者本人は ShootRange.PlayLocalHitFeedback で再生済み(ウルトはローカル再生なしのため除外しない)
        ulong localClientId = NetworkManager.Singleton != null ? NetworkManager.Singleton.LocalClientId : 0;
        if (!isUlt && localClientId == attackerClientId) return;

        if (_trenble != null)
        {
            if (isCrit)
            {
                _trenble.TrenbleProtocol(_critStiffnessTime);
            }
            else if (isUlt)
            {
                _trenble.TrenbleProtocol(_ultStiffnessTime);
            }
            else
            {
                _trenble.NormalTrenbleProtocol(0.1f, chargeTime);
            }
        }

        DamageEffect damageEffect = GetComponentInChildren<DamageEffect>();
        if (damageEffect != null)
        {
            damageEffect.PlayAnim();
        }
    }
    protected void StartHitStopCoroutine(float force, float waitTime)
    {
        if (_hitStopCoroutine != null)
        {
            StopCoroutine(_hitStopCoroutine);
            _hitStopCoroutine = null;
        }
        if (gameObject.activeInHierarchy)
        {
            _hitStopCoroutine = StartCoroutine(HitStop(force, waitTime));
        }
    }

    public IEnumerator HitStop(float force, float waitTime)
    {
        if (HasServerAuthority)
        {
            yield return new WaitForSecondsRealtime(waitTime);
            _hitStopCoroutine = null;

            // 硬直中に落下・死亡していたらノックバックを再開しない
            if (_enemyMove != null && _enemyMove.EnemyState == EnemyState.fall)
            {
                _force = 0f;
                _canKnockBack = false;
                yield break;
            }
            if (TryGetComponent<EnemyTakeDamage>(out var takeDamageCheck) && takeDamageCheck.IsDead)
            {
                _force = 0f;
                _canKnockBack = false;
                yield break;
            }

            _force = force;
            _canKnockBack = true;
        }
    }

    public void SetWarpDirection(Vector2 direction)
    {
        _blowAwayDirection = direction;
    }

    private void FixedUpdate()
    {
        if (HasServerAuthority)
        {
            //ノックバック中だったら処理しない
            if (!_canKnockBack)
            {
                return;
            }
            KnockBackMethod();
        }
    }
    /// <summary>
    /// 落下したときに力をゼロにして落とし穴を超えないようにする
    /// </summary>
    public virtual void Fall()
    {
        if (_hitStopCoroutine != null)
        {
            StopCoroutine(_hitStopCoroutine);
            _hitStopCoroutine = null;
        }
        _force = 0f;
        _canKnockBack = false;
    }

    public void CollisionWall()
    {
        _force = 0;

    }

    /// <summary>
    /// ノックバックするメソッド
    /// </summary>
    public virtual void KnockBackMethod()
    {
        // 落下中・死亡中はノックバックを完全停止し、move へ戻さない
        if (_enemyMove == null || _enemyMove.EnemyState == EnemyState.fall)
        {
            _force = 0f;
            _canKnockBack = false;
            return;
        }

        //力が0以上だったら減速
        if (_force >= 0)
        {
            //吹き飛び力から減算
            _force -= _decelerationValue;
            //ノックバックのステートを継続
            _enemyMove.EnemyState = EnemyState.knockback;
        }
        else
        {
            //ノックバックのフラグをノックバックしてない判定にする
            _canKnockBack = false;
            //現在のステートを移動ステートに切り替える
            _enemyMove.EnemyState = EnemyState.move;
        }
        //実際に吹き飛ばす
        transform.position += (Vector3)_blowAwayDirection * _force * Time.fixedDeltaTime;

    }

    private void OnCollisionEnter2D(Collision2D collision)
    {
        bool canDIvisionForce = collision.gameObject.CompareTag(WALLTAG) && _force >= 0;
        if (canDIvisionForce)
        {
            float ratio = 1 - _divisionRatio;
            _force *= ratio;
            _force = Mathf.Clamp(_force, 0, _force);
        }
    }
}
