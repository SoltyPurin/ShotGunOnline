using UnityEngine;

[CreateAssetMenu(fileName = "Upgrade_TeamHeal", menuName = "ShotGunOnline/Survival Upgrades/Team Heal")]
public class TeamHealUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(1)] [SerializeField] private int _healAmountPerPlayer = 30;

    public override void Apply(SurvivalUpgradeContext context)
    {
        var allStates = context.AllPlayerStates;
        if (allStates == null) return;

        for (int i = 0; i < allStates.Count; i++)
        {
            var st = allStates[i];
            if (st == null) continue;
            if (st.Heal(_healAmountPerPlayer))
            {
                context.NotifyHealthChanged(st.ClientId);
            }
        }
    }
}
