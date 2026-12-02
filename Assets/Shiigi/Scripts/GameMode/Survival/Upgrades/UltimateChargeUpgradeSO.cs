using UnityEngine;

[CreateAssetMenu(fileName = "Upgrade_UltimateCharge", menuName = "ShotGunOnline/Survival Upgrades/Ultimate Charge")]
public class UltimateChargeUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Tooltip("アルティメットゲージにチャージするソウル数（10 で 1 ストック満タン）")]
    [Min(1)] [SerializeField] private int _soulChargeAmount = 10;

    public override void Apply(SurvivalUpgradeContext context)
    {
        if (context.TargetAgent == null) return;
        var soulKeep = context.TargetAgent.GetComponent<SoulKeep>();
        if (soulKeep != null)
        {
            soulKeep.AddUltimateChargeServer(_soulChargeAmount);
        }
    }
}
