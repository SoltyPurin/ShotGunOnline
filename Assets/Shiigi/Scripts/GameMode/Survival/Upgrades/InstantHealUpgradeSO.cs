using UnityEngine;

[CreateAssetMenu(fileName = "Upgrade_InstantHeal", menuName = "ShotGunOnline/Survival Upgrades/Instant Heal")]
public class InstantHealUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(1)] [SerializeField] private int _healAmount = 50;

    public override void Apply(SurvivalUpgradeContext context)
    {
        var state = context.TargetState;
        if (state == null) return;

        if (state.Heal(_healAmount))
        {
            context.NotifyHealthChanged(context.TargetClientId);
        }
    }
}
