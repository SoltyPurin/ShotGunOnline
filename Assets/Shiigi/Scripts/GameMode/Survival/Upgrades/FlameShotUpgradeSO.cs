using UnityEngine;

/// <summary>
/// 射撃が敵に命中すると周囲の敵を炎上させ、継続ダメージ（やけど）を与える炎属性能力。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_FlameShot", menuName = "ShotGunOnline/Survival Upgrades/Flame Shot")]
public class FlameShotUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(1.0f)] [SerializeField] private float _baseRadius = 2.2f;
    [Min(0f)] [SerializeField] private float _extraRadiusPerStack = 0.6f;
    [Min(1f)] [SerializeField] private float _burnDurationSeconds = 3.5f;
    [Min(0.2f)] [SerializeField] private float _burnTickInterval = 0.5f;
    [Min(10f)] [SerializeField] private float _baseDamagePerTick = 75f;
    [Min(0f)] [SerializeField] private float _extraDamagePerTickPerStack = 35f;

    [Header("クールタイム")]
    [Min(0.1f)] [SerializeField] private float _cooldownSeconds = 0.45f;

    public override bool HasSkillCooldown => true;
    public override string CooldownShortLabel => "かえん";

    public float GetRadiusForStack(int stackCount) => _baseRadius + _extraRadiusPerStack * Mathf.Max(0, stackCount - 1);
    public float GetTickDamageForStack(int stackCount) => _baseDamagePerTick + _extraDamagePerTickPerStack * Mathf.Max(0, stackCount - 1);

    public override string GetDisplayDescription(int currentStacks)
    {
        int nextStack = currentStacks + 1;
        int tickDmg = Mathf.RoundToInt(GetTickDamageForStack(nextStack));
        if (currentStacks <= 0)
        {
            return $"うつと てきが もえて けいぞくダメージ（{_burnDurationSeconds:0.0}びょう）";
        }

        int prevDmg = Mathf.RoundToInt(GetTickDamageForStack(currentStacks));
        return $"もえダメージ {prevDmg}→{tickDmg} / えんじょうはんい拡大";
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
        float tickDamage = GetTickDamageForStack(stackCount) * context.TargetState.EffectiveAttackMultiplier;

        SurvivalModeManager.Instance.TriggerFlameShotServer(
            ev.FirstHitPosition,
            radius,
            _burnDurationSeconds,
            tickDamage,
            _burnTickInterval,
            context.TargetClientId);
    }
}
