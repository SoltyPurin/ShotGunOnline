using UnityEngine;

/// <summary>
/// 【ボス宝箱限定レア能力】クールタイムとオーバーヒートを無効化し、長押しで高速連射できるSMG化能力。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_SmgRapidFire", menuName = "ShotGunOnline/Survival Upgrades/SMG Rapid Fire")]
public class SmgRapidFireUpgradeSO : SurvivalUpgradeEffectSO
{
    public override void Apply(SurvivalUpgradeContext context)
    {
        if (context.TargetState == null) return;
        context.TargetState.Upgrades.HasSmgMode = true;
    }
}
