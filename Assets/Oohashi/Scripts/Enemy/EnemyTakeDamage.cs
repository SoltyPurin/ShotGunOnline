using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public enum EnemyType
{
    Normal,
    Middle,
    Boss
}
public class EnemyTakeDamage : NetworkBehaviour
{
    [SerializeField,Header("敵の種類")]
    private EnemyType _enemyType = EnemyType.Normal;
    [SerializeField, Header("プレイヤー数に乗算する値、これで複数人の時のHPの計算を調整")]
    private float _modifyValue = 0.75f;
    protected NetworkVariable<float> _enemyHP = new NetworkVariable<float>(
        1000.0f, 
        NetworkVariableReadPermission.Everyone, 
        NetworkVariableWritePermission.Server
    );
    public NetworkVariable<float> EnemyHP
    {
        get { return _enemyHP; }
    }

    protected NetworkVariable<float> _maxHP = new NetworkVariable<float>(
        1000.0f,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );
    public NetworkVariable<float> MaxHP
    {
        get { return _maxHP; }
    }

    private LightweightEnemyHandle _lightweightHandle;
    private bool _lightweightHandleChecked;
    private float _localEnemyHp = 1000.0f;
    private float _localMaxHp = 1000.0f;

    protected LightweightEnemyHandle LightweightHandle
    {
        get
        {
            if (!_lightweightHandleChecked)
            {
                _lightweightHandleChecked = true;
                _lightweightHandle = GetComponent<LightweightEnemyHandle>();
            }
            return _lightweightHandle;
        }
    }

    public bool IsLightweightMode => LightweightHandle != null && LightweightHandle.IsLightweightActive;
    protected bool HasServerAuthority => IsLightweightMode ? LightweightEnemyHandle.IsServerOrOffline : IsServer;

    public float CurrentHpValue => IsLightweightMode ? _localEnemyHp : _enemyHP.Value;
    public float CurrentMaxHpValue => IsLightweightMode ? _localMaxHp : _maxHP.Value;

    protected void SetCurrentHpServer(float hp)
    {
        if (IsLightweightMode)
        {
            if (!Mathf.Approximately(_localEnemyHp, hp))
            {
                _localEnemyHp = hp;
                LightweightHandle.MarkStateDirty();
            }
        }
        else
        {
            _enemyHP.Value = hp;
        }
    }

    protected void SetMaxHpServer(float hp)
    {
        if (IsLightweightMode)
        {
            if (!Mathf.Approximately(_localMaxHp, hp))
            {
                _localMaxHp = hp;
                LightweightHandle.MarkStateDirty();
            }
        }
        else
        {
            _maxHP.Value = hp;
        }
    }

    internal void InitializeLightweightClientHp(float maxHp)
    {
        _localMaxHp = Mathf.Max(1f, maxHp);
        _localEnemyHp = _localMaxHp;
        if (_hpUI != null)
        {
            _hpUI.Initialize(_localMaxHp);
            _hpUI.UpdateHP(_localEnemyHp);
        }
    }

    internal void ApplyLightweightHpClient(float curHp, float maxHp = 0f)
    {
        if (maxHp > 0f && !Mathf.Approximately(maxHp, _localMaxHp))
        {
            _localMaxHp = maxHp;
            if (_hpUI != null)
            {
                _hpUI.Initialize(_localMaxHp);
            }
        }
        else if (curHp > _localMaxHp)
        {
            _localMaxHp = curHp;
            if (_hpUI != null)
            {
                _hpUI.Initialize(_localMaxHp);
            }
        }
        _localEnemyHp = curHp;
        if (_hpUI != null)
        {
            _hpUI.UpdateHP(curHp);
        }
    }

