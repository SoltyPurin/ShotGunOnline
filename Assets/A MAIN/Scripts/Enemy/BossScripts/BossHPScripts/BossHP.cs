using System;
using System.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// ボスの受けたダメージを管理するメソッド
/// </summary>
[RequireComponent(typeof(BossStateManagement))]
public class BossHP : EnemyTakeDamage
{
    #region[変数名]
    //---GameObject,Script,Animator等---------------------------------
    [SerializeField, Header("死亡時のムービー")]
    private GameObject _deathTimeline = default;

    [SerializeField, Header("影")]
    private GameObject _shadow = default;

    [SerializeField, Header("発光処理")]
    private HitFlash _hitFlash = default;

    [SerializeField, Header("BossのState管理のスクリプト")]
    private BossStateManagement _stateManagement = default;

    private BossJumpAtack _jumpAtack = default;
    private BossMachPunch _machPunch = default;

    [SerializeField, Header("雑魚敵召喚のスクリプト")]
    private SummonEnemy _summonEnemy = default;

    [SerializeField, Header("ボスの攻撃用アニメーション")]
    private BossAnimeManager _animeManager = default;

    [SerializeField, Header("BossのAnimator")]
    private Animator _bossAnimator = default;

    [SerializeField, Header("コライダー登録")]
    private CircleCollider2D _collider = default;

    private GameObject[] _enemyObjects = default;
    private GameObject[] _enemyObjects2 = default;
    private GameObject _bossHPGage = default;
    [SerializeField]
    private GameObject _bossEffects = default;

    private PlayBossDeadExplosion _deathExplosion = default;
    private BossHPGageAnimeCon _hPGageAnimeCon = default;

    //---int,floatなどの数値---------------------------------
    [SerializeField, Header("必殺技のダメージ")]
    protected float _ultMultiplier = 1500;

    [SerializeField, Header("落下のダメージ")]
    private int _fallDamage = 1000;

    [SerializeField, Header("岩にぶつかった時のダメージ")]
    private int _stoneDamage = 700;

    public float BossHPVariable
    {
        get { return _enemyHP.Value; }
    }

    private float _firstHP = default;
    private float _halfFirstHP = default;


    //---bool------------------------------------------------
    internal bool _secondForm = false;
    internal bool _isInvincible = true;
    private bool _isAnimeGot = false;

    public event Action<bool> IsBossDead;

    #endregion

    private void Awake()
    {
        if (TryGetComponent<Unity.Netcode.Components.NetworkTransform>(out var netTrans))
        {
            netTrans.UseUnreliableDeltas = true;
        }
    }

    public override void Start()
    {
        base.Start();

        _jumpAtack = GetComponent<BossJumpAtack>();
        _machPunch = GetComponent<BossMachPunch>();

        Scene currentScene = SceneManager.GetActiveScene();

        SetMaxHP(JsonSaver.Instance.EnemyJson.BossHP);
        _firstHP = Mathf.RoundToInt(_maxHP.Value);
        _halfFirstHP = _firstHP / 2;

        _isInvincible = false;
    }

    private void FixedUpdate()
    {
        bool isHPhalf = (_halfFirstHP >= _enemyHP.Value) && (_enemyHP.Value > 0);
        bool isStopState = (_stateManagement._currentState == BossStateManagement.BossState.Stop);


        if (isHPhalf && !_secondForm && isStopState)
        {
            _secondForm = true;
        }

        if (!_isAnimeGot)
        {
            _bossHPGage = GameObject.FindGameObjectWithTag("BossHPGageUI");
            if (_bossHPGage != null)
            {
                _hPGageAnimeCon = _bossHPGage.GetComponent<BossHPGageAnimeCon>();
                _isAnimeGot = true;
            }
        }
        else
        {
            return;
        }

    }

    public override void SetMirrorDamage(float chargeTime)
    {
        if (!IsServer || _isDead) return;

        BossTakeDamageEffectClientRpc();
        float damage = chargeTime * _damageMultiplier;
        damage = Mathf.Max(damage, _minDamage);
        _enemyHP.Value = (_enemyHP.Value - (int)damage);
        if (_playTheSEManager != null) _playTheSEManager.PlayEnemyDamageSound();
        if (_enemyHP.Value <= 0)
        {
            DeadBossProcess(true);
        }
    }
    public override void SetTakeDamege(float chargeTime, PlayerState state)
    {
        if (!IsServer || _isDead) return;
        if (_isInvincible) return;

        BossTakeDamageEffectClientRpc();

        float damage = (state == PlayerState.Ultimate) ? _ultMultiplier : Mathf.Max(chargeTime * _damageMultiplier, _minDamage);
        if (state != PlayerState.Ultimate && SurvivalModeManager.Instance != null && _lastAttackerPlayer != null)
        {
            damage *= SurvivalModeManager.Instance.GetPlayerAttackMultiplier(_lastAttackerPlayer, EnemyType.Boss);
        }
        _enemyHP.Value = (_enemyHP.Value - (int)damage);

        if (_enemyHP.Value <= 0)
        {
            DeadBossProcess(true);
        }
    }

