using UnityEngine;

[CreateAssetMenu(fileName = "Upgrade_ChargeSpeedUp", menuName = "ShotGunOnline/Survival Upgrades/Charge Speed Up")]
public class ChargeSpeedUpUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(0.01f)] [SerializeField] private float _chargeSpeedAdd = 0.20f;

    public override void Apply(SurvivalUpgradeContext context)
    {
        if (context.TargetState == null) return;
        context.TargetState.Upgrades.ChargeSpeedMultiplier += _chargeSpeedAdd;
    }
}
