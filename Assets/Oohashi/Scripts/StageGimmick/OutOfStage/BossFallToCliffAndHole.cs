using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

public class BossFallToCliffAndHole : EnemyFallToCliff
{
    [SerializeField, Header("復帰用アニメーター登録")]
    private Animator _returnAnim = default;

    [SerializeField, Header("アーマームーブ登録")]
    private ArmorMove _armorMove = default;

    [SerializeField, Header("Sprite補正スクリプト")]
    private KakudoAndZahyouKyousei _kyousei = default;

    [SerializeField, Header("復帰ポイント登録")]
    private GameObject _returnPointTransform = default;

    [SerializeField, Header("復帰ポイントの名前")]
    private string _returnPointName = "SpawnPoint2";

    private BossStateManagement _state = default;
    private MediumArmorTakeDamage _mediumArmorTakeDamage = default;
    private bool _isFallSequenceActive = false;
    public bool IsFallSequenceActive => _isFallSequenceActive;

    private Vector3 _bossInitialPos = default;

    // 登場直後の落下防止ガード
    [SerializeField, Header("登場直後の無敵時間（秒）")]
    private float _spawnProtectTime = 2.0f;
    private float _spawnTimer = 0f;

    // 復帰直後の再落下防止ガード（テレポート直後の Physics2D 未同期や遅延 DeathCheck による即再落下を防止）
    private const float RETURN_PROTECT_DURATION = 0.6f;
    private float _returnProtectUntil = 0f;

    //---アニメーターのトリガー---//
    private readonly string FALLTRIGGER = "Fall";
    private readonly string RETURNFALL = "IsFall";

    // 中ボスのみオフフロア安全チェックを有効化（大ボスはジャンプ攻撃で床外へ移動するため対象外）
    protected override bool ShouldRunOffFloorSafetyCheck =>
        _mediumArmorTakeDamage != null
        && _state == null
        && !_isFallSequenceActive
        && _spawnTimer >= _spawnProtectTime
        && Time.time >= _returnProtectUntil;

    protected override void Start()
    {
        base.Start();
        _bossInitialPos = this.transform.position;
        _state = GetComponent<BossStateManagement>();
        _mediumArmorTakeDamage = GetComponent<MediumArmorTakeDamage>();
        if (_armorMove == null)
        {
            _armorMove = GetComponent<ArmorMove>();
        }
        FindReturnPoint();
    }

    protected override void OnEnable()
    {
        base.OnEnable();
        _spawnTimer = 0f;
        _returnProtectUntil = 0f;
        _isFallSequenceActive = false;
        if (_state == null)
        {
            _state = GetComponent<BossStateManagement>();
        }
        if (_mediumArmorTakeDamage == null)
        {
            _mediumArmorTakeDamage = GetComponent<MediumArmorTakeDamage>();
        }
        if (_armorMove == null)
        {
            _armorMove = GetComponent<ArmorMove>();
        }
    }

    private void Update()
    {
        if (_spawnTimer < _spawnProtectTime)
        {
            _spawnTimer += Time.deltaTime;
        }
    }

    /// <summary>
    /// 落下実行（崖・落とし穴・EnemyFall等からの入口）
    /// </summary>
    public override void FallMethod()
    {
        if (!LightweightEnemyHandle.IsServerOrOffline)
        {
            return;
        }
        if (_isFallSequenceActive)
        {
            return;
        }
        if (_state != null && _state.CurrentState == BossStateManagement.BossState.Drop)
        {
            // 既に落下中の場合は処理しない
            return;
        }
        if (_spawnTimer < _spawnProtectTime || Time.time < _returnProtectUntil)
        {
            return;
        }

        // 既に死亡している場合は処理しない
        if (_enemyTakeDamage != null && _enemyTakeDamage.IsDead)
        {
            return;
        }

        if (_enemyTakeDamage != null)
        {
            _enemyTakeDamage.FallDamage();
            // 落下ダメージで死亡した場合は落下アニメーションのみ再生し、復帰コルーチンは実行しない
            if (_enemyTakeDamage.IsDead)
            {
                PlayFallAnimationOnlyServer();
                return;
            }
        }

        // MediumArmorTakeDamage.FallDamage() 経由で既に開始されていなければ開始する（大ボス等）
        BeginFallReturnSequenceServer();
    }

    private void PlayFallAnimationOnlyServer()
    {
        if (_animator != null)
        {
            _animator.enabled = true;
            _animator.SetTrigger(FALLTRIGGER);
        }
        transform.rotation = Quaternion.identity;

        bool isNetworked = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
        if (isNetworked && IsServer)
        {
            PlayFallPerformanceClientRpc();
        }
    }