    public override void ApplySurvivalSkillDamageServer(float rawDamage, ulong attackerClientId)
    {
        if (!IsServer || _isDead || _isInvincible || rawDamage <= 0f) return;

        ResolveAttacker(attackerClientId);
        BossTakeDamageEffectClientRpc();

        int dmg = Mathf.Max(1, Mathf.RoundToInt(rawDamage));
        _enemyHP.Value = _enemyHP.Value - dmg;
        if (_hpUI != null) _hpUI.UpdateHP(_enemyHP.Value);
        if (_playTheSEManager != null) _playTheSEManager.PlayEnemyDamageSound();

        if (_enemyHP.Value <= 0)
        {
            DeadBossProcess(true);
        }
    }


    [ClientRpc(Delivery = RpcDelivery.Unreliable)]
    private void BossTakeDamageEffectClientRpc()
    {
        if (_isDead) return;
        if (_damageAnimator != null) _damageAnimator.SetTrigger("Damage");
        if (_hitFlash != null) _hitFlash.DoFlash();
        if (_hPGageAnimeCon != null)
        {
            _hPGageAnimeCon.HitGageAnime();
        }
        else if (_bossHPGage != null)
        {
            _hPGageAnimeCon = _bossHPGage.GetComponent<BossHPGageAnimeCon>();
            if (_hPGageAnimeCon != null) _hPGageAnimeCon.HitGageAnime();
        }
    }
    public override void FallDamage()
    {
        if (!IsServer || _isDead) return;

        if (_collider != null) _collider.isTrigger = true;
        if (_enemyMove != null) _enemyMove.EnemyState = EnemyState.fall;
        _enemyHP.Value -= _fallDamage;
        if (_enemyHP.Value <= 0)
        {
            DeadBossProcess(true);
            return;
        }
        if (this.gameObject.activeInHierarchy)
        {
            if (_playTheSEManager != null) _playTheSEManager.PlayDropSound();
            StartCoroutine(ReturnStage());
        }
    }

    private IEnumerator ReturnStage()
    {
        yield return new WaitForSeconds(2);
        _collider.isTrigger = false;
        _enemyMove.EnemyState = EnemyState.move;
    }

    public override void SetExplosionDamgage(float chargeTime)
    {
        if (!IsServer || _isDead) return;

        float damage = _explosionMultiplier;
        _enemyHP.Value = (_enemyHP.Value - (int)damage);

        if (_enemyHP.Value <= 0)
        {
            DeadBossProcess(true);
        }
    }


    private void SafeDespawnOrDestroy(GameObject target)
    {
        if (target == null) return;
        if (target.TryGetComponent<LightweightEnemyHandle>(out var lwHandle) && lwHandle.IsLightweightActive)
        {
            if (IsServer)
            {
                EnemySyncManager.ReportEnemyDeathServer(lwHandle, playMoneySound: false, isRoadKill: false, isFall: false);
            }
            Destroy(target);
            return;
        }
        if (target.TryGetComponent<NetworkObject>(out var netObj) && netObj.IsSpawned)
        {
            if (IsServer)
            {
                netObj.Despawn(true);
            }
        }
        else
        {
            Destroy(target);
        }
    }

    public override IEnumerator DeathProtocol(float chargeTime)
    {
        if(_coinKeep == null)
        {
            AssurePlayerReference();
        }
        float timeLeftUntilDeath = chargeTime / _deathTimeMultiplier;
        yield return new WaitForSeconds(timeLeftUntilDeath);
        if (_playTheSEManager != null) _playTheSEManager.PlayBossDeathSound();
        if (_coinKeep != null) _coinKeep.AdditionCoin();
        _enemyObjects = GameObject.FindGameObjectsWithTag("Enemy");
        _enemyObjects2 = GameObject.FindGameObjectsWithTag("Armor");
        foreach (GameObject enemy in _enemyObjects)
        {
            SafeDespawnOrDestroy(enemy);
        }
        foreach (GameObject enemy2 in _enemyObjects2)
        {
            SafeDespawnOrDestroy(enemy2);
        }
        DeathObjectClientRpc();
        GetComponent<BossStateManagement>().SetBossState(BossStateManagement.BossState.Death);

        if (IsServer && SurvivalModeManager.Instance != null)
        {
            GameObject attacker = _lastAttackerPlayer != null ? _lastAttackerPlayer : GetTargetPlayer();
            Vector3 safeDropPos = GetSafeExpDropPositionServer();
            SurvivalModeManager.Instance.RecordPlayerKillServer(attacker, gameObject, safeDropPos, EnemyType.Boss);
            SurvivalModeManager.Instance.SpawnExpSoulServer(safeDropPos, EnemyType.Boss);
        }

        FreezeWatchdogLogger.Checkpoint("BossHP.DeathProtocol: Despawn 直前");
        // ネットワークオブジェクトの場合は Despawn、ローカルの場合は Destroy
        if (NetworkObject != null && NetworkObject.IsSpawned)
        {
            NetworkObject.Despawn(true);
        }
        else
        {
            Destroy(gameObject);
        }
        FreezeWatchdogLogger.Checkpoint("BossHP.DeathProtocol: 完了");
    }

