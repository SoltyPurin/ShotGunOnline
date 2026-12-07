using UnityEngine;

/// <summary>
/// HPが一定割合以下のピンチ時に攻撃力とチャージ速度が大幅上昇するハイリスク・ハイリターンカード。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_LastStand", menuName = "ShotGunOnline/Survival Upgrades/Last Stand")]
public class LastStandUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Range(0.15f, 0.85f)] [SerializeField] private float _hpThresholdRatio = 0.50f;
    [Min(0.05f)] [SerializeField] private float _lowHpAttackBonusAdd = 0.50f;
    [Min(0.05f)] [SerializeField] private float _lowHpChargeBonusAdd = 0.35f;

    public override void Apply(SurvivalUpgradeContext context)
    {
        if (context.TargetState == null) return;
        context.TargetState.Upgrades.LowHpThreshold01 = Mathf.Max(context.TargetState.Upgrades.LowHpThreshold01, _hpThresholdRatio);
        context.TargetState.Upgrades.LowHpAttackBonus += _lowHpAttackBonusAdd;
        context.TargetState.Upgrades.LowHpChargeBonus += _lowHpChargeBonusAdd;
    }
}
