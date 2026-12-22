using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public class MediumArmorTakeDamage : ArmorTakeDamage
{
    #region Serialize変数
    [SerializeField, Header("岩接触時のダメージ")]
    private float _stoneTakeDamage = 700;
    [SerializeField, Header("アルティメット時のダメージ")]
    private float _ultDamage = 1500;
    [SerializeField, Header("落下時のダメージ")]
    private float _fallTakeDamage = 700;
    [SerializeField, Header("ステージに復帰するスクリプト")]
    private BossFallToCliffAndHole _bossFall = default;
    #endregion

    #region 定数
    private readonly string DAMAGEEFFECTTRIGERNAME = "Damage";
    private readonly string FALLCOROUTINENAME = "HoleFallMethod";
    #endregion

    #region 変数
    private Vector2 _returnPosition = new Vector2(0, 10);
    private MidiumCameraSW _cameraSW = default;
    private bool _isFalling = false;
    #endregion

    public override void Start()
    {
        base.Start();
        _cameraSW = GetComponent<MidiumCameraSW>();
        SetMaxHP(JsonSaver.Instance.EnemyJson.ArmorHP);
    }

    /// <summary>
    /// 被弾ダメージ処理、ウルト時は即死ダメージ
    /// </summary>
    /// <param name="chargeTime">チャージ時間</param>
    /// <param name="state">プレイヤーステート</param>
    public override void SetTakeDamege(float chargeTime, PlayerState state)
    {
        if (!IsServer || _isDead) return;

        // プレイヤーステートがウルトならウルトダメージに切り替え（ガード貫通）
        if (state == PlayerState.Ultimate)
        {
            _damage = _ultDamage;
            TakeDamageEffectClientRpc(false);
        }
        else if (_armorKnockbackScript != null && _armorKnockbackScript.IsFromFlont)
        {
            // ガード時の処理
            _damage = chargeTime * _guardMultiplier;
            _damage = Mathf.Max(_damage, _guardMinDamage);
            TakeDamageEffectClientRpc(true);
        }
        else // 正面以外から攻撃を受けた場合の処理
        {
            _damage = chargeTime * _damageMultiplier;
            _damage = Mathf.Max(_damage, _minDamage);
            TakeDamageEffectClientRpc(false);
        }

        if (SurvivalModeManager.Instance != null && _lastAttackerPlayer != null)
        {
            _damage *= SurvivalModeManager.Instance.GetPlayerAttackMultiplier(_lastAttackerPlayer, EnemyType.Middle);
        }

        // HPからダメージを減算しHPバー更新
        _enemyHP.Value = (_enemyHP.Value - (int)_damage);
        if (_hpUI != null) _hpUI.UpdateHP(_enemyHP.Value);
        if (_enemyHP.Value <= 0)
        {
            _isDead = true;
            if (_enemyMove is ArmorMove deadArmor)
            {
                deadArmor.EnterDeadState();
            }
            StartCoroutine(DeathProtocol(chargeTime));
        }
    }

    /// <summary>
    /// 被弾時の演出を再生するメソッド
    /// </summary>
    /// <param name="isGuard">ガード成功か</param>
    [ClientRpc(Delivery = RpcDelivery.Unreliable)]
    private void TakeDamageEffectClientRpc(bool isGuard)
    {
        if (isGuard)
        {
            if (_guardEffect != null) _guardEffect.SetTrigger(DAMAGEEFFECTTRIGERNAME);
        }
        else
        {
            if (_damageAnimator != null) _damageAnimator.SetTrigger(DAMAGEEFFECTTRIGERNAME);
            if (_damageMaterial != null) _damageMaterial.Damage();
        }
    }

    /// <summary>
    /// 岩に接触したときのメソッド
    /// </summary>
    public override void ContactStoneMethod()
    {
        if (!IsServer || _isDead) return;

        _damage = _stoneTakeDamage;
        _enemyHP.Value = (_enemyHP.Value - (int)_damage);
        _hpUI.UpdateHP(_enemyHP.Value);

        if (_enemyHP.Value <= 0)
        {
            _isDead = true;
            if (_enemyMove is ArmorMove deadArmor)
            {
                deadArmor.EnterDeadState();
            }
            StartCoroutine(DeathProtocol(1));
        }
    }

    /// <summary>
    /// 落下時のダメージ処理（EnemyUnderRay等の毎フレーム重複呼び出しを防止し、復帰処理は BossFallToCliffAndHole に一元化）
    /// </summary>
    public override void FallDamage()
    {
        if (!LightweightEnemyHandle.IsServerOrOffline || _isDead || _isFalling) return;

        _isFalling = true;

        if (TryGetComponent<EnemyKnockBack>(out var knockBack))
        {
            knockBack.Fall();
        }

        // 進行中の突進・溜め・後退を即座に Fall ステートへ切り替えて完全停止させる
        if (_enemyMove is ArmorMove armorMove)
        {
            armorMove.EnterFallState();
        }
        else if (_enemyMove != null)
        {
            _enemyMove.EnemyState = EnemyState.fall;
        }

        _enemyHP.Value -= (int)_fallTakeDamage;
        if (_hpUI != null)
        {
            _hpUI.UpdateHP(_enemyHP.Value);
        }

        if (_enemyHP.Value <= 0)
        {
            _isDead = true;
            if (_enemyMove is ArmorMove deadArmor)
            {
                deadArmor.EnterDeadState();
            }
            if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening && IsServer)
            {
                FallSoundClientRpc();
            }
            else if (_playTheSEManager != null)
            {
                _playTheSEManager.PlayDropSound();
            }
            StartCoroutine(DeathProtocol(1));
        }
        else
        {
            // 生存時は BossFallToCliffAndHole に復帰シーケンスを一任する（二重テレポート防止）
            if (_bossFall != null)
            {
                bool started = _bossFall.BeginFallReturnSequenceServer();
                if (!started && !_bossFall.IsFallSequenceActive)
                {
                    _isFalling = false;
                }
            }
            else
            {
                if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening && IsServer)
                {
                    FallSoundClientRpc();
                }
                else if (_playTheSEManager != null)
                {
                    _playTheSEManager.PlayDropSound();
                }
                StartCoroutine(ReturnStageFallback());
            }
        }
    }

    /// <summary>
    /// BossFallToCliffAndHole から復帰完了通知を受け取る
    /// </summary>
    public void OnReturnFromFall()
    {
        _isFalling = false;
    }

    [ClientRpc]
    private void FallSoundClientRpc()
    {
        if (_playTheSEManager != null)
        {
            _playTheSEManager.PlayDropSound();
        }
    }

    /// <summary>
    /// _bossFall が未設定の場合のみ使用するフォールバック復帰コルーチン
    /// </summary>
    private IEnumerator ReturnStageFallback()
    {
        yield return new WaitForSeconds(2);
        if (_isDead) yield break;

        transform.position = _returnPosition;
        if (_enemyMove is ArmorMove armorMove)
        {
            armorMove.OnReturnFromFall();
        }
        else if (_enemyMove != null)
        {
            _enemyMove.EnemyState = EnemyState.move;
        }
        _isFalling = false;
    }

    public override IEnumerator DeathProtocol(float chargeTime)
    {
        if (_cameraSW != null)
        {
            _cameraSW.SwitchOff();
        }
        return base.DeathProtocol(chargeTime);
    }
}
