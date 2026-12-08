using UnityEngine;

/// <summary>
/// フルチャージ（またはクリティカル）発射時に自分の周囲360°へ青い衝撃波を放ち、周囲の敵を弾き飛ばす能力。
/// 重複取得するほど範囲が広がり、クールタイムが短縮される。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_BackBlast", menuName = "ShotGunOnline/Survival Upgrades/Back Blast")]
public class BackBlastUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(1.5f)] [SerializeField] private float _baseRadius = 3.2f;
    [Min(0f)] [SerializeField] private float _radiusPerExtraStack = 0.8f;
    [Min(30f)] [SerializeField] private float _baseDamage = 260f;
    [Min(0f)] [SerializeField] private float _damagePerExtraStack = 110f;
    [Min(0.5f)] [SerializeField] private float _knockbackChargePower = 1.6f;

    [Header("クールタイム（重複するほど短縮）")]
    [Min(0.5f)] [SerializeField] private float _baseCooldownSeconds = 3.5f;
    [Min(0f)] [SerializeField] private float _cooldownReductionPerStack = 1.0f;
    [Min(0.5f)] [SerializeField] private float _minCooldownSeconds = 1.2f;

    public override bool HasSkillCooldown => true;
    public override string CooldownShortLabel => "しょうげき";

    public float GetCooldownForStack(int stackCount)
    {
        int extra = Mathf.Max(0, stackCount - 1);
        return Mathf.Max(_minCooldownSeconds, _baseCooldownSeconds - _cooldownReductionPerStack * extra);
    }

    public float GetRadiusForStack(int stackCount)
    {
        return _baseRadius + _radiusPerExtraStack * Mathf.Max(0, stackCount - 1);
    }

    public override string GetDisplayDescription(int currentStacks)
    {
        int nextStack = currentStacks + 1;
        float nextRadius = GetRadiusForStack(nextStack);
        float nextCd = GetCooldownForStack(nextStack);
        if (currentStacks <= 0)
        {
            return $"フルチャージはっしゃ時 まわり360どに しょうげきは（CT {nextCd:0.0}びょう）";
        }

        float prevRadius = GetRadiusForStack(currentStacks);
        float prevCd = GetCooldownForStack(currentStacks);
        return $"はんい {prevRadius:0.0}→{nextRadius:0.0}m / CT {prevCd:0.0}→{nextCd:0.0}びょう";
    }

    public override void Apply(SurvivalUpgradeContext context)
    {
        // トリガー型能力のため所持スタックのみ記録する
    }

    public override void OnOwnerShotFiredServer(SurvivalUpgradeContext context, int stackCount, in SurvivalShotEvent ev)
    {
        if (!ev.IsFullCharge) return;
        if (SurvivalModeManager.Instance == null || context.TargetState == null) return;

        float cooldown = GetCooldownForStack(stackCount);
        if (!context.TargetState.TryConsumeSkillCooldown(Id, cooldown)) return;

        float radius = GetRadiusForStack(stackCount);
        float damage = (_baseDamage + _damagePerExtraStack * Mathf.Max(0, stackCount - 1)) * context.TargetState.EffectiveAttackMultiplier;

        SurvivalModeManager.Instance.TriggerRadialShockwaveServer(
            ev.Origin,
            radius,
            damage,
            _knockbackChargePower,
            context.TargetClientId,
            SurvivalModeManager.SkillVfxKind.BackBlast);
    }
}
