using UnityEngine;

/// <summary>
/// ショットガンの射角を絞って射程・単発火力を伸ばすビルド分岐カード（ワイドバレルとは排他）。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_SlugBarrel", menuName = "ShotGunOnline/Survival Upgrades/Slug Barrel")]
public class SlugBarrelUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Range(0.2f, 1.0f)] [SerializeField] private float _spreadMultiplierScale = 0.60f;
    [Min(1.0f)] [SerializeField] private float _rangeMultiplierScale = 1.30f;
    [Min(0f)] [SerializeField] private float _attackBonusAdd = 0.40f;

    public override void Apply(SurvivalUpgradeContext context)
    {
        if (context.TargetState == null) return;
        context.TargetState.Upgrades.ShotSpreadMultiplier *= _spreadMultiplierScale;
        context.TargetState.Upgrades.ShotRangeMultiplier *= _rangeMultiplierScale;
        context.TargetState.Upgrades.AttackMultiplier += _attackBonusAdd;
        context.TargetState.Upgrades.IsPiercingShot = true;
    }
}