    /// <summary>
    /// 最大HPと現在HPをまとめて設定し同期する
    /// </summary>
    public virtual void SetMaxHP(int hp)
    {
        _unscaledBaseHp = Mathf.Max(1, hp);
        RecalculateScaledMaxHpServer(resetCurrentHp: true);
        if (_hpUI != null)
        {
            if (IsLightweightMode && !HasServerAuthority)
            {
                // クライアント側軽量敵はサーバーから同期された MaxHP / HP を優先表示する
                _hpUI.Initialize(_localMaxHp);
                _hpUI.UpdateHP(_localEnemyHp);
            }
            else
            {
                _hpUI.Initialize(CurrentMaxHpValue);
            }
        }
    }

    private void RecalculateScaledMaxHpServer(bool resetCurrentHp)
    {
        if (!HasServerAuthority) return;

        float baseHp = _unscaledBaseHp > 0 ? _unscaledBaseHp : Mathf.Max(1f, CurrentMaxHpValue);
        // サバイバルモードでは SurvivalModeManager / SurvivalWaveConfig の人数別スケーリングを一元適用する
        float modifyHPValue = 1f;
        if (SurvivalModeManager.Instance == null && NetworkManager.Singleton != null)
        {
            int curPlayerCount = Mathf.Max(1, NetworkManager.Singleton.ConnectedClientsList.Count);
            modifyHPValue = curPlayerCount * _modifyValue;
        }

        float scaledHp = Mathf.Max(1f, baseHp * modifyHPValue * _survivalHpMultiplier);
        SetMaxHpServer(scaledHp);
        if (resetCurrentHp)
        {
            SetCurrentHpServer(scaledHp);
        }
    }

    [SerializeField, Header("ダメージに乗算する値")]
    protected int _damageMultiplier = 499;
    [SerializeField, Header("ノーチャージの時の最低ダメージ")]
    protected int _minDamage = 200;
    [SerializeField, Header("爆発の時の乗算値")]
    protected int _explosionMultiplier = 1000;
    [SerializeField, Header("死ぬまでのタイムラグ")]
    protected float _deathTimeMultiplier = 2.5f;
    [SerializeField, Header("移動のスクリプト")]
    protected EnemyMove _enemyMove = default;
    [SerializeField, Header("HPを表示するUI")]
    protected EnemyDamageUI _hpUI = default;
    [SerializeField, Header("死亡時にコインをドロップするか")]
    protected bool _shouldDropCoin = true;
    private PlayerCoinDrop _playerCoinDrop = default;
    [SerializeField, Header("アニメーションのオブジェクト")]
    protected GameObject _deathObject = default;
    [SerializeField, Header("ダメージエフェクトのアニメーター")]
    protected Animator _damageAnimator = default;
    [Header("スプライトアニメ管理")]
    public DamageMaterial _damageMaterial = default;

    // プレイヤーのオブジェクト及びそれに付随するスクリプト達
    protected GameObject _playerObject = default;
    protected SoulKeep _coinKeep = default;
    private readonly string PLAYERTAGNAME = "Player";
    // SEのスクリプト
    protected SEManager _playTheSEManager = default;

    protected readonly string COMBOCOUNTER_TAGNAME = "ComboCounter";

    protected bool _isDead = false;
    public bool IsDead
    {
        get { return _isDead; }
    }

    private Vector3 _lastSafeFloorPosition;
    private bool _hasSafeFloorPosition;
    private float _nextSafeFloorSampleTime;

    protected virtual void Update()
    {
        if (!HasServerAuthority || _isDead) return;
        SurvivalModeManager survival = SurvivalModeManager.Instance;
        if (survival == null || survival.ArenaLocator == null) return;
        if (_enemyMove != null && _enemyMove.EnemyState == EnemyState.fall) return;
        if (Time.time < _nextSafeFloorSampleTime) return;

        _nextSafeFloorSampleTime = Time.time + 0.12f;
        Vector3 currentPos = transform.position;
        if (survival.ArenaLocator.IsSafeFloorPoint(currentPos))
        {
            _lastSafeFloorPosition = currentPos;
            _hasSafeFloorPosition = true;
        }
    }

    protected Vector3 GetSafeExpDropPositionServer()
    {
        return _hasSafeFloorPosition ? _lastSafeFloorPosition : transform.position;
    }

