using UnityEngine;

[CreateAssetMenu(fileName = "Upgrade_ReviveSpeedUp", menuName = "ShotGunOnline/Survival Upgrades/Revive Speed Up")]
public class ReviveSpeedUpUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(0.01f)] [SerializeField] private float _reviveSpeedAdd = 0.40f;

    public override void Apply(SurvivalUpgradeContext context)
    {
        if (context.TargetState == null) return;
        context.TargetState.Upgrades.ReviveSpeedMultiplier += _reviveSpeedAdd;
    }
}
