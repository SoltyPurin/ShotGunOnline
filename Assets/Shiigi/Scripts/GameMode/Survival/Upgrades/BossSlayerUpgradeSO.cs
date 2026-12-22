using UnityEngine;

/// <summary>
/// 中ボス・ボス（Middle / Boss）へのダメージを大幅に強化する特攻能力。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_BossSlayer", menuName = "ShotGunOnline/Survival Upgrades/Boss Slayer")]
public class BossSlayerUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(0.05f)] [SerializeField] private float _bossDamageBonusAdd = 0.35f;

    public override string GetDisplayDescription(int currentStacks)
    {
        int pct = Mathf.RoundToInt(_bossDamageBonusAdd * 100f);
        int totalPct = Mathf.RoundToInt(_bossDamageBonusAdd * (currentStacks + 1) * 100f);
        if (currentStacks <= 0)
        {
            return $"ちゅうボス・ボスへの ダメージ +{pct}%";
        }
        return $"ちゅうボス・ボスへの ダメージ さらに +{pct}%（合計 +{totalPct}%）";
    }

    public override void Apply(SurvivalUpgradeContext context)
    {
        if (context.TargetState == null) return;
        context.TargetState.Upgrades.BossEnemyDamageMultiplier += _bossDamageBonusAdd;
    }
}
