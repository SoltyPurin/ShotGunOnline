using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public class ShootRange : MonoBehaviour
{
    #region 変数
    [SerializeField, Header("見てる方向のスクリプト")]
    private PlayerAiming _playerAiming = default;

    [SerializeField, Header("ステートのスクリプト")]
    private PlayerStateManager _stateManager = default;

    [SerializeField, Header("最大射程")]
    private int _maxRange = 15;

    [SerializeField, Header("最低射程")]
    private int _minRange = 7;
    public int MinRange
    {
        get { return _minRange; }
    }

    public int MaxRange
    {
        get { return _maxRange; }
    }

    [SerializeField, Header("最大チャージの最低射角")]
    private float _minAngle = 15;
    public float MinAngle
    {
        get { return _minAngle; }
    }
    [SerializeField, Header("ノーチャージの最大角度")]
    private float _maxAngle = 90;
    public float MaxAngle
    {
        get { return _maxAngle; }
    }

    private float _survivalSpreadMultiplier = 1f;
    private float _survivalRangeMultiplier = 1f;

    public float EffectiveMinRange => _minRange * _survivalRangeMultiplier;
    public float EffectiveMaxRange => _maxRange * _survivalRangeMultiplier;
    public float EffectiveMinAngle => ScaleAngleByTangent(_minAngle, _survivalSpreadMultiplier, 4f, 120f);
    public float EffectiveMaxAngle
    {
        get
        {
            float baseMaxAngle = _originMaxAngle > 0f ? _originMaxAngle : _maxAngle;
            // ノーチャージ(90度付近)で角度をそのまま掛けると tan(θ/2) と射程倍率の相乗で横幅・面積が過剰に膨張するため、
            // 拡大方向のみ控えめに補正し、溜め撃ちとの総面積バランスを保つ
            float unchargedSpread = _survivalSpreadMultiplier > 1f
                ? Mathf.Pow(_survivalSpreadMultiplier, 0.25f)
                : _survivalSpreadMultiplier;
            return ScaleAngleByTangent(baseMaxAngle, unchargedSpread, 8f, 115f);
        }
    }

    private static float ScaleAngleByTangent(float baseAngleDeg, float tanScale, float minDeg, float maxDeg)
    {
        float halfRad = Mathf.Deg2Rad * Mathf.Clamp(baseAngleDeg, 1f, 170f) * 0.5f;
        float scaledTan = Mathf.Tan(halfRad) * Mathf.Max(0.05f, tanScale);
        float scaledDeg = Mathf.Atan(scaledTan) * Mathf.Rad2Deg * 2f;
        return Mathf.Clamp(scaledDeg, minDeg, maxDeg);
    }

    public void SetSurvivalShotModifiers(float spreadMultiplier, float rangeMultiplier)
    {
        _survivalSpreadMultiplier = Mathf.Clamp(spreadMultiplier, 0.25f, 3.0f);
        _survivalRangeMultiplier = Mathf.Clamp(rangeMultiplier, 0.4f, 2.5f);
    }

    private float _originMaxAngle = default;
    //表示用に返す最大角度
    private float _viewMaxAngle = default;
    public float ViewAngle
    {
        get { return _viewMaxAngle; }
    }
    //チャージ時間
    private float _chargeTime = 0f;
    //射程距離
    private float _range = 0;
    //Lerpの補正値
    private float _t = 0;

    //横幅
    private float _width = 0;


    [SerializeField, Header("最大チャージの時の振れ幅、最低角度に足す数字")]
    private float _swingWidth = 5;

    [SerializeField, Header("最大チャージの時の揺れる速度")]
    private float _swingTime = 10;

    [SerializeField, Header("弾が消えるエフェクト")]
    private GameObject _destroyEffect = default;

    private bool _isHit = false;
    public bool IsHit
    {
        get { return _isHit; }
    }

    public bool HasHitEnemy { get; private set; }
    public Vector3 LastHitEnemyPosition { get; private set; }

    private bool _canCharge = true;

    private bool _didSwingStart = false;
    private float _swingStartTime = 0f;

    private SceneTransitionManager _sceneTransitionManager = default;
    private readonly HashSet<PlayerKnockBack> _hitPlayers = new HashSet<PlayerKnockBack>();
    private readonly HashSet<GameObject> _hitTargets = new HashSet<GameObject>();
    private readonly List<ushort> _lightweightHitIds = new List<ushort>(32);


    #endregion

    #region 定数
    private readonly string STONETAGNAME = "Stone";
    private readonly string ARMORTAGNAME = "Armor";
    private readonly string MEDIUMARMORTAGNAME = "MediumArmor";
    private readonly string BOSSTAGNAME = "Boss";
    private readonly string NORMALBULLETTAGNAME = "EnemyBullet";
    private readonly string MIRRORBULLETTAGNAME = "MirrorBullet";
    private readonly string CANDLE_TAG = "Candle";

    private const int MAX_CHARGETIME = 2;
    #endregion

    private void Start()
    {
        _originMaxAngle = _maxAngle;
        _viewMaxAngle = _maxAngle;
    }

    /// <summary>
    /// 最大射角及び射程距離を計算するメソッド
    /// </summary>
    /// <param name="chargeTime">現在のチャージ時間</param>
    /// <returns>射角を返す</returns>
    public float CalcChargeAngle(float chargeTime)
    {
        //チャージ時間を代入
        _chargeTime = chargeTime;
        //チャージ時間を2で割ってそれを0か1で補正値を代入
        _t = Mathf.Clamp01(chargeTime / 2f);
        //射程距離をLerpで変更する
        _range = Mathf.Lerp(EffectiveMinRange, EffectiveMaxRange, _t);
        float minAngle = EffectiveMinAngle;
        float maxAngle = EffectiveMaxAngle;
        //float halfAngleRad = Mathf.Deg2Rad * (_maxAngle / 2);
        if (chargeTime < MAX_CHARGETIME)
        {
            _didSwingStart = false;
            //チャージ2秒未満の場合は最大角度から最低角度まで下げていく
            _viewMaxAngle = Mathf.Lerp(maxAngle, minAngle, _t);
            //_viewMaxAngle = _maxAngle;
        }
        else
        {
            if (!_didSwingStart)
            {
                _swingStartTime = Time.time;
                _didSwingStart = true;
            }

            float elapsed = Time.time - _swingStartTime;

            _viewMaxAngle = Mathf.Clamp(minAngle + Mathf.PingPong(elapsed * _swingTime, _swingWidth), 4f, 165f);
        }
        //半分の角度の値を度からラジアンに変換して渡す
        //当たり判定の横幅を設定
        float halfAngleRad = Mathf.Deg2Rad * (_viewMaxAngle / 2);
        _width = Mathf.Tan(halfAngleRad) * _range;
        return _viewMaxAngle;
    }

    private void Update()
    {
        _isHit = false;
    }

    /// <summary>
    /// 当たり判定の処理を行う
    /// </summary>
    /// <param name="chargeTime">チャージ時間</param>
    /// <param name="isCritical">クリティカルショットかどうか</param>
    public void ShotgunHitCheck(float chargeTime,bool isCritical)
    {
        // シーン遷移中・フェードアウト中は当たり判定とRPC送信を行わない
        if (_sceneTransitionManager == null)
        {
            _sceneTransitionManager = FindAnyObjectByType<SceneTransitionManager>();
        }
        if (_sceneTransitionManager != null && _sceneTransitionManager.State != SceneTransitionManager.TransitionState.Normal)
        {
            return;
        }

        if (_playerAiming == null) return;

        //当たり判定の中心
        Vector2 center = (Vector3)transform.position + _playerAiming.Direction.normalized * (_range / 2);
        //箱のサイズ
        Vector2 size = new Vector2(_width * 2, _range);
        //プレイヤーが見てる方向をの角度(度数)を求める
        float angle = Mathf.Atan2(_playerAiming.Direction.y, _playerAiming.Direction.x) * Mathf.Rad2Deg - 90;
        //当たり判定のボックスの中に入っているオブジェクトを配列に登録
        Collider2D[] hits = Physics2D.OverlapBoxAll(center, size, angle);
        _hitPlayers.Clear();
        _hitTargets.Clear();
        _lightweightHitIds.Clear();
        _isHit = false;
        HasHitEnemy = false;
        LastHitEnemyPosition = Vector3.zero;
        //コライダー配列の中に入っているオブジェクトを探索
        foreach (Collider2D hit in hits)
        {
            if (hit == null || hit.gameObject == this.gameObject || hit.transform.IsChildOf(this.transform))
            {
                continue;
            }

            bool isHit = false;
            // 複数Collider2Dを持つ敵やオブジェクトへの重複RPC送信（Despawn後のDeferred ServerRpc警告原因）を防止
            GameObject hitObject = ResolveHitTargetObject(hit);
            if (hitObject == null || hitObject == this.gameObject)
            {
                continue;
            }

            // ロビー集会所（試合外）では常に他プレイヤーへ吹き飛ばしノックバック可能。
            // 試合中（MP_GameManager / SurvivalModeManager 稼働中）はロビーのフレンドリーファイア設定に従う。
            PlayerKnockBack targetPlayerKb = hit.GetComponentInParent<PlayerKnockBack>();
            if (targetPlayerKb != null && targetPlayerKb.gameObject != this.gameObject)
            {
                bool isInGameMatch = MP_GameManager.Instance != null || SurvivalModeManager.Instance != null;
                if (!isInGameMatch || GameModeRuntimeContext.IsFriendlyFireEnabled)
                {
                    if (_hitPlayers.Add(targetPlayerKb))
                    {
                        PlayerHitObject(targetPlayerKb, chargeTime, isCritical);
                    }
                    _isHit = true;
                }
                continue;
            }

            if (!_hitTargets.Add(hitObject))
            {
                continue;
            }

            if (hitObject.CompareTag(STONETAGNAME))
            {
                StoneBlowAway(hitObject, chargeTime);
            }
            else if (hitObject.CompareTag(ARMORTAGNAME) || hitObject.CompareTag(MEDIUMARMORTAGNAME))
            {
                ArmorHitObject(hitObject, chargeTime, isCritical);
                isHit = true;
            }
            else if (hitObject.CompareTag(BOSSTAGNAME))
            {
                isHit = true;
                BossHitObject(hitObject, chargeTime, isCritical);
            }
            else if (hitObject.CompareTag(NORMALBULLETTAGNAME) || hitObject.CompareTag(MIRRORBULLETTAGNAME))
            {
                MirrorTheBullet(hitObject);
            }
            else if (hitObject.CompareTag(CANDLE_TAG))
            {
                CandleHitObject(hitObject, chargeTime);
            }
            else
            {
                NormalHitObject(hitObject, chargeTime, isCritical);
                isHit = true;
            }

            if (isHit)
            {
                _isHit = true;
                if (!HasHitEnemy && hitObject.GetComponent<EnemyTakeDamage>() != null)
                {
                    HasHitEnemy = true;
                    LastHitEnemyPosition = hitObject.transform.position;
                }
            }
        }

        if (_lightweightHitIds.Count > 0)
        {
            PlayerState curState = _stateManager != null ? _stateManager.PlayerState : PlayerState.Normal;
            EnemySyncManager.SendShotgunHitBatch(
                (Vector2)transform.position,
                chargeTime,
                curState,
                isCritical,
                curState == PlayerState.Ultimate,
                _lightweightHitIds);
            _lightweightHitIds.Clear();
        }

        _canCharge = true;
        _didSwingStart = false;
    }

    private static GameObject ResolveHitTargetObject(Collider2D hit)
    {
        return LightweightEnemyHandle.ResolveRootObject(hit);
    }

    /// <summary>
    /// キャンドルを撃った時のメソッド、中ショットに意味を持たせる要素
    /// </summary>
    /// <param name="hitObject"></param>
    private void CandleHitObject(GameObject hitObject,float chargeTime)
    {
        CandleTakeFire candle = hitObject.GetComponent<CandleTakeFire>();
        if(candle != null)
        {
            candle.TakeFire(chargeTime);
        }
    }
    /// <summary>
    /// 銃弾を撃った時のメソッド、反射弾かどうかで処理が変わる
    /// </summary>
    /// <param name="hitObject">当たったオブジェクト</param>
    private void MirrorTheBullet(GameObject hitObject)
    {
        EnemyMirrorBullet mirror = hitObject.GetComponent<EnemyMirrorBullet>();
        //反射弾だった時の処理
        if (mirror != null)
        {
            mirror.DecBulletHP(_chargeTime, _playerAiming.Direction);
        }
        else //反射弾じゃなかったとき
        {
            if (hitObject.TryGetComponent<SurvivalFinalBossOrb>(out var bossOrb))
            {
                bossOrb.DestroyByPlayerShot();
                return;
            }

            Instantiate(_destroyEffect, hitObject.transform.position, Quaternion.identity);
            EnemyShotBullet bullet = hitObject.GetComponent<EnemyShotBullet>();
            if (bullet != null)
            {
                bullet.DestroyProtocol();
            }
            else
            {
                Destroy(hitObject);
            }
        }
    }

    /// <summary>
    /// 対象オブジェクトがネットワーク上で有効かつ生存しているか検証（Despawn済み・死亡後の死体撃ちRPCを防止）
    /// </summary>
    private bool IsTargetValid(GameObject hitObject, EnemyTakeDamage takeDamage = null)
    {
        if (hitObject == null) return false;

        // 軽量同期モードの雑魚敵は NetworkObject.Spawn() を呼ばないため IsLightweightActive で有効判定
        if (hitObject.TryGetComponent<LightweightEnemyHandle>(out var lwHandle) && lwHandle.IsLightweightActive)
        {
            if (takeDamage == null)
            {
                takeDamage = hitObject.GetComponent<EnemyTakeDamage>();
            }
            return takeDamage == null || !takeDamage.IsDead;
        }

        // ネットワークオブジェクトがすでに Despawn 済み、または破棄中の場合はRPC送信しない
        if (hitObject.TryGetComponent<NetworkObject>(out var netObj) && !netObj.IsSpawned)
        {
            return false;
        }

        if (takeDamage == null)
        {
            takeDamage = hitObject.GetComponent<EnemyTakeDamage>();
        }

        // すでにHP0（死亡演出・Despawn待ちコルーチン中）の敵にはRPC送信しない
        if (takeDamage != null && takeDamage.IsDead)
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// 岩を撃った時のメソッド
    /// </summary>
    /// <param name="hitObject">渡されたオブジェクト</param>
    /// <param name="chargeTime">チャージ時間</param>
    private void StoneBlowAway(GameObject hitObject, float chargeTime)
    {
        if (!IsTargetValid(hitObject)) return;

        SetKnockBackStone stoneBlowAway = hitObject.GetComponent<SetKnockBackStone>();
        if (stoneBlowAway != null)
        {
            //stoneBlowAway.SetDirectionAndForce((Vector2)transform.position, chargeTime,false,false);
            stoneBlowAway.RequestKnockBackServerRpc((Vector2)transform.position, chargeTime, false, false);
        }
    }
    /// <summary>
    /// ボスを撃った時のメソッド
    /// </summary>
    /// <param name="hitObject">ボスのオブジェクト</param>
    /// <param name="chargeTime">チャージ時間</param>
    private void BossHitObject(GameObject hitObject, float chargeTime, bool isCritical)
    {
        BossHP bossHP = hitObject.GetComponent<BossHP>();
        if (!IsTargetValid(hitObject, bossHP)) return;

        PlayerState curState = _stateManager != null ? _stateManager.PlayerState : PlayerState.Normal;
        BossKnockBack knockback = hitObject.GetComponent<BossKnockBack>();
        if (knockback != null)
        {
            knockback.RequestHitServerRpc((Vector2)transform.position, chargeTime, curState, isCritical, curState == PlayerState.Ultimate);
        }
        else if (bossHP != null)
        {
            bossHP.RequestTakeDamageServerRpc(chargeTime, curState);
        }

        PlayLocalHitFeedback(hitObject, chargeTime, curState, isCritical);
    }
    /// <summary>
    /// 盾持ちに当たったときのメソッド
    /// </summary>
    /// <param name="hitObject">盾持ちのオブジェクト</param>
    /// <param name="chargeTime">チャージ時間</param>
    /// <param name="isCritical">クリティカルかどうか</param>
    private void ArmorHitObject(GameObject hitObject, float chargeTime, bool isCritical)
    {
        ArmorTakeDamage armorTakeDamage = hitObject.GetComponent<ArmorTakeDamage>();
        if (!IsTargetValid(hitObject, armorTakeDamage)) return;

        PlayerState curState = _stateManager != null ? _stateManager.PlayerState : PlayerState.Normal;
        ArmorKnockBack armorKnockback = hitObject.GetComponent<ArmorKnockBack>();
        if (armorKnockback != null)
        {
            armorKnockback.RequestHitServerRpc((Vector2)transform.position, chargeTime, curState, isCritical, curState == PlayerState.Ultimate);
        }
        else if (armorTakeDamage != null)
        {
            armorTakeDamage.RequestTakeDamageServerRpc(chargeTime, curState);
        }

        PlayLocalHitFeedback(hitObject, chargeTime, curState, isCritical);
    }

    /// <summary>
    /// ロビー等で他プレイヤーに当たったときのメソッド（ダメージなし・軽いノックバックのみ）
    /// </summary>
    private void PlayerHitObject(PlayerKnockBack targetPlayerKb, float chargeTime, bool isCritical)
    {
        if (targetPlayerKb == null || !targetPlayerKb.IsSpawned) return;

        targetPlayerKb.RequestShotgunKnockBackOwnerRpc((Vector2)transform.position, chargeTime, isCritical);
    }

    /// <summary>
    /// 通常の敵に当たったときのメソッド
    /// </summary>
    /// <param name="hitObject">当たったオブジェクト</param>
    /// <param name="chargeTime">チャージ時間</param>
    private void NormalHitObject(GameObject hitObject, float chargeTime, bool isSpecial)
    {
        EnemyTakeDamage takeDamage = hitObject.GetComponent<EnemyTakeDamage>();
        if (!IsTargetValid(hitObject, takeDamage)) return;

        PlayerState curState = _stateManager != null ? _stateManager.PlayerState : PlayerState.Normal;

        // 軽量同期モードの雑魚敵は 1 回の射撃で当たった全 EnemyId をまとめて 1 パケットで送信する
        if (hitObject.TryGetComponent<LightweightEnemyHandle>(out var lwHandle) && lwHandle.IsLightweightActive)
        {
            _lightweightHitIds.Add(lwHandle.EnemyId);
            PlayLocalHitFeedback(hitObject, chargeTime, curState, isSpecial);
            return;
        }

        EnemyKnockBack knockback = hitObject.GetComponent<EnemyKnockBack>();
        if (knockback != null)
        {
            knockback.RequestHitServerRpc((Vector2)transform.position, chargeTime, curState, isSpecial, curState == PlayerState.Ultimate);
        }
        else if (takeDamage != null)
        {
            takeDamage.RequestTakeDamageServerRpc(chargeTime, curState);
        }

        PlayLocalHitFeedback(hitObject, chargeTime, curState, isSpecial);
    }

    /// <summary>
    /// クライアント側でもヒット瞬間に手応え（ノックバック初速予測・硬直・振動・エフェクト）を感じられるようローカル即時先行再生
    /// </summary>
    private void PlayLocalHitFeedback(GameObject hitObject, float chargeTime, PlayerState curState, bool isCritical)
    {
        if (hitObject == null) return;

        EnemyKnockBack knockback = hitObject.GetComponent<EnemyKnockBack>();
        if (knockback != null)
        {
            knockback.PredictLocalKnockBack((Vector2)transform.position, chargeTime, curState, isCritical, curState == PlayerState.Ultimate);
        }
        else
        {
            EnemyMove enemyMove = hitObject.GetComponent<EnemyMove>();
            if (enemyMove != null)
            {
                enemyMove.OnKnockBackStarted();
            }
        }

        DamageEffect damageEffect = hitObject.GetComponentInChildren<DamageEffect>();
        if (damageEffect != null)
        {
            damageEffect.PlayAnim();
        }

        TrenbleEnemy trenble = hitObject.GetComponent<TrenbleEnemy>();
        if (trenble != null)
        {
            if (isCritical)
            {
                trenble.TrenbleProtocol(0.3f);
            }
            else
            {
                trenble.NormalTrenbleProtocol(0.1f, chargeTime);
            }
        }
    }

    /// <summary>
    /// デバッグ用に当たり判定表示
    /// </summary>
    private void OnDrawGizmos()
    {
        if (_playerAiming == null) return;

        // プレイヤーの位置（このスクリプトがアタッチされてるオブジェクト）
        Vector3 origin = transform.position;

        Vector3 forward = new Vector3(_playerAiming.Direction.x, _playerAiming.Direction.y, 0).normalized;
        // プレイヤーの向き
        float halfAngleRad = Mathf.Deg2Rad * (_viewMaxAngle / 2);

        Vector3 right = Quaternion.Euler(0, 0, 90) * forward; // プレイヤーの右方向

        // 四角形の各頂点
        Vector3 p1 = origin + right * _width;
        Vector3 p2 = origin - right * _width;
        Vector3 p3 = p2 + forward * _range;
        Vector3 p4 = p1 + forward * _range;

        Gizmos.color = new Color(1, 0, 0, 0.4f); // 赤色（半透明）

        // 四角形の線を描く
        Gizmos.DrawLine(p1, p4);
        Gizmos.DrawLine(p4, p3);
        Gizmos.DrawLine(p3, p2);
        Gizmos.DrawLine(p2, p1);
    }
}
