using UnityEngine;

/// <summary>
/// フルチャージ（またはクリティカル）射撃が敵に命中すると、命中地点と付近の敵へ雷柱を落とす能力。
/// 重複取得するほど落雷本数が増え、クールタイムが短縮される。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_ThunderStrike", menuName = "ShotGunOnline/Survival Upgrades/Thunder Strike")]
public class ThunderStrikeUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(1)] [SerializeField] private int _baseStrikeCount = 1;
    [Min(0)] [SerializeField] private int _extraStrikesPerStack = 1;
    [Min(0.8f)] [SerializeField] private float _impactRadius = 2.1f;
    [Min(50f)] [SerializeField] private float _baseDamage = 480f;
    [Min(0f)] [SerializeField] private float _damagePerExtraStack = 180f;

    [Header("クールタイム（重複するほど短縮）")]
    [Min(0.5f)] [SerializeField] private float _baseCooldownSeconds = 4.0f;
    [Min(0f)] [SerializeField] private float _cooldownReductionPerStack = 1.0f;
    [Min(0.5f)] [SerializeField] private float _minCooldownSeconds = 1.5f;

    public override bool HasSkillCooldown => true;
    public override string CooldownShortLabel => "らいげき";

    public float GetCooldownForStack(int stackCount)
    {
        int extra = Mathf.Max(0, stackCount - 1);
        return Mathf.Max(_minCooldownSeconds, _baseCooldownSeconds - _cooldownReductionPerStack * extra);
    }

    public int GetStrikeCountForStack(int stackCount)
    {
        return _baseStrikeCount + _extraStrikesPerStack * Mathf.Max(0, stackCount - 1);
    }

    public override string GetDisplayDescription(int currentStacks)
    {
        int nextStack = currentStacks + 1;
        int nextStrikes = GetStrikeCountForStack(nextStack);
        float nextCd = GetCooldownForStack(nextStack);
        if (currentStacks <= 0)
        {
            return $"フルチャージめいちゅう時 かみなり {nextStrikes}ほん落下（CT {nextCd:0.0}びょう）";
        }

        int prevStrikes = GetStrikeCountForStack(currentStacks);
        float prevCd = GetCooldownForStack(currentStacks);
        return $"かみなり {prevStrikes}→{nextStrikes}ほん / CT {prevCd:0.0}→{nextCd:0.0}びょう";
    }

    public override void Apply(SurvivalUpgradeContext context)
    {
        // トリガー型能力のため所持スタックのみ記録する
    }

    public override void OnOwnerShotFiredServer(SurvivalUpgradeContext context, int stackCount, in SurvivalShotEvent ev)
    {
        if (!ev.IsFullCharge || !ev.HasHitEnemy) return;
        if (SurvivalModeManager.Instance == null || context.TargetState == null) return;

        float cooldown = GetCooldownForStack(stackCount);
        if (!context.TargetState.TryConsumeSkillCooldown(Id, cooldown)) return;

        int strikes = GetStrikeCountForStack(stackCount);
        float damage = (_baseDamage + _damagePerExtraStack * Mathf.Max(0, stackCount - 1)) * context.TargetState.EffectiveAttackMultiplier;

        SurvivalModeManager.Instance.TriggerThunderStrikesServer(
            ev.FirstHitPosition,
            strikes,
            _impactRadius,
            damage,
            context.TargetClientId);
    }
}