    [ClientRpc]
    private void DeathObjectClientRpc()
    {
        GameObject expMgr = GameObject.FindWithTag("ExplosionManager");
        if (expMgr != null)
        {
            _deathExplosion = expMgr.GetComponent<PlayBossDeadExplosion>();
        }
        if (_deathObject != null)
        {
            Instantiate(_deathObject, transform.position, Quaternion.identity);
        }
        if (_deathExplosion != null)
        {
            _deathExplosion.Explosion(this.transform.position);
        }
    }

    public override void ContactStoneMethod()
    {
        if (!IsServer || _isDead) return;

        float damage = _stoneDamage;
        _enemyHP.Value = (_enemyHP.Value - (int)damage);
        if (_playTheSEManager != null) _playTheSEManager.PlayRoadKill();
        if (_enemyHP.Value <= 0)
        {
            DeadBossProcess(true);
        }
    }
    [ClientRpc]
    private void DeactivateBossClientRpc()
    {
        FreezeWatchdogLogger.Checkpoint("BossHP.DeactivateBossClientRpc: 受信");
        if (_jumpAtack != null) _jumpAtack.ResetJumpAttackState();
        if (_machPunch != null) _machPunch.ResetPunchState();

        if (TryGetComponent<Unity.Netcode.Components.NetworkTransform>(out var netTrans))
        {
            netTrans.enabled = false;
        }

        if (_stateManagement != null)
        {
            _stateManagement.SetBossState(BossStateManagement.BossState.Death);
            _stateManagement.enabled = false;
        }
        if (_summonEnemy != null) _summonEnemy.enabled = false;
        if (_bossEffects != null) _bossEffects.SetActive(false);

        if (_animeManager != null) _animeManager.ResetAllTriggers();
        if (_bossAnimator != null) _bossAnimator.SetBool("isDead", true);
    }

    /// <summary>
    /// ボスの死亡処理、渡す値はtrueでいい
    /// </summary>
    /// <param name="isDead"></param>
    private void DeadBossProcess(bool isDead)
    {
        if (_isDead) return;
        _isDead = true;
        IsBossDead?.Invoke(_isDead);
        FreezeWatchdogLogger.Checkpoint("BossHP.DeadBossProcess: 開始");

        if (TryGetComponent<Unity.Netcode.Components.NetworkTransform>(out var netTrans))
        {
            netTrans.enabled = false;
        }

        if (_jumpAtack != null) _jumpAtack.ResetJumpAttackState();
        if (_machPunch != null) _machPunch.ResetPunchState();
        if (_stateManagement != null)
        {
            _stateManagement.SetBossState(BossStateManagement.BossState.Death);
            _stateManagement.enabled = false;
        }
        if (_summonEnemy != null) _summonEnemy.enabled = false;
        if (_bossEffects != null) _bossEffects.SetActive(false);

        DeactivateBossClientRpc();
        if (_collider != null) _collider.isTrigger = true;
        if (_deathTimeline != null)
        {
            _deathTimeline.SetActive(true);
        }
        if (_shadow != null) _shadow.SetActive(false);
        FreezeWatchdogLogger.Checkpoint("BossHP.DeadBossProcess: DeathProtocol 開始");
        StartCoroutine(DeathProtocol(1.0f));
        BossHPUI hpui = FindAnyObjectByType<BossHPUI>();
        if (hpui != null)
        {
            hpui.CanvasDeactiveClientRpc();
        }
    }

    public void EnhanceBossHP(float addHP)
    {
        _maxHP.Value += addHP;
        _enemyHP.Value += addHP;
        ShowBossHPUIClientRpc();
    }

    [ClientRpc]
    private void ShowBossHPUIClientRpc()
    {
        BossHPUI hpui = FindAnyObjectByType<BossHPUI>();
        if (hpui != null)
        {
            hpui.FindBoss();
        }
        else
        {
            Debug.Log("hpUIが見当たらない");
        }
    }
}