    // 直近で攻撃を与えたプレイヤー（ソウル吸い込み先特定用）
    protected GameObject _lastAttackerPlayer = null;

    private bool _isZombiMode = false;
    private int _unscaledBaseHp = 0;
    private float _survivalHpMultiplier = 1f;

    // 範囲スキル等で数十体を同一フレームに撃破した際の死亡演出RPCバースト上限
    private const int MaxDeathEffectRpcPerFrame = 6;
    private static int s_lastDeathRpcFrame = -1;
    private static int s_deathRpcCountThisFrame = 0;

    private bool TryConsumeDeathRpcBudget()
    {
        int frame = Time.frameCount;
        if (frame != s_lastDeathRpcFrame)
        {
            s_lastDeathRpcFrame = frame;
            s_deathRpcCountThisFrame = 0;
        }
        if (s_deathRpcCountThisFrame >= MaxDeathEffectRpcPerFrame)
        {
            return false;
        }
        s_deathRpcCountThisFrame++;
        return true;
    }

    public void PlayDeathEffectsLocal(bool playMoneySound)
    {
        if (_playTheSEManager != null)
        {
            _playTheSEManager.PlayEnemyDeathSound();
            if (playMoneySound)
            {
                _playTheSEManager.PlayMoneyDropSound();
            }
        }

        if (_deathObject != null)
        {
            Instantiate(_deathObject, transform.position, Quaternion.identity);
        }
    }

    public void ApplySurvivalWaveScaling(float hpMultiplier)
    {
        _survivalHpMultiplier = Mathf.Max(0.25f, hpMultiplier);
        if (HasServerAuthority)
        {
            RecalculateScaledMaxHpServer(resetCurrentHp: true);
            if (_hpUI != null)
            {
                _hpUI.Initialize(CurrentMaxHpValue);
                _hpUI.UpdateHP(CurrentHpValue);
            }
        }
    }

    public virtual void Start()
    {
        JsonSaver.Instance.LoadAllConfigs();
        GameObject seManager = GameObject.FindWithTag("SEManager");
        if (seManager != null)
        {
            _playTheSEManager = seManager.GetComponent<SEManager>();
        }
        _playerCoinDrop = GetComponent<PlayerCoinDrop>();
    }
    public void SetZombiMode()
    {
        _isZombiMode = true;
    }
    [Rpc(SendTo.Server)]
    public void RequestTakeDamageServerRpc(float chargeTime, PlayerState state, RpcParams rpcParams = default)
    {
        ResolveAttacker(rpcParams.Receive.SenderClientId);
        SetTakeDamege(chargeTime, state);
    }

    private bool _suppressNextDamageEffectRpc = false;

    public void ApplyDamageFromServerHit(float chargeTime, PlayerState state, ulong senderClientId, bool suppressDamageEffectRpc = false)
    {
        if (!HasServerAuthority) return;
        ResolveAttacker(senderClientId);
        _suppressNextDamageEffectRpc = suppressDamageEffectRpc;
        SetTakeDamege(chargeTime, state);
        _suppressNextDamageEffectRpc = false;
    }

    [Rpc(SendTo.Server)]
    public void RequestMirrorDamageServerRpc(float chargeTime, RpcParams rpcParams = default)
    {
        ResolveAttacker(rpcParams.Receive.SenderClientId);
        SetMirrorDamage(chargeTime);
    }

