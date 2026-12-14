using UnityEngine;

/// <summary>
/// 【成長進化（最大Lv.3）】サンダーストライクの上位進化「ヴァイオレット・テンペスト」。
/// フルチャージ射撃時、紫色の極太落雷が 6本（Lv.2で7本 / Lv.3で8本）降り注ぎ周囲を殲滅する。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_VioletTempest", menuName = "ShotGunOnline/Survival Upgrades/Violet Tempest (Evolution)")]
public class VioletTempestUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("紫電の嵐パラメータ")]
    [Min(1)] [SerializeField] private int _baseStrikeCount = 6;
    [Min(0)] [SerializeField] private int _strikesPerExtraStack = 1;
    [Min(1f)] [SerializeField] private float _impactRadius = 2.6f;
    [Min(10f)] [SerializeField] private float _baseDamage = 480f;
    [Min(0f)] [SerializeField] private float _damagePerExtraStack = 160f;
    [Min(0.5f)] [SerializeField] private float _baseCooldownSeconds = 2.2f;
    [Min(0f)] [SerializeField] private float _cooldownReductionPerStack = 0.4f;
    [Min(0.5f)] [SerializeField] private float _minCooldownSeconds = 1.2f;

    public override bool HasSkillCooldown => true;
    public override string CooldownShortLabel => "しでん";

    private int GetStrikeCountForStack(int stacks) => _baseStrikeCount + _strikesPerExtraStack * Mathf.Max(0, stacks - 1);
    private float GetCooldownForStack(int stacks) => Mathf.Max(_minCooldownSeconds, _baseCooldownSeconds - _cooldownReductionPerStack * Mathf.Max(0, stacks - 1));

    public override string GetDisplayDescription(int currentStacks)
    {
        if (currentStacks <= 0)
        {
            return $"【しんか】フルチャージで むらさきのらいげき {_baseStrikeCount}ほん! (CT {_baseCooldownSeconds:0.0}s / さらにLvアップかのう)";
        }

        int prev = GetStrikeCountForStack(currentStacks);
        int next = GetStrikeCountForStack(currentStacks + 1);
        float prevCd = GetCooldownForStack(currentStacks);
        float nextCd = GetCooldownForStack(currentStacks + 1);
        return $"むらさきのらいげき {prev}→{next}ほん / CT {prevCd:0.0}→{nextCd:0.0}s";
    }

    public override void Apply(SurvivalUpgradeContext context)
    {
    }

    public override void OnOwnerShotFiredServer(SurvivalUpgradeContext context, int stackCount, in SurvivalShotEvent ev)
    {
        if (!ev.IsFullCharge || SurvivalModeManager.Instance == null || context.TargetState == null) return;

        float cooldown = GetCooldownForStack(stackCount);
        if (!context.TargetState.TryConsumeSkillCooldown(Id, cooldown)) return;

        int strikes = GetStrikeCountForStack(stackCount);
        float damage = (_baseDamage + _damagePerExtraStack * Mathf.Max(0, stackCount - 1)) * context.TargetState.EffectiveAttackMultiplier;
        Vector3 anchor = ev.HasHitEnemy
            ? ev.FirstHitPosition
            : ev.Origin + (Vector3)(ev.Direction.normalized * 5.0f);

        SurvivalModeManager.Instance.TriggerThunderStrikesServer(
            anchor,
            strikes,
            _impactRadius,
            damage,
            context.TargetClientId,
            SurvivalModeManager.SkillVfxKind.VioletThunderStrike,
            searchRadius: 9.5f,
            fillRemainingInRing: true);
    }
}