    /// <summary>
    /// 落下演出と2秒後のステージ復帰シーケンスを一元開始する（二重起動防止付き）
    /// </summary>
    public bool BeginFallReturnSequenceServer()
    {
        if (_isFallSequenceActive)
        {
            return false;
        }
        if (_enemyTakeDamage != null && _enemyTakeDamage.IsDead)
        {
            return false;
        }

        bool isNetworked = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
        if (isNetworked && !IsServer)
        {
            return false;
        }

        _isFallSequenceActive = true;

        if (TryGetComponent<EnemyKnockBack>(out var knockBack))
        {
            knockBack.Fall();
        }

        if (_state == null)
        {
            _state = GetComponent<BossStateManagement>();
        }
        if (_state != null)
        {
            _state.FallStateChange(true);
        }

        if (_armorMove != null)
        {
            _armorMove.EnterFallState();
        }

        if (_seManager != null)
        {
            _seManager.PlayDropSound();
        }

        if (_animator != null)
        {
            _animator.enabled = true;
            _animator.SetTrigger(FALLTRIGGER);
        }

        if (this.gameObject.activeInHierarchy)
        {
            FindReturnPoint();
            transform.rotation = Quaternion.identity;

            if (isNetworked)
            {
                PlayFallPerformanceClientRpc();
            }
            StartCoroutine(HoleFallMethodServer());
            return true;
        }
        else
        {
            _isFallSequenceActive = false;
            return false;
        }
    }

    [ClientRpc]
    private void PlayFallPerformanceClientRpc()
    {
        if (IsServer) return; // サーバー側では既に再生済み

        if (_state != null)
        {
            _state.FallStateChange(true);
        }

        if (_seManager != null)
        {
            _seManager.PlayDropSound();
        }

        if (_animator != null)
        {
            _animator.enabled = true;
            _animator.SetTrigger(FALLTRIGGER);
        }

        transform.rotation = Quaternion.identity;
    }

    /// <summary>
    /// 外部スクリプト（EnemyFall / MediumArmorTakeDamage）から文字列 "HoleFallMethod" で呼ばれる互換用コルーチン
    /// </summary>
    public IEnumerator HoleFallMethod()
    {
        FallMethod();
        yield break;
    }

    /// <summary>
    /// 復帰ポイントを現在アクティブなStageControllerまたは名前から安全に取得
    /// </summary>
    private void FindReturnPoint()
    {
        if (_returnPointTransform != null) return;

        if (StageController.ActiveStage != null && StageController.ActiveStage.BossReturnPoint != null)
        {
            _returnPointTransform = StageController.ActiveStage.BossReturnPoint.gameObject;
            return;
        }

        if (!string.IsNullOrEmpty(_returnPointName))
        {
            _returnPointTransform = GameObject.Find(_returnPointName);
        }

        if (_returnPointTransform == null && SurvivalModeManager.Instance != null && ZombiModeSummonEnemy.Primary != null)
        {
            _returnPointTransform = ZombiModeSummonEnemy.Primary.gameObject;
            return;
        }

        if (_returnPointTransform == null)
        {
            _returnPointTransform = GameObject.Find("SpawnPoint2")
                ?? GameObject.Find("SpawonPoint2")
                ?? GameObject.Find("BossReturnPoint");
        }
    }

