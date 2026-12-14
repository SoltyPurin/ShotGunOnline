using UnityEngine;

/// <summary>
/// 【成長進化（最大Lv.3）】死体爆破の上位進化「クリムゾン・ノヴァ」。
/// 敵撃破時の爆発が深紅の特大連鎖爆破へ進化し、極短クールタイムで敵の群れを連続で吹き飛ばす。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_CrimsonNova", menuName = "ShotGunOnline/Survival Upgrades/Crimson Nova (Evolution)")]
public class CrimsonNovaUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("紅蓮連鎖爆破パラメータ")]
    [Min(1.5f)] [SerializeField] private float _baseRadius = 4.2f;
    [Min(0f)] [SerializeField] private float _radiusPerExtraStack = 0.6f;
    [Min(10f)] [SerializeField] private float _baseDamage = 440f;
    [Min(0f)] [SerializeField] private float _damagePerExtraStack = 140f;
    [Min(0.1f)] [SerializeField] private float _baseCooldownSeconds = 0.55f;
    [Min(0f)] [SerializeField] private float _cooldownReductionPerStack = 0.17f;
    [Min(0.1f)] [SerializeField] private float _minCooldownSeconds = 0.20f;

    public override bool HasSkillCooldown => true;
    public override string CooldownShortLabel => "ぐれん";

    private float GetRadiusForStack(int stacks) => _baseRadius + _radiusPerExtraStack * Mathf.Max(0, stacks - 1);
    private float GetCooldownForStack(int stacks) => Mathf.Max(_minCooldownSeconds, _baseCooldownSeconds - _cooldownReductionPerStack * Mathf.Max(0, stacks - 1));

    public override string GetDisplayDescription(int currentStacks)
    {
        if (currentStacks <= 0)
        {
            return $"【しんか】げきはじに しんくのきょだいばくは ({_baseRadius:0.0}m / CT {_baseCooldownSeconds:0.00}s / さらにLvアップかのう)";
        }

        float prevR = GetRadiusForStack(currentStacks);
        float nextR = GetRadiusForStack(currentStacks + 1);
        float prevCd = GetCooldownForStack(currentStacks);
        float nextCd = GetCooldownForStack(currentStacks + 1);
        return $"しんくばくは {prevR:0.0}→{nextR:0.0}m / CT {prevCd:0.00}→{nextCd:0.00}s";
    }

    public override void Apply(SurvivalUpgradeContext context)
    {
    }

    public override void OnOwnerKilledEnemyServer(SurvivalUpgradeContext context, int stackCount, in SurvivalKillEvent ev)
    {
        if (SurvivalModeManager.Instance == null || context.TargetState == null) return;

        float cooldown = GetCooldownForStack(stackCount);
        if (!context.TargetState.TryConsumeSkillCooldown(Id, cooldown)) return;

        float radius = GetRadiusForStack(stackCount);
        float damage = (_baseDamage + _damagePerExtraStack * Mathf.Max(0, stackCount - 1)) * context.TargetState.EffectiveAttackMultiplier;

        SurvivalModeManager.Instance.TriggerRadialShockwaveServer(
            ev.Position,
            radius,
            damage,
            knockbackCharge: 1.4f,
            attackerClientId: context.TargetClientId,
            vfxKind: SurvivalModeManager.SkillVfxKind.CrimsonNova,
            ignoreObject: ev.VictimObject);
    }
}
