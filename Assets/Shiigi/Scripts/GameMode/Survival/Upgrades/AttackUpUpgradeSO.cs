using UnityEngine;

[CreateAssetMenu(fileName = "Upgrade_AttackUp", menuName = "ShotGunOnline/Survival Upgrades/Attack Up")]
public class AttackUpUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(0.01f)] [SerializeField] private float _attackMultiplierAdd = 0.25f;

    public override void Apply(SurvivalUpgradeContext context)
    {
        if (context.TargetState == null) return;
        context.TargetState.Upgrades.AttackMultiplier += _attackMultiplierAdd;
    }
}
