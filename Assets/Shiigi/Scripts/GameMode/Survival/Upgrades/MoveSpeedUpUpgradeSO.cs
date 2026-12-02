using UnityEngine;

[CreateAssetMenu(fileName = "Upgrade_MoveSpeedUp", menuName = "ShotGunOnline/Survival Upgrades/Move Speed Up")]
public class MoveSpeedUpUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(0.01f)] [SerializeField] private float _moveSpeedAdd = 0.15f;

    public override void Apply(SurvivalUpgradeContext context)
    {
        if (context.TargetState == null) return;
        context.TargetState.Upgrades.MoveSpeedMultiplier += _moveSpeedAdd;
    }
}
