using UnityEngine;

/// <summary>
/// 通常の雑魚敵（Normal）へのダメージを大幅に強化する特攻能力。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_MobSlayer", menuName = "ShotGunOnline/Survival Upgrades/Mob Slayer")]
public class MobSlayerUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(0.05f)] [SerializeField] private float _normalDamageBonusAdd = 0.35f;

    public override string GetDisplayDescription(int currentStacks)
    {
        int pct = Mathf.RoundToInt(_normalDamageBonusAdd * 100f);
        int totalPct = Mathf.RoundToInt(_normalDamageBonusAdd * (currentStacks + 1) * 100f);
        if (currentStacks <= 0)
        {
            return $"ザコてきへの ダメージ +{pct}%（むれのせんめつ力アップ）";
        }
        return $"ザコてきへの ダメージ さらに +{pct}%（合計 +{totalPct}%）";
    }

    public override void Apply(SurvivalUpgradeContext context)
    {
        if (context.TargetState == null) return;
        context.TargetState.Upgrades.NormalEnemyDamageMultiplier += _normalDamageBonusAdd;
    }
}
