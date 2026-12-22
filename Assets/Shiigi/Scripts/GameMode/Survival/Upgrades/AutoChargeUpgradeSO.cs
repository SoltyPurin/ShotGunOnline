using UnityEngine;

/// <summary>
/// 【ボス宝箱限定レア能力】何もしなくても自動でチャージが進み、ボタンを押すだけでフルチャージ発射できる能力。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_AutoCharge", menuName = "ShotGunOnline/Survival Upgrades/Auto Charge")]
public class AutoChargeUpgradeSO : SurvivalUpgradeEffectSO
{
    public override void Apply(SurvivalUpgradeContext context)
    {
        if (context.TargetState == null) return;
        context.TargetState.Upgrades.HasAutoCharge = true;
    }
}
