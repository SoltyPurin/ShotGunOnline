using UnityEngine;

/// <summary>
/// 【ボス宝箱限定レア能力】2段階チャージを解放し、2段階目MAXで離すとウルトショットを発射できる能力。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_TwoStageUltCharge", menuName = "ShotGunOnline/Survival Upgrades/Two Stage Ult Charge")]
public class TwoStageUltChargeUpgradeSO : SurvivalUpgradeEffectSO
{
    public override void Apply(SurvivalUpgradeContext context)
    {
        if (context.TargetState == null) return;
        context.TargetState.Upgrades.HasTwoStageUltCharge = true;
    }
}
