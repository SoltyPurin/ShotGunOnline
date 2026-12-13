using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public class BombTakeDamage : EnemyTakeDamage
{
    [SerializeField, Header("自爆プロトコルのスクリプト")]
    private BombProtocol _bombProtocol = default;

    private bool _hasExploted = false;
    private bool _survivalKillRecorded = false;

    public override void Start()
    {
        base.Start();
        SetMaxHP(JsonSaver.Instance.EnemyJson.BombHP);
        if (_bombProtocol == null)
        {
            _bombProtocol = GetComponent<BombProtocol>();
        }
    }

    private void RecordSurvivalKillOnce()
    {
        if (!HasServerAuthority || _survivalKillRecorded || SurvivalModeManager.Instance == null) return;
        _survivalKillRecorded = true;
        GameObject attacker = _lastAttackerPlayer != null ? _lastAttackerPlayer : GetTargetPlayer();
        Vector3 safeDropPos = GetSafeExpDropPositionServer();
        SurvivalModeManager.Instance.RecordPlayerKillServer(attacker, gameObject, safeDropPos, EnemyType.Normal);
        SurvivalModeManager.Instance.SpawnExpSoulServer(safeDropPos, EnemyType.Normal);
    }

    /// <summary>
    /// 爆発のダメージ設定
    /// </summary>
    /// <param name="chargeTime">チャージ時間</param>
    public override void SetExplosionDamgage(float chargeTime)
    {
        if (!HasServerAuthority || _hasExploted) return;
        float damage = chargeTime * _explosionMultiplier;
        float nextHp = CurrentHpValue - (int)damage;
        SetCurrentHpServer(nextHp);
        if (_hpUI != null) _hpUI.UpdateHP(nextHp);
        if (nextHp <= 0)
        {
            _isDead = true;
            _hasExploted = true;
            RecordSurvivalKillOnce();
            if (_bombProtocol != null)
            {
                _bombProtocol.BombCircleCheck();
            }
            NormalDeath();
        }
    }

    /// <summary>
    /// 死亡時のコルーチン
    /// </summary>
    /// <param name="chargeTime">チャージ時間</param>
    /// <returns></returns>
    public override IEnumerator DeathProtocol(float chargeTime)
    {
        if (!HasServerAuthority) yield break;
        if (!gameObject.scene.isLoaded) yield break;

        _isDead = true;
        RecordSurvivalKillOnce();
        float timeLeftUntilDeath = chargeTime / _deathTimeMultiplier;

        GameObject counterObj = GameObject.FindWithTag(COMBOCOUNTER_TAGNAME);
        if (counterObj != null)
        {
            ComboCounter counter = counterObj.GetComponent<ComboCounter>();
            if (counter != null && gameObject.activeInHierarchy)
            {
                counter.ComboPlus();
            }
        }

        if (IsLightweightMode)
        {
            PlayDeathEffectsLocal(_shouldDropCoin);
        }
        else
        {
            PlayDeathEffectsClientRpc(_shouldDropCoin);
        }

        yield return new WaitForSeconds(timeLeftUntilDeath);

        if (_bombProtocol != null)
        {
            _bombProtocol.BombCircleCheck();
        }

        NormalDeath();
    }

    /// <summary>
    /// プレイヤーに接触したときの死亡
    /// </summary>
    public void PlayerCollision()
    {
        NormalDeath();
    }

    /// <summary>
    /// 爆発・自爆による死亡（安全なネットワークDespawn）
    /// </summary>
    public void NormalDeath()
    {
        if (!HasServerAuthority) return;

        if (IsLightweightMode)
        {
            EnemySyncManager.ReportEnemyDeathServer(LightweightHandle, playMoneySound: false, isRoadKill: false, isFall: false, isBombExplosion: true);
            Destroy(this.gameObject);
        }
        else if (NetworkObject != null && NetworkObject.IsSpawned)
        {
            NetworkObject.Despawn(true);
        }
        else
        {
            Destroy(this.gameObject);
        }
    }
}