    public void ResolveAttacker(ulong senderClientId)
    {
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.ConnectedClients.TryGetValue(senderClientId, out var client))
        {
            if (client.PlayerObject != null)
            {
                _lastAttackerPlayer = client.PlayerObject.gameObject;
            }
        }
    }

    protected GameObject GetTargetPlayer()
    {
        if (_lastAttackerPlayer != null && _lastAttackerPlayer.activeInHierarchy)
        {
            return _lastAttackerPlayer;
        }

        GameObject[] players = GameObject.FindGameObjectsWithTag(PLAYERTAGNAME);
        if (players == null || players.Length == 0) return null;

        GameObject closest = null;
        float minDst = float.MaxValue;
        Vector3 curPos = transform.position;

        foreach (var p in players)
        {
            if (p == null || !p.activeInHierarchy) continue;
            float dst = Vector3.Distance(curPos, p.transform.position);
            if (dst < minDst)
            {
                minDst = dst;
                closest = p;
            }
        }
        return closest;
    }

    protected void AssurePlayerReference()
    {
        if (_playerObject != null && _coinKeep != null) return;

        GameObject[] players = GameObject.FindGameObjectsWithTag(PLAYERTAGNAME);
        foreach (GameObject p in players)
        {
            var netObj = p.GetComponent<Unity.Netcode.NetworkObject>();
            if (netObj != null && netObj.IsLocalPlayer)
            {
                _playerObject = p;
                _coinKeep = p.GetComponent<SoulKeep>();
                break;
            }
        }
    }

    public void PlayDamageEffectsLocal()
    {
        if (_damageAnimator != null)
        {
            _damageAnimator.SetTrigger("Damage");
        }

        if (_damageMaterial != null)
        {
            _damageMaterial.Damage();
        }

        var animManager = GetComponentInChildren<EnemyAnimationManager>();
        if (animManager != null)
        {
            animManager.ForceKnockBack();
        }
    }

    [ClientRpc(Delivery = RpcDelivery.Unreliable)]
    private void PlayDamageEffectsClientRpc()
    {
        PlayDamageEffectsLocal();
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        if (_hpUI != null)
        {
            float initialMax = _maxHP.Value > 0 ? _maxHP.Value : _enemyHP.Value;
            _hpUI.Initialize(initialMax);
            _hpUI.UpdateHP(_enemyHP.Value);

            _enemyHP.OnValueChanged += OnHPChanged;
            _maxHP.OnValueChanged += OnMaxHPChanged;
        }
    }

    public override void OnNetworkDespawn()
    {
        base.OnNetworkDespawn();

        if (_hpUI != null)
        {
            _enemyHP.OnValueChanged -= OnHPChanged;
            _maxHP.OnValueChanged -= OnMaxHPChanged;
        }
    }

    private void OnMaxHPChanged(float previousValue, float newValue)
    {
        if (_hpUI != null)
        {
            _hpUI.Initialize(newValue);
            _hpUI.UpdateHP(_enemyHP.Value);
        }
    }

    private void OnHPChanged(float previousValue, float newValue)
    {
        if (_hpUI != null)
        {
            _hpUI.UpdateHP(newValue);
        }
    }

    /// <summary>
    /// サバイバルモードのスキル（死体爆破など）による範囲ダメージをサーバー権威で適用する。
    /// </summary>
    public virtual void ApplySurvivalSkillDamageServer(float rawDamage, ulong attackerClientId)
    {
        if (!HasServerAuthority || _isDead || rawDamage <= 0f) return;

        ResolveAttacker(attackerClientId);

        int dmg = Mathf.Max(1, Mathf.RoundToInt(rawDamage));
        float nextHp = CurrentHpValue - dmg;
        if (_playTheSEManager != null) _playTheSEManager.PlayEnemyDamageSound();

        if (nextHp <= 0)
        {
            _isDead = true;
            SetCurrentHpServer(0);
            // 即死時は直後に Despawn されるため、Reliable NetworkVariable(_enemyHP)更新とダメージ演出RPCを省略する
            if (_hpUI != null) _hpUI.UpdateHP(0);
            StartCoroutine(DeathProtocol(1.0f));
        }
        else
        {
            SetCurrentHpServer(nextHp);
            if (_hpUI != null) _hpUI.UpdateHP(nextHp);
            if (IsLightweightMode)
            {
                PlayDamageEffectsLocal();
            }
            else
            {
                PlayDamageEffectsClientRpc();
            }
        }
    }

    /// <summary>
    /// ダメージを喰らったときのメソッド、ウルトと通常で挙動が変わる
    /// </summary>
    public virtual void SetTakeDamege(float chargeTime, PlayerState state)
    {
        if (HasServerAuthority && !_isDead)
        {
            if (_suppressNextDamageEffectRpc || IsLightweightMode)
            {
                // クライアント側演出は EnemyKnockBack / EnemySyncManager に統合済みのためホスト側のみローカル再生
                PlayDamageEffectsLocal();
            }
            else
            {
                PlayDamageEffectsClientRpc();
            }
            if (_enemyMove != null && _enemyMove.EnemyState != EnemyState.fall)
            {
                _enemyMove.EnemyState = EnemyState.knockback;
            }

            if (state == PlayerState.Ultimate)
            {
                _isDead = true;
                SetCurrentHpServer(0);
                if (_hpUI != null) _hpUI.UpdateHP(0);
                float delayInSeconds = 1.0f;
                float fakeCharge = delayInSeconds * _deathTimeMultiplier;
                StartCoroutine(DeathProtocol(fakeCharge));
            }
            else
            {
                float damage = chargeTime * _damageMultiplier;
                damage = Mathf.Max(damage, _minDamage);
                if (SurvivalModeManager.Instance != null && _lastAttackerPlayer != null)
                {
                    damage *= SurvivalModeManager.Instance.GetPlayerAttackMultiplier(_lastAttackerPlayer);
                }
                float nextHp = CurrentHpValue - (int)damage;
                SetCurrentHpServer(nextHp);
                if (_hpUI != null) _hpUI.UpdateHP(nextHp);
                if (_playTheSEManager != null) _playTheSEManager.PlayEnemyDamageSound();

                if (nextHp <= 0)
                {
                    _isDead = true;
                    StartCoroutine(DeathProtocol(chargeTime));
                }
            }
        }
    }

    /// <summary>
    /// 反射弾を喰らったときのダメージ
    /// </summary>
    public virtual void SetMirrorDamage(float chargeTime)
    {
        if (HasServerAuthority && !_isDead)
        {
            float damage = chargeTime * _damageMultiplier;
            damage = Mathf.Max(damage, _minDamage);
            float nextHp = CurrentHpValue - (int)damage;
            SetCurrentHpServer(nextHp);
            if (_hpUI != null) _hpUI.UpdateHP(nextHp);
            if (_playTheSEManager != null) _playTheSEManager.PlayEnemyDamageSound();
            if (nextHp <= 0)
            {
                _isDead = true;
                StartCoroutine(DeathProtocol(chargeTime));
            }
        }
    }

    /// <summary>
    /// 落下のダメージ、基本は一発で死ぬ
    /// </summary>
    public virtual void FallDamage()
    {
        if (HasServerAuthority)
        {
            if (_isDead) return;
            _isDead = true;

            // ノックバック・硬直・物理速度・当たり判定を即座に停止して落下中の再移動や被弾を防止
            if (TryGetComponent<EnemyKnockBack>(out var knockBack))
            {
                knockBack.Fall();
            }
            if (_enemyMove != null)
            {
                _enemyMove.EnemyState = EnemyState.fall;
            }
            if (TryGetComponent<Rigidbody2D>(out var rb))
            {
                rb.linearVelocity = Vector2.zero;
                rb.angularVelocity = 0f;
            }
            if (TryGetComponent<Collider2D>(out var col))
            {
                col.enabled = false;
            }

            SetCurrentHpServer(0);
            if (_hpUI != null) _hpUI.UpdateHP(0);

            if (TryGetComponent<EnemyFallToCliff>(out var fallToCliff) && !(fallToCliff is BossFallToCliffAndHole))
            {
                fallToCliff.PlayFallVisualLocal(playSound: true);
            }
            else if (_playTheSEManager != null)
            {
                _playTheSEManager.PlayDropSound();
            }

            if (gameObject.activeInHierarchy)
            {
                StartCoroutine(FallDeathProtocol());
            }
        }
    }

    /// <summary>
    /// 落下の演出及びコンボ加算
    /// </summary>
    private IEnumerator FallDeathProtocol()
    {
        if (HasServerAuthority)
        {
            if (!gameObject.scene.isLoaded) yield break;
            _isDead = true;

            GameObject counterObj = GameObject.FindWithTag(COMBOCOUNTER_TAGNAME);
            if (counterObj != null)
            {
                ComboCounter counter = counterObj.GetComponent<ComboCounter>();
                if (counter != null && gameObject.activeInHierarchy)
                {
                    counter.ComboPlus();
                }
            }

            yield return new WaitForSeconds(1.8f);

            bool isSurvivalMode = SurvivalModeManager.Instance != null;
            if (isSurvivalMode)
            {
                GameObject attacker = _lastAttackerPlayer != null ? _lastAttackerPlayer : GetTargetPlayer();
                Vector3 safeDropPos = GetSafeExpDropPositionServer();

                ScoreData scoreManager = ScoreData._scoreData != null ? ScoreData._scoreData : FindAnyObjectByType<ScoreData>();
                if (scoreManager != null)
                {
                    scoreManager.GetEnemyCount(_enemyType);
                }

                SurvivalModeManager.Instance.RecordPlayerKillServer(attacker, gameObject, safeDropPos, _enemyType);
                SurvivalModeManager.Instance.SpawnExpSoulServer(safeDropPos, _enemyType);
            }

            bool playMoneySound = !isSurvivalMode && _shouldDropCoin;
            if (IsLightweightMode)
            {
                PlayDeathEffectsLocal(playMoneySound);
            }
            else if (TryConsumeDeathRpcBudget())
            {
                PlayDeathEffectsClientRpc(playMoneySound);
            }
            else
            {
                PlayDeathEffectsLocal(playMoneySound);
            }

            if (!isSurvivalMode && _shouldDropCoin && _playerCoinDrop != null)
            {
                _playerCoinDrop.CoinDrop(1, false, GetTargetPlayer());
            }

            if (IsLightweightMode)
            {
                EnemySyncManager.ReportEnemyDeathServer(LightweightHandle, playMoneySound, isRoadKill: false, isFall: true);
                Destroy(gameObject);
            }
            else if (NetworkObject != null && NetworkObject.IsSpawned)
            {
                EnemyBatchPositionSync.EnqueueDespawn(NetworkObject);
            }
            else
            {
                Destroy(gameObject);
            }
        }
    }

    /// <summary>
    /// 死亡処理を行うコルーチン
    /// </summary>
    public virtual IEnumerator DeathProtocol(float chargeTime)
    {
        if (!HasServerAuthority) yield break;
        if (!gameObject.scene.isLoaded) yield break;
        _isDead = true;

        GameObject attacker = _lastAttackerPlayer != null ? _lastAttackerPlayer : GetTargetPlayer();
        bool isSurvivalMode = SurvivalModeManager.Instance != null;

        if (!isSurvivalMode)
        {
            SoulKeep soul = attacker != null ? attacker.GetComponent<SoulKeep>() : null;
            if (soul != null)
            {
                //ソウルが直接触れて入手する形式だとバグった時にソウルが獲得できないため、直接付与する仕組みにする
                soul.CollectCoin();
            }
            if (_shouldDropCoin && _playerCoinDrop != null)
            {
                bool isPlayerSoulGot = soul != null;
                _playerCoinDrop.CoinDrop(1, isPlayerSoulGot, attacker);
            }
        }

        ScoreData scoreManager = ScoreData._scoreData != null ? ScoreData._scoreData : FindAnyObjectByType<ScoreData>();
        if (scoreManager != null && (_isZombiMode || isSurvivalMode))
        {
            scoreManager.GetEnemyCount(_enemyType);
        }

        if (isSurvivalMode)
        {
            Vector3 safeDropPos = GetSafeExpDropPositionServer();
            SurvivalModeManager.Instance.RecordPlayerKillServer(attacker, gameObject, safeDropPos, _enemyType);
            SurvivalModeManager.Instance.SpawnExpSoulServer(safeDropPos, _enemyType);
        }

        bool playMoneySound = !isSurvivalMode && _shouldDropCoin;
        if (IsLightweightMode)
        {
            PlayDeathEffectsLocal(playMoneySound);
        }
        else if (TryConsumeDeathRpcBudget())
        {
            PlayDeathEffectsClientRpc(playMoneySound);
        }
        else
        {
            PlayDeathEffectsLocal(playMoneySound);
        }

        float timeLeftUntilDeath = chargeTime / _deathTimeMultiplier;
        yield return new WaitForSeconds(timeLeftUntilDeath);

        if (IsLightweightMode)
        {
            EnemySyncManager.ReportEnemyDeathServer(LightweightHandle, playMoneySound, isRoadKill: false, isFall: false);
            Destroy(gameObject);
        }
        else if (NetworkObject != null && NetworkObject.IsSpawned)
        {
            EnemyBatchPositionSync.EnqueueDespawn(NetworkObject);
        }
        else
        {
            Destroy(gameObject);
        }
    }

    /// <summary>
    /// 岩に接触したときのメソッド
    /// </summary>
    public virtual void ContactStoneMethod()
    {
        if (HasServerAuthority)
        {
            if (!gameObject.scene.isLoaded) return;

            _isDead = true;
            SetCurrentHpServer(0);

            if (IsLightweightMode)
            {
                PlayRoadKillEffectLocal();
            }
            else
            {
                PlayRoadKillEffectClientRpc();
            }

            if (SurvivalModeManager.Instance == null && _shouldDropCoin && _playerCoinDrop != null)
            {
                _playerCoinDrop.CoinDrop(1, false, GetTargetPlayer());
            }

            if (IsLightweightMode)
            {
                EnemySyncManager.ReportEnemyDeathServer(LightweightHandle, playMoneySound: false, isRoadKill: true, isFall: false);
                Destroy(gameObject);
            }
            else if (NetworkObject != null && NetworkObject.IsSpawned)
            {
                NetworkObject.Despawn(true);
            }
        }
    }

    /// <summary>
    /// 全クライアント端末上で死亡音と死亡エフェクトを再生するRPC（演出のみのためUnreliableでReliableキュー圧迫を防止）
    /// </summary>
    [ClientRpc(Delivery = RpcDelivery.Unreliable)]
    protected void PlayDeathEffectsClientRpc(bool playMoneySound = true)
    {
        PlayDeathEffectsLocal(playMoneySound);
    }

    public void PlayRoadKillEffectLocal()
    {
        if (_playTheSEManager != null)
        {
            _playTheSEManager.PlayRoadKill();
        }

        if (_deathObject != null)
        {
            Instantiate(_deathObject, transform.position, Quaternion.identity);
        }
    }

    /// <summary>
    /// 全クライアント端末上で轢殺音と死亡エフェクトを再生するRPC（演出のみのためUnreliableでReliableキュー圧迫を防止）
    /// </summary>
    [ClientRpc(Delivery = RpcDelivery.Unreliable)]
    protected void PlayRoadKillEffectClientRpc()
    {
        PlayRoadKillEffectLocal();
    }

    /// <summary>
    /// 爆発のダメージ
    /// </summary>
    public virtual void SetExplosionDamgage(float chargeTime)
    {
        if (HasServerAuthority && !_isDead)
        {
            float damage = chargeTime * _explosionMultiplier;
            float nextHp = CurrentHpValue - (int)damage;
            SetCurrentHpServer(nextHp);
            if (_hpUI != null) _hpUI.UpdateHP(nextHp);
            if (nextHp <= 0)
            {
                if (_lastAttackerPlayer == null)
                {
                    _lastAttackerPlayer = GetTargetPlayer();
                }
                _isDead = true;
                StartCoroutine(DeathProtocol(chargeTime));
            }
        }
    }
}


