using UnityEngine;

[CreateAssetMenu(fileName = "Upgrade_MaxHpAndHeal", menuName = "ShotGunOnline/Survival Upgrades/Max HP & Heal")]
public class MaxHpAndHealUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(1)] [SerializeField] private int _maxHpAdd = 25;
    [Min(0)] [SerializeField] private int _healAmount = 35;

    public override void Apply(SurvivalUpgradeContext context)
    {
        var state = context.TargetState;
        if (state == null) return;

        state.MaxHp += _maxHpAdd;
        if (!state.IsIncapacitated && _healAmount > 0)
        {
            state.CurrentHp = Mathf.Min(state.MaxHp, state.CurrentHp + _healAmount);
        }
        context.NotifyHealthChanged(context.TargetClientId);
    }
}