    /// <summary>
    /// 落下後に復帰地点へテレポート・エフェクト再生するサーバー処理
    /// </summary>
    public IEnumerator HoleFallMethodServer()
    {
        yield return new WaitForSeconds(2f);

        if (this == null || !gameObject.activeInHierarchy)
        {
            _isFallSequenceActive = false;
            if (_mediumArmorTakeDamage != null)
            {
                _mediumArmorTakeDamage.OnReturnFromFall();
            }
            yield break;
        }
        if (_enemyTakeDamage != null && _enemyTakeDamage.IsDead)
        {
            _isFallSequenceActive = false;
            yield break;
        }

        FindReturnPoint();

        Vector3 returnPos = _returnPointTransform != null
            ? _returnPointTransform.transform.position
            : _bossInitialPos;

        // サバイバルモードでは復帰先が崖外・暗闇にならないよう必ず最寄りの安全な床へ補正する
        if (SurvivalModeManager.Instance != null && SurvivalModeManager.Instance.ArenaLocator != null)
        {
            returnPos = SurvivalModeManager.Instance.ArenaLocator.ResolveNearestSafeFloorPoint(
                returnPos,
                SurvivalPlayerAgent.ActiveAgents);
        }

        // 復帰先に実際に床（TileMap）が存在することを保証（穴や崖際に復帰して即再落下するのを防止）
        returnPos = EnsureReturnPointOnGround(returnPos);

        Vector3 initialScale = Vector3.one;
        if (TryGetComponent<SurvivalFinalBossController>(out var finalBossCtrl) && finalBossCtrl.IsFinalBoss)
        {
            initialScale = finalBossCtrl.ExpectedFinalBossScale;
        }
        NetworkTransform netTransform = GetComponent<NetworkTransform>();
        if (netTransform != null)
        {
            netTransform.Teleport(returnPos, Quaternion.identity, initialScale);
        }
        else
        {
            transform.position = returnPos;
            transform.rotation = Quaternion.identity;
            transform.localScale = initialScale;
        }

        // テレポート直後の旧座標 Collider2D.bounds 残留を解消し、復帰直後の誤再落下を防ぐ
        Physics2D.SyncTransforms();
        _returnProtectUntil = Time.time + RETURN_PROTECT_DURATION;
        ResetOffFloorSafetyCheck(RETURN_PROTECT_DURATION);

        if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
        {
            PlayReturnEffectClientRpc(returnPos);
        }
        else
        {
            PlayReturnEffectLocal(returnPos);
        }

        _isFallSequenceActive = false;

        // 中ボス復帰完了をステートマシンと被弾管理へ通知（必ず Stop 状態から再開させる）
        if (_armorMove != null)
        {
            _armorMove.OnReturnFromFall();
        }
        if (_mediumArmorTakeDamage != null)
        {
            _mediumArmorTakeDamage.OnReturnFromFall();
        }
    }

    /// <summary>
    /// 復帰先座標の足元に床（TileMap）が存在することを検証し、床がない場合は周囲や初期位置・生存プレイヤー付近の安全な床へ補正する
    /// </summary>
    private Vector3 EnsureReturnPointOnGround(Vector3 candidate)
    {
        if (!FallToCliff.HasActiveFallToCliff)
        {
            return candidate;
        }

        if (FallToCliff.HasGroundAt(candidate, 0.5f, 0.5f))
        {
            return candidate;
        }

        // 候補座標の周囲を同心円状に探索して床を見つける
        float[] radii = { 1.5f, 3f, 5f, 8f };
        for (int r = 0; r < radii.Length; r++)
        {
            float radius = radii[r];
            for (int i = 0; i < 8; i++)
            {
                float angle = i * (Mathf.PI * 0.25f);
                Vector3 probe = new Vector3(
                    candidate.x + Mathf.Cos(angle) * radius,
                    candidate.y + Mathf.Sin(angle) * radius,
                    candidate.z);
                if (FallToCliff.HasGroundAt(probe, 0.5f, 0.5f))
                {
                    return probe;
                }
            }
        }

        if (FallToCliff.HasGroundAt(_bossInitialPos, 0.5f, 0.5f))
        {
            return _bossInitialPos;
        }

        GameObject player = EnemyMove.FindNearestTargetablePlayer(candidate);
        if (player != null && FallToCliff.HasGroundAt(player.transform.position, 0.5f, 0.5f))
        {
            return new Vector3(player.transform.position.x, player.transform.position.y, candidate.z);
        }

        return candidate;
    }

    [ClientRpc]
    private void PlayReturnEffectClientRpc(Vector2 targetPos)
    {
        PlayReturnEffectLocal(targetPos);
    }

    private void PlayReturnEffectLocal(Vector2 targetPos)
    {
        // 落下アニメーション（FallAnimu1によるZ軸回転・スケール縮小）をリセットしてWait状態に戻す
        if (_animator != null)
        {
            _animator.ResetTrigger(FALLTRIGGER);
            _animator.Play("Wait", 0, 0f);
            _animator.Update(0f);
        }

        transform.rotation = Quaternion.identity;
        if (TryGetComponent<SurvivalFinalBossController>(out var finalBossCtrlLocal) && finalBossCtrlLocal.IsFinalBoss)
        {
            transform.localScale = finalBossCtrlLocal.ExpectedFinalBossScale;
        }
        else
        {
            transform.localScale = Vector3.one;
        }

        Rigidbody2D rb = GetComponent<Rigidbody2D>();
        if (rb != null)
        {
            rb.angularVelocity = 0f;
            rb.constraints = RigidbodyConstraints2D.FreezeRotation;
        }

        if (_returnAnim != null && _returnAnim != _animator)
        {
            // _animatorと別の復帰用アニメーターが登録されている場合のみトリガー
            _returnAnim.SetTrigger(RETURNFALL);
        }

        if (_bombEffect != null)
        {
            _bombEffect.BombEffect(targetPos);
        }

        if (_kyousei != null)
        {
            _kyousei.RotateReset();
        }

        if (_state != null)
        {
            _state.FallStateChange(false);
        }
    }
}
