using NUnit.Framework.Constraints;
using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public class PlayerDamageKnockBack : NetworkBehaviour
{
    #region 変数
    private Vector2 _contactNormal = default;

    [Header("吹き飛ぶ力")]
    [SerializeField] private float _force = 2;

    [SerializeField, Header("盾持ちに突撃されたときの吹き飛び")]
    private float _armorRushForce = 5;
    [SerializeField, Header("盾持ちに突撃された時のヒットストップ")]
    private float _armorHitStopTime = 0.2f;

    [SerializeField, Header("ボスのミラーバレットが当たったときの吹き飛び")]
    private float _bossMirrorBulletForce = 3;
    [SerializeField, Header("ボスの必殺技オブジェクト")]
    private GameObject _bossMirrorBullet;

    [SerializeField, Header("ステートを取得")]
    private PlayerStateManager _playerState = default;
    [SerializeField,Header("レバブルのスクリプト")] 
    private ControllerVibelation _viblration = default;
    [SerializeField,Header("コインのスクリプト")]
    private SoulKeep _soulKeep = default;
    [SerializeField,Header("メーターのスクリプト")]
    private SoulMeter _soulMeter = default;
    [SerializeField, Header("ステートチェンジのスクリプト")]
    private InputChangeState _inputChangeState = default;

    [SerializeField, Header("コライダー登録")]
    private CircleCollider2D _collider = default;
    [SerializeField, Header("ダメージエフェクト")]
    private DamageVignett _damageVignette = default;
    [SerializeField, Header("無敵時間")]
    private float _invincibleTime = 0.5f;
    private ScoreData _scoreData = default;

    [SerializeField, Header("プレイヤーのアニメ管理")]
    private PlayerAnimation _playerAnim = default;

    [SerializeField, Header("ダメージを食らったときに落とすコイン")]
    private GameObject _dropCoinObject = default;

    [SerializeField,Header("表の見た目")]
    private SpriteRenderer _frontPlayerSprite = default;

    [SerializeField,Header("裏の見た目")]
    private SpriteRenderer _backPlayerSprite = default;

    [SerializeField,Header("スプライトの表裏を管理するスクリプト")]
    private SpriteDirection _spriteDirection = default;

    //被弾回数
    private int _damageCount = 0;
    public int DamageCount
    {
        get { return _damageCount; }
    }

    //無敵時間中かどうかのフラグ
    private bool _isInvincible = false;
    public bool IsInvincible
    {
        get { return _isInvincible; }
    }

    private bool _isShowingSprite = true;

    private float _originForce = default;//吹き飛ぶ力を保存する

    private bool _isKnockBacking = false; //ノックバック中かを確認する
                                          //HPのスプライト
    private HPSprite _hpSprite = default;
    //効果音のスクリプト
    private SEManager _seManager = default;
    //前のステートを保存
    private PlayerState _oldState = default;

    [SerializeField,Header("リアルタイムでスコアを表示するスクリプト")]
    private RealTimeScoreCircle _scoreCircle = default;

    private PlayerTrenble _trenble = default;

    private PlayerKnockBack _knockBack = default;
    private PlayerSEControlScript _playerSE = default;
    private InputPlayerShot _inputPlayerShot = default;

    // ロビー等でのダメージ・被弾アニメなしの簡易ノックバック用
    private bool _isMildKnockBacking = false;
    private float _mildKnockBackForce = 0f;
    private Vector2 _mildKnockBackDirection = Vector2.zero;

    // --- サバイバルモード用 体力・死亡ネットワーク同期 ---
    private static readonly List<PlayerDamageKnockBack> s_activePlayers = new List<PlayerDamageKnockBack>();
    public static IReadOnlyList<PlayerDamageKnockBack> ActivePlayers => s_activePlayers;
    public static event System.Action OnActivePlayersChanged;
    public static event System.Action<PlayerDamageKnockBack, int, int> OnAnySurvivalHealthChanged;
    public static event System.Action<PlayerDamageKnockBack> OnAnySurvivalPlayerDied;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetSurvivalStaticState()
    {
        s_activePlayers.Clear();
        OnActivePlayersChanged = null;
        OnAnySurvivalHealthChanged = null;
        OnAnySurvivalPlayerDied = null;
    }

    private readonly NetworkVariable<int> _survivalMaxHp = new NetworkVariable<int>(
        100,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private readonly NetworkVariable<int> _survivalCurrentHp = new NetworkVariable<int>(
        100,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private readonly NetworkVariable<bool> _isSurvivalDead = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private PlayerMove _playerMove = default;
    private int _localOfflineHp = 100;
    private int _localOfflineMaxHp = 100;
    private bool _localOfflineDead = false;
    private bool _hasAppliedDeathVisual = false;

    public int SurvivalMaxHp => IsSpawned ? _survivalMaxHp.Value : _localOfflineMaxHp;
    public int SurvivalCurrentHp => IsSpawned ? _survivalCurrentHp.Value : _localOfflineHp;
    public bool IsSurvivalDead => IsSpawned ? _isSurvivalDead.Value : _localOfflineDead;

    public static bool IsSurvivalHealthModeActive =>
        SurvivalModeManager.Instance != null && SurvivalModeManager.Instance.EnablePlayerHealth;
    #endregion

    #region 定数

    private readonly string ENEMYBULLETTAGNAME = "EnemyBullet";//敵のタグの名前
    private readonly string FALLHOLETAGNAME = "Hole"; //落とし穴のタグ
    private readonly string SEMANAGERTAGNAME = "SEManager";//SEManagerのタグの名前
    private readonly string STONETAGNAME = "Stone";//岩のタグの名前
    private readonly string BOMBTAGNAME = "Bomb";//爆弾のタグの名前
    private readonly string MIRRORBULLETTAGNAME = "MirrorBullet"; //反射弾のタグの名前
    private readonly string MEDIUMARMORTAGNAME = "MediumArmor";//中ボスのタグの名前
    private readonly string HPSPRITETAGNAME = "HPSprite"; //HPのスプライト管理するタグの名前
    private readonly string SCOREDATA = "WaveScore";
    private readonly string WALL_TAG_NAME = "Wall";
    #endregion

    private Coroutine _hitStopCoroutine = null;
    private bool IsLocalControl => IsOwner || !IsSpawned;

    private void Start()
    {
        //タグで探して登録
        var seObj = GameObject.FindWithTag(SEMANAGERTAGNAME);
        if (seObj != null) _seManager = seObj.GetComponent<SEManager>();

        var hpObj = GameObject.FindWithTag(HPSPRITETAGNAME);
        if (hpObj != null) _hpSprite = hpObj.GetComponent<HPSprite>();

        _knockBack = GetComponent<PlayerKnockBack>();
        _playerSE = GetComponent<PlayerSEControlScript>();
        _inputPlayerShot = GetComponent<InputPlayerShot>();
        _playerMove = GetComponent<PlayerMove>();
        _trenble = GetComponent<PlayerTrenble>();
        _originForce = _force; //最初のforceを保存

        RegisterActivePlayer();
        if (!IsSpawned && IsSurvivalHealthModeActive)
        {
            _localOfflineMaxHp = SurvivalModeManager.Instance.MaxPlayerHealth;
            _localOfflineHp = _localOfflineMaxHp;
            _localOfflineDead = false;
        }

        GameObject score = GameObject.FindWithTag(SCOREDATA);
        if (score != null)
        {
            _scoreData = score.GetComponent<ScoreData>();
        }

        TryFindUIComponents();
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        RegisterActivePlayer();

        _survivalCurrentHp.OnValueChanged -= HandleSurvivalHpChanged;
        _survivalCurrentHp.OnValueChanged += HandleSurvivalHpChanged;
        _survivalMaxHp.OnValueChanged -= HandleSurvivalMaxHpChanged;
        _survivalMaxHp.OnValueChanged += HandleSurvivalMaxHpChanged;
        _isSurvivalDead.OnValueChanged -= HandleSurvivalDeadChanged;
        _isSurvivalDead.OnValueChanged += HandleSurvivalDeadChanged;

        if (IsServer && IsSurvivalHealthModeActive)
        {
            InitializeSurvivalHealthServer(SurvivalModeManager.Instance.MaxPlayerHealth);
        }

        if (_isSurvivalDead.Value)
        {
            ApplySurvivalDeathVisualAndLock(true);
        }

        OnAnySurvivalHealthChanged?.Invoke(this, SurvivalCurrentHp, SurvivalMaxHp);
    }

    public override void OnNetworkDespawn()
    {
        _survivalCurrentHp.OnValueChanged -= HandleSurvivalHpChanged;
        _survivalMaxHp.OnValueChanged -= HandleSurvivalMaxHpChanged;
        _isSurvivalDead.OnValueChanged -= HandleSurvivalDeadChanged;
        UnregisterActivePlayer();
        base.OnNetworkDespawn();
    }

    public override void OnDestroy()
    {
        UnregisterActivePlayer();
        base.OnDestroy();
    }

    private void RegisterActivePlayer()
    {
        if (!s_activePlayers.Contains(this))
        {
            s_activePlayers.Add(this);
            OnActivePlayersChanged?.Invoke();
        }
    }

    private void UnregisterActivePlayer()
    {
        if (s_activePlayers.Remove(this))
        {
            OnActivePlayersChanged?.Invoke();
        }
    }

    /// <summary>
    /// サーバー側でサバイバルモード用の最大体力・現在体力を初期化する。
    /// </summary>
    public void InitializeSurvivalHealthServer(int maxHp)
    {
        int clampedMax = Mathf.Max(1, maxHp);
        _localOfflineMaxHp = clampedMax;
        _localOfflineHp = clampedMax;
        _localOfflineDead = false;

        if (IsSpawned && IsServer)
        {
            _survivalMaxHp.Value = clampedMax;
            _survivalCurrentHp.Value = clampedMax;
            _isSurvivalDead.Value = false;
        }

        OnAnySurvivalHealthChanged?.Invoke(this, SurvivalCurrentHp, SurvivalMaxHp);
    }

    private void HandleSurvivalHpChanged(int previousValue, int newValue)
    {
        OnAnySurvivalHealthChanged?.Invoke(this, newValue, SurvivalMaxHp);
    }

    private void HandleSurvivalMaxHpChanged(int previousValue, int newValue)
    {
        OnAnySurvivalHealthChanged?.Invoke(this, SurvivalCurrentHp, newValue);
    }

    private void HandleSurvivalDeadChanged(bool previousValue, bool newValue)
    {
        if (newValue)
        {
            ApplySurvivalDeathVisualAndLock(true);
            OnAnySurvivalPlayerDied?.Invoke(this);
        }
    }

    [ServerRpc]
    private void RequestSurvivalDamageServerRpc(int damageAmount)
    {
        ApplySurvivalDamageServer(damageAmount);
    }

    private void ApplySurvivalDamageServer(int damageAmount)
    {
        if (!IsSurvivalHealthModeActive) return;

        int damage = Mathf.Max(1, damageAmount);

        if (IsSpawned)
        {
            if (!IsServer || _isSurvivalDead.Value) return;

            int nextHp = Mathf.Max(0, _survivalCurrentHp.Value - damage);
            _survivalCurrentHp.Value = nextHp;

            if (nextHp <= 0 && !_isSurvivalDead.Value)
            {
                _isSurvivalDead.Value = true;
            }
        }
        else
        {
            if (_localOfflineDead) return;
            _localOfflineHp = Mathf.Max(0, _localOfflineHp - damage);
            OnAnySurvivalHealthChanged?.Invoke(this, _localOfflineHp, _localOfflineMaxHp);

            if (_localOfflineHp <= 0)
            {
                _localOfflineDead = true;
                ApplySurvivalDeathVisualAndLock(true);
                OnAnySurvivalPlayerDied?.Invoke(this);
            }
        }
    }

    private void ApplySurvivalDeathVisualAndLock(bool isDead)
    {
        if (!isDead || _hasAppliedDeathVisual) return;
        _hasAppliedDeathVisual = true;

        _isKnockBacking = false;
        _isInvincible = false;
        _force = 0f;

        if (_playerMove == null) _playerMove = GetComponent<PlayerMove>();
        if (_inputPlayerShot == null) _inputPlayerShot = GetComponent<InputPlayerShot>();

        _playerMove?.DeathMethod();
        if (_inputPlayerShot != null)
        {
            _inputPlayerShot.CancelCharge();
            _inputPlayerShot.DeathMethod();
        }

        if (_collider != null)
        {
            _collider.enabled = false;
        }

        Color deadTint = new Color(0.42f, 0.42f, 0.42f, 0.55f);
        if (_frontPlayerSprite != null) _frontPlayerSprite.color = deadTint;
        if (_backPlayerSprite != null) _backPlayerSprite.color = deadTint;
    }

    /// <summary>
    /// HUD UIコンポーネントを安全に探索（ゲーム開始後にアクティブ化されるため遅延取得に対応）
    /// </summary>
    private void TryFindUIComponents()
    {
        if (_soulMeter == null)
        {
            var bottle = GameObject.Find("Soul_Bottle");
            if (bottle != null) _soulMeter = bottle.GetComponent<SoulMeter>();
        }
        if (_damageVignette == null)
        {
            var postManager = GameObject.Find("PostManager");
            if (postManager != null) _damageVignette = postManager.GetComponent<DamageVignett>();
        }
        if (_scoreCircle == null)
        {
            var rankGage = GameObject.Find("RankGage");
            if (rankGage != null) _scoreCircle = rankGage.GetComponent<RealTimeScoreCircle>();
        }
    }

    private void OnCollisionEnter2D(Collision2D collision)
    {
        if (!IsLocalControl || MP_GameManager.Instance == null) return;
        if (collision.gameObject.CompareTag(STONETAGNAME))
        {
            return;
        }
        else if (collision.gameObject.CompareTag(BOMBTAGNAME))
        {
            return;
        }
        else if (collision.gameObject.CompareTag(WALL_TAG_NAME))
        {
            return;
        }
        else if (collision.gameObject.CompareTag("Rock"))
        {
            return;
        }else if (collision.gameObject.CompareTag("Player"))
        {
            return;
        }
        else if (collision.gameObject.CompareTag("Candle"))
        {
            return;
        }
        else if (collision.gameObject.CompareTag(MIRRORBULLETTAGNAME))
        {
            //吹き飛ぶ方向のメソッド呼び出し
            TriggerKnockBack(_contactNormal, _force, collision.gameObject, EnemyAttackType.MirrorBullet);
            //ダメージのレバブルを設定
            if (_viblration != null) _viblration.ViblartionSettingLeftAndRight((Vector2)collision.gameObject.transform.position);
            //ぶつかってきた銃弾を削除
            EnemyShotBullet bullet = collision.gameObject.GetComponent<EnemyShotBullet>();
            if (bullet != null)
            {
                bullet.DestroyProtocol();
            }
            else
            {
                Destroy(collision.gameObject);
            }
        }
        else if (collision.gameObject.CompareTag(ENEMYBULLETTAGNAME))
        {
            //吹き飛ぶ方向のメソッド呼び出し
            TriggerKnockBack(_contactNormal, _force, collision.gameObject, EnemyAttackType.EnemyBullet);
            //ダメージのレバブルを設定
            if (_viblration != null) _viblration.ViblartionSettingLeftAndRight((Vector2)collision.gameObject.transform.position);
            //ぶつかってきた銃弾を削除
            EnemyShotBullet bullet = collision.gameObject.GetComponent<EnemyShotBullet>();
            if (bullet != null)
            {
                bullet.DestroyProtocol();
            }
            else
            {
                Destroy(collision.gameObject);
            }
        }
        else if (collision.gameObject.CompareTag(MEDIUMARMORTAGNAME))
        {
            GameObject armor = collision.gameObject;
            ArmorMove armorMove = armor.GetComponent<ArmorMove>();
            if (armorMove != null && armorMove.InitState == ArmorState.Rush)
            {
                //ぶつかってきた方向を代入
                _contactNormal = collision.contacts != null && collision.contacts.Length > 0 ? collision.contacts[0].normal : Vector2.up;
                if (_hitStopCoroutine != null) StopCoroutine(_hitStopCoroutine);
                _hitStopCoroutine = StartCoroutine(HitStop(collision, _contactNormal));
                //ダメージのレバブルを設定
                if (_viblration != null) _viblration.ViblartionSettingLeftAndRight((Vector2)collision.gameObject.transform.position);
            }
            else
            {
                //ぶつかってきた方向を代入
                _contactNormal = collision.contacts != null && collision.contacts.Length > 0 ? collision.contacts[0].normal : Vector2.up;
                //吹き飛ぶ方向のメソッド呼び出し
                TriggerKnockBack(_contactNormal, _force, collision.gameObject, EnemyAttackType.MediumBossContact);
                //ダメージのレバブルを設定
                if (_viblration != null) _viblration.ViblartionSettingLeftAndRight((Vector2)collision.gameObject.transform.position);
            }
        }
        else
        {
            //ぶつかってきた方向を代入
            _contactNormal = collision.contacts != null && collision.contacts.Length > 0 ? collision.contacts[0].normal : Vector2.up;
            //吹き飛ぶ方向のメソッド呼び出し
            TriggerKnockBack(_contactNormal, _force, collision.gameObject);
            //ダメージのレバブルを設定
            if (_viblration != null) _viblration.ViblartionSettingLeftAndRight((Vector2)collision.gameObject.transform.position);
        }
    }

    private IEnumerator HitStop(Collision2D collision,Vector3 direction)
    {
        if (_trenble != null) _trenble.RushTrenble();
        yield return new WaitForSecondsRealtime(_armorHitStopTime);
        TriggerKnockBack(direction, _armorRushForce, collision != null ? collision.gameObject : null, EnemyAttackType.MediumBossRush);
        _hitStopCoroutine = null;
        //ダメージのレバブルを設定
        if (_viblration != null && collision != null)
        {
            _viblration.ViblartionSettingLeftAndRight((Vector2)collision.gameObject.transform.position);
        }
    }

    /// <summary>
    /// ローカルでのノックバック実行＋サーバーへの同期要求
    /// </summary>
    private void TriggerKnockBack(Vector3 direction, float power, GameObject collision, EnemyAttackType attackTypeHint = EnemyAttackType.NormalContact)
    {
        // ローカル画面でのノックバック実行（SetDirection 内で必要に応じて ServerRpc を送信)
        SetDirection(direction, power, collision, attackTypeHint);
    }

    /// <summary>
    /// サーバー側でもプレイヤーを吹き飛ばして NetworkTransform の同期ズレを防ぐ RPC
    /// </summary>
    [ServerRpc]
    private void SyncKnockBackServerRpc(Vector3 direction, float power)
    {
        _isKnockBacking = true;
        _contactNormal = direction;

        float powValue = Mathf.Pow(power, 5f);
        _force = Mathf.Lerp(3, powValue, 0.5f);

        if (_playerState != null)
        {
            _playerState.DamageKnockBackState();
        }
    }

    /// <summary>
    /// サーバー側で敵の爆発等が命中した際、対象プレイヤーのOwner端末へ確実に被弾ノックバックを適用する
    /// </summary>
    public void ApplyServerExplosionHit(Vector3 direction, float power)
    {
        if (IsOwner || !IsSpawned)
        {
            SetDirection(direction, power, null, EnemyAttackType.Explosion);
        }
        else if (IsServer)
        {
            TakeDamageOwnerRpc(direction, power);
        }
    }

    [Rpc(SendTo.Owner)]
    private void TakeDamageOwnerRpc(Vector3 direction, float power)
    {
        SetDirection(direction, power, null, EnemyAttackType.Explosion);
    }

    /// <summary>
    /// サーバー側で敵の弾や爆発がクライアントに命中した際、クライアント実機上でダメージ処理を実行させるRPC
    /// </summary>
    [ClientRpc]
    private void TakeDamageClientRpc(Vector3 direction, float power)
    {
        if (!IsOwner) return; // 所有権を持つクライアント端末でのみ実行
        SetDirection(direction, power, null, EnemyAttackType.Explosion);
    }

    /// <summary>
    /// ダメージ演出のコルーチン
    /// </summary>
    /// <returns>無敵時間待ってから無敵解除</returns>
    public IEnumerator DamagePerformance()
    {
        try
        {
            // 自機（IsOwner）以外なら画面被弾エフェクトやHP減少を実行しない
            if (!IsOwner) yield break;

            _damageCount++;
            if (_knockBack != null)
            {
                _knockBack.TakeDamage();
            }
            
            // プレイヤー被ダメージ音の再生
            if (_playerSE != null)
            {
                _playerSE.PlayDamageSE();
            }
            else if (_seManager != null)
            {
                _seManager.PlayEnemyDamageSound();
            }

            // 金を落とす音を再生
            if (_seManager != null)
            {
                _seManager.PlayMoneyDropSound();
            }

            TryFindUIComponents();

            if (_damageVignette != null)
            {
                _damageVignette.Damage();
            }

            if (_hpSprite != null)
            {
                _hpSprite.ReduceHP();
            }

            if (_scoreData != null)
            {
                _scoreData.TakeDamageCountPlus();
            }

            if (_trenble != null)
            {
                _trenble.DamageTrenble();
            }

            // コインのドロップ情報通知・スポーン
            if (IsServer)
            {
                SpawnCoinsServer();
            }
            else
            {
                RequestSpawnCoinsServerRpc();
            }

            yield return new WaitForSecondsRealtime(_invincibleTime);
        }
        finally
        {
            // 何らかの例外が発生した場合でも確実に無敵状態を解除する
            _isInvincible = false;
            this.gameObject.layer = 8;
            if (_spriteDirection != null)
            {
                switch (_spriteDirection.IsFront)
                {
                    case true:
                        if (_frontPlayerSprite != null) _frontPlayerSprite.enabled = true;
                        break;

                    case false:
                        if (_backPlayerSprite != null) _backPlayerSprite.enabled = true;
                        break;
                }
            }
            else
            {
                if (_frontPlayerSprite != null) _frontPlayerSprite.enabled = true;
                if (_backPlayerSprite != null) _backPlayerSprite.enabled = true;
            }
        }
    }

    [ServerRpc]
    private void RequestSpawnCoinsServerRpc()
    {
        SpawnCoinsServer();
    }

    /// <summary>
    /// サーバー側でコインを生成・スポーンする実体処理
    /// </summary>
    private void SpawnCoinsServer()
    {
        if (_soulKeep == null)
        {
            _soulKeep = GetComponent<SoulKeep>();
        }
        if (_soulKeep == null) return;

        int soul = _soulKeep.UseFullSoul;
        int stock = _soulKeep.VStock;
        int dropCoinCount = 0;

        if (soul == 0 && stock > 0)
        {
            dropCoinCount = 10;
            _soulKeep.ReduceVStock();
        }
        else
        {
            dropCoinCount = soul;
            _soulKeep.ReduceCoin();
        }

        if (_dropCoinObject == null) return;

        for (int i = 0; i < dropCoinCount; i++)
        {
            GameObject coin = Instantiate(_dropCoinObject, transform.position, Quaternion.identity);
            NetworkObject netObj = coin.GetComponent<NetworkObject>();
            if (netObj != null)
            {
                netObj.Spawn(); // スポーンするだけで MoveCoin.cs の OnNetworkSpawn() が自動発火する
            }
        }
    }

    /// <summary>
    /// 壁にぶつかった時に力を0にする
    /// </summary>
    public void CollisionWall()
    {
        _force = 0;
        _mildKnockBackForce = 0f;
        _isMildKnockBacking = false;
    }

    /// <summary>
    /// 被弾回数をリセット
    /// </summary>
    public void ResetDamageCount()
    {
        _damageCount = 0;
    }

    public void SetWarpDirection(Vector2 direction)
    {
        _contactNormal = direction;
    }

    /// <summary>
    /// ロビー等で他プレイヤーのショットガンを受けた際のダメージなしノックバック要求（Owner権限で実行）
    /// </summary>
    [Rpc(SendTo.Owner)]
    public void RequestShotgunKnockBackOwnerRpc(Vector2 shooterPos, float chargeTime, bool isCritical)
    {
        ApplyShotgunKnockBackLocal(shooterPos, chargeTime, isCritical);
    }

    /// <summary>
    /// ダメージや無敵・被弾アニメーションを伴わず、チャージ度合いに応じて軽く押し出すノックバックを適用する
    /// </summary>
    public void ApplyShotgunKnockBackLocal(Vector2 shooterPos, float chargeTime, bool isCritical)
    {
        if (!IsLocalControl) return;
        if (_playerState != null && _playerState.PlayerState == PlayerState.Fall) return;

        Vector2 diff = (Vector2)transform.position - shooterPos;
        _mildKnockBackDirection = diff.sqrMagnitude > 0.0001f ? diff.normalized : Vector2.right;

        float chargeRatio = Mathf.Clamp01(chargeTime / 2f);
        _mildKnockBackForce = isCritical ? 11.0f : Mathf.Lerp(4.0f, 9.0f, chargeRatio);
        _isMildKnockBacking = true;
    }

    /// <summary>
    /// 爆発でノックバックするスクリプト
    /// </summary>
    /// <param name="direction">吹き飛ぶ方向</param>
    /// <param name="power">吹き飛ぶ力</param>
    public void SetDirection(Vector3 direction, float power, GameObject collision, EnemyAttackType attackTypeHint = EnemyAttackType.NormalContact)
    {
        // サーバー上で、このプレイヤーのオーナーがリモートクライアントの場合、
        // そのクライアント実機へ被ダメージ命令を送信する
        // マルチプレイ時、自機（所有権を持つローカルプレイヤー）のみ被弾処理を行う
        // （クライアント側で避けたのにサーバー側の遅延判定で被弾するゴーストヒットを防止）
        if (!IsOwner && IsSpawned)
        {
            return;
        }

        // サバイバルモードで既に体力0（死亡）なら被弾・ノックバックを行わない
        if (IsSurvivalHealthModeActive && IsSurvivalDead)
        {
            return;
        }

        // クライアント側で被弾した場合、サーバー側の位置同期のためにノックバックを通知
        if (IsSpawned && !IsServer)
        {
            SyncKnockBackServerRpc(direction, power);
        }

        //無敵時間中は実行しない
        if (_isInvincible)
        {
            return;
        }
        //無敵判定のフラグをON
        _isInvincible = true;
        this.gameObject.layer = 10;

        // サバイバルモード（HP制有効時）は敵の種類・攻撃に応じたダメージをサーバー権限で減算
        if (IsSurvivalHealthModeActive)
        {
            int damageAmount = SurvivalDamageResolver.ResolveDamage(
                collision,
                attackTypeHint,
                SurvivalModeManager.Instance.DamageTable);
            if (!IsSpawned || IsServer)
            {
                ApplySurvivalDamageServer(damageAmount);
            }
            else
            {
                RequestSurvivalDamageServerRpc(damageAmount);
            }
        }

        // チャージ中だった場合は即座にキャンセル
        if (_inputPlayerShot != null)
        {
            _inputPlayerShot.CancelCharge();
        }

        //ダメージの演出コルーチン呼び出し
        StartCoroutine(DamagePerformance());

        Vector2 colPos = collision != null ? (Vector2)collision.transform.position : (Vector2)transform.position;

        //ノックバック中でなければ処理
        if (!_isKnockBacking)
        {
            //前のステートを保存（既にDamageKnockBackでない場合のみ）
            if (_playerState != null && _playerState.PlayerState != PlayerState.DamageKnockBack)
            {
                _oldState = _playerState.PlayerState;
            }
            if (IsOwner && _playerState != null)
            {
                _playerState.DamageKnockBackState();
            }
            //ノックバックのフラグをON
            _isKnockBacking = true;
            //チャージ時間の乗を求める
            float powValue = Mathf.Pow(power, 5f);
            //最低1からpowValueまでの間で線形補正を行い、チャージ値ごとの吹き飛ばしをなめらかに
            _force = Mathf.Lerp(3, powValue, 0.5f);
            _contactNormal = direction;
            if (_viblration != null) _viblration.ViblartionSettingLeftAndRight(colPos);
            //見てる方向と反対方向に力を加える
        }
        else
        {
            //前のステートを保存（既にDamageKnockBackでない場合のみ）
            if (_playerState != null && _playerState.PlayerState != PlayerState.DamageKnockBack)
            {
                _oldState = _playerState.PlayerState;
            }
            if (IsOwner && _playerState != null)
            {
                _playerState.DamageKnockBackState();
            }
            //ノックバックのフラグをON
            _isKnockBacking = true;
            //乗算しないように強制的に1の力を与える
            _force = 1;
            //ランダムな方向を生成
            Vector2 randomOffset = Random.insideUnitCircle.normalized * 0.2f;
            //次に吹き飛ぶ方向を設定
            Vector2 newDirection = ((Vector2)direction + randomOffset).normalized;
            //代入
            _contactNormal = newDirection;
        }
    }

    /// <summary>
    /// 落下中に吹き飛ばないように力をリセット
    /// </summary>
    public void Fall()
    {
        if (_hitStopCoroutine != null)
        {
            StopCoroutine(_hitStopCoroutine);
            _hitStopCoroutine = null;
        }
        if (_inputPlayerShot != null)
        {
            _inputPlayerShot.CancelCharge();
        }
        _force = 0;
        _isKnockBacking = false;
        _mildKnockBackForce = 0f;
        _isMildKnockBacking = false;
    }

    /// <summary>
    /// 吹き飛びの力をリセットして元の値に戻す
    /// </summary>
    public void ResetForce()
    {
        if (_hitStopCoroutine != null)
        {
            StopCoroutine(_hitStopCoroutine);
            _hitStopCoroutine = null;
        }
        _force = 0f;
        _isKnockBacking = false;
        _mildKnockBackForce = 0f;
        _isMildKnockBacking = false;
    }

    private void FixedUpdate()
    {
        //落下中は処理を行わない
        if (_playerState.PlayerState == PlayerState.Fall)
        {
            return;
        }
        // ロビー等でのダメージ・被弾アニメなしの簡易ノックバック
        if (_isMildKnockBacking)
        {
            transform.position += (Vector3)_mildKnockBackDirection * _mildKnockBackForce * Time.fixedDeltaTime;
            _mildKnockBackForce -= 28f * Time.fixedDeltaTime;
            if (_mildKnockBackForce <= 0f)
            {
                _mildKnockBackForce = 0f;
                _isMildKnockBacking = false;
            }
        }
        //ノックバック中だったら処理
        if (_isKnockBacking)
        {
            _playerAnim.KnockBack();
            //吹き飛び方向に移動させる
            transform.position += (Vector3)_contactNormal * _force * Time.fixedDeltaTime;
            //ステートをダメージノックバックにする
            if (IsLocalControl)
            {
                _playerState.DamageKnockBackState();
            }
            //吹き飛び力を減算
            _force -= 25f * Time.fixedDeltaTime;
            //吹き飛びが0以下になったら実行
            if (_force <= 0)
            {
                _playerAnim.Wait();
                //力を最初のやつにリセット
                _force = _originForce;
                //ノックバックのフラグをOFFにする
                _isKnockBacking = false;
                if (IsLocalControl)
                {
                    //前のステートがウルトだった場合実行
                    if (_oldState == PlayerState.Ultimate)
                    {
                        //所有してるコインがウルトの必要枚数を下回ってるかどうか確認
                        if (_soulKeep.VStock <= 0)
                        {
                            //ステートをノーマルに変更
                            _playerState.NormalState();
                            _inputChangeState.ToNormalAnimation();
                        }
                        else
                        {
                            //ウルトを継続
                            _playerState.UltimateState();
                        }
                    }
                    else
                    {
                        //前のステートがウルト以外だったらステートをノーマル継続
                        _playerState.NormalState();
                        _inputChangeState.ToNormalAnimation();
                    }
                }
            }
        }

        if (_isInvincible)
        {
            _isShowingSprite = !_isShowingSprite;
            switch (_spriteDirection.IsFront)
            {
                case true:
                    _frontPlayerSprite.enabled = _isShowingSprite;
                    break;

                case false:
                    _backPlayerSprite.enabled = _isShowingSprite;
                    break;
            }
        }
    }
}
