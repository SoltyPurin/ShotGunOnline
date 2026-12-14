using UnityEngine;

/// <summary>
/// ショットガンの散弾数・射角・ノックバックを強化するビルド分岐カード（スラグ貫通弾とは排他）。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_WideBarrel", menuName = "ShotGunOnline/Survival Upgrades/Wide Barrel")]
public class WideBarrelUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(1.0f)] [SerializeField] private float _spreadMultiplierScale = 1.35f;
    [Range(0.5f, 1.2f)] [SerializeField] private float _rangeMultiplierScale = 0.90f;
    [Min(1)] [SerializeField] private int _pelletBonusAdd = 3;
    [Min(0f)] [SerializeField] private float _knockbackBonusAdd = 0.35f;
    [Min(0f)] [SerializeField] private float _attackBonusAdd = 0.15f;

    public override void Apply(SurvivalUpgradeContext context)
    {
        if (context.TargetState == null) return;
        context.TargetState.Upgrades.ShotSpreadMultiplier *= _spreadMultiplierScale;
        context.TargetState.Upgrades.ShotRangeMultiplier *= _rangeMultiplierScale;
        context.TargetState.Upgrades.PelletBonus += _pelletBonusAdd;
        context.TargetState.Upgrades.KnockbackMultiplier += _knockbackBonusAdd;
        context.TargetState.Upgrades.AttackMultiplier += _attackBonusAdd;
    }
}
