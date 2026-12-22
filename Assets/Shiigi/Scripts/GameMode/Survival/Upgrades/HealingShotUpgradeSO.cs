using UnityEngine;

/// <summary>
/// 射撃範囲内の味方に弾を当てると、味方のHPを少しずつ回復するサポート能力。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_HealingShot", menuName = "ShotGunOnline/Survival Upgrades/Healing Shot")]
public class HealingShotUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(1)] [SerializeField] private int _baseHealAmount = 4;
    [Min(1)] [SerializeField] private int _extraHealPerStack = 3;
    [Min(0.1f)] [SerializeField] private float _cooldownSeconds = 0.8f;

    public override bool HasSkillCooldown => true;
    public override string CooldownShortLabel => "かいふくだん";

    public int GetHealForStack(int stackCount)
    {
        return _baseHealAmount + _extraHealPerStack * Mathf.Max(0, stackCount - 1);
    }

    public override string GetDisplayDescription(int currentStacks)
    {
        int nextHeal = GetHealForStack(currentStacks + 1);
        if (currentStacks <= 0)
        {
            return $"みかたを うつと HP +{nextHeal} かいふく（CT {_cooldownSeconds:0.0}びょう）";
        }

        int prevHeal = GetHealForStack(currentStacks);
        return $"みかたへのかいふく HP +{prevHeal} → +{nextHeal} にアップ";
    }

    public override void Apply(SurvivalUpgradeContext context)
    {
        // トリガー型パッシブのため所持スタックのみ記録する
    }

    public override void OnOwnerShotFiredServer(SurvivalUpgradeContext context, int stackCount, in SurvivalShotEvent ev)
    {
        if (SurvivalModeManager.Instance == null || context.TargetState == null || stackCount <= 0) return;

        int healAmount = GetHealForStack(stackCount);
        SurvivalModeManager.Instance.TriggerHealingShotServer(
            context.TargetClientId,
            ev.Origin,
            ev.Direction,
            ev.ChargeRatio01,
            healAmount,
            Id,
            _cooldownSeconds);
    }
}
