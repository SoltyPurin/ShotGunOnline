using UnityEngine;

[CreateAssetMenu(fileName = "Upgrade_DamageReduction", menuName = "ShotGunOnline/Survival Upgrades/Damage Reduction")]
public class DamageReductionUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Range(0.01f, 0.5f)] [SerializeField] private float _reductionAdd = 0.15f;
    [Range(0.1f, 0.9f)] [SerializeField] private float _minDamageScale = 0.35f;

    public override void Apply(SurvivalUpgradeContext context)
    {
        if (context.TargetState == null) return;
        context.TargetState.Upgrades.DamageTakenScale = Mathf.Max(
            _minDamageScale,
            context.TargetState.Upgrades.DamageTakenScale - _reductionAdd);
    }
}
