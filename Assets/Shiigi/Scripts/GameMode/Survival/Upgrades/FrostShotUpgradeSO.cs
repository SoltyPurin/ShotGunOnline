using UnityEngine;

/// <summary>
/// 射撃が敵に命中すると周囲の敵を凍らせ、移動速度を低下＋追加氷ダメージを与える氷属性能力。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_FrostShot", menuName = "ShotGunOnline/Survival Upgrades/Frost Shot")]
public class FrostShotUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(1.0f)] [SerializeField] private float _baseRadius = 2.5f;
    [Min(0f)] [SerializeField] private float _extraRadiusPerStack = 0.65f;
    [Min(1f)] [SerializeField] private float _frostDurationSeconds = 3.0f;
    [Range(0.3f, 0.85f)] [SerializeField] private float _baseSlowSpeedMultiplier = 0.55f;
    [Range(0f, 0.2f)] [SerializeField] private float _extraSlowReductionPerStack = 0.10f;
    [Min(10f)] [SerializeField] private float _baseImpactDamage = 90f;
    [Min(0f)] [SerializeField] private float _extraImpactDamagePerStack = 45f;

    [Header("クールタイム")]
    [Min(0.1f)] [SerializeField] private float _cooldownSeconds = 0.50f;

    public override bool HasSkillCooldown => true;
    public override string CooldownShortLabel => "こおり";

    public float GetRadiusForStack(int stackCount) => _baseRadius + _extraRadiusPerStack * Mathf.Max(0, stackCount - 1);
    public float GetSlowMultiplierForStack(int stackCount) => Mathf.Clamp(_baseSlowSpeedMultiplier - _extraSlowReductionPerStack * Mathf.Max(0, stackCount - 1), 0.30f, 0.85f);
    public float GetImpactDamageForStack(int stackCount) => _baseImpactDamage + _extraImpactDamagePerStack * Mathf.Max(0, stackCount - 1);

    public override string GetDisplayDescription(int currentStacks)
    {
        int nextStack = currentStacks + 1;
        int slowPct = Mathf.RoundToInt((1f - GetSlowMultiplierForStack(nextStack)) * 100f);
        if (currentStacks <= 0)
        {
            return $"うつと てきが こおって いどうそくど -{slowPct}%（{_frostDurationSeconds:0.0}びょう）";
        }

        int prevSlowPct = Mathf.RoundToInt((1f - GetSlowMultiplierForStack(currentStacks)) * 100f);
        return $"こおりスロウ -{prevSlowPct}%→-{slowPct}% / とうけつはんい拡大";
    }

    public override void Apply(SurvivalUpgradeContext context)
    {
        // トリガー型パッシブのため所持スタックのみ記録する
    }

    public override void OnOwnerShotFiredServer(SurvivalUpgradeContext context, int stackCount, in SurvivalShotEvent ev)
    {
        if (!ev.HasHitEnemy) return;
        if (SurvivalModeManager.Instance == null || context.TargetState == null || stackCount <= 0) return;
        if (!context.TargetState.TryConsumeSkillCooldown(Id, _cooldownSeconds)) return;

        float radius = GetRadiusForStack(stackCount);
        float slowMul = GetSlowMultiplierForStack(stackCount);
        float impactDamage = GetImpactDamageForStack(stackCount) * context.TargetState.EffectiveAttackMultiplier;

        SurvivalModeManager.Instance.TriggerFrostShotServer(
            ev.FirstHitPosition,
            radius,
            _frostDurationSeconds,
            slowMul,
            impactDamage,
            context.TargetClientId);
    }
}
