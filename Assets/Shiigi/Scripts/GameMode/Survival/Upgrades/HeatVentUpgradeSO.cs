using UnityEngine;

/// <summary>
/// ノーチャージ連射などでオーバーヒートした瞬間に巨大な放熱爆発を起こし、周囲の敵を吹き飛ばしつつオバヒゲージを即座に冷却する能力。
/// 重複取得するほど爆風範囲・威力・即座の冷却率が高くなる。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_HeatVent", menuName = "ShotGunOnline/Survival Upgrades/Heat Vent")]
public class HeatVentUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(2.0f)] [SerializeField] private float _baseRadius = 4.0f;
    [Min(0f)] [SerializeField] private float _radiusPerExtraStack = 1.0f;
    [Min(50f)] [SerializeField] private float _baseDamage = 420f;
    [Min(0f)] [SerializeField] private float _damagePerExtraStack = 180f;
    [Range(0.1f, 0.8f)] [SerializeField] private float _baseCooldownRefundRatio = 0.30f;
    [Range(0f, 0.3f)] [SerializeField] private float _refundPerExtraStack = 0.15f;

    public float GetRadiusForStack(int stackCount)
    {
        return _baseRadius + _radiusPerExtraStack * Mathf.Max(0, stackCount - 1);
    }

    public float GetRefundRatioForStack(int stackCount)
    {
        return Mathf.Clamp(_baseCooldownRefundRatio + _refundPerExtraStack * Mathf.Max(0, stackCount - 1), 0.1f, 0.8f);
    }

    public override string GetDisplayDescription(int currentStacks)
    {
        int nextStack = currentStacks + 1;
        float nextRadius = GetRadiusForStack(nextStack);
        int nextRefundPct = Mathf.RoundToInt(GetRefundRatioForStack(nextStack) * 100f);
        if (currentStacks <= 0)
        {
            return $"オーバーヒート時に 大ばくはつ & ゲージ {nextRefundPct}% れいきゃく";
        }

        float prevRadius = GetRadiusForStack(currentStacks);
        int prevRefundPct = Mathf.RoundToInt(GetRefundRatioForStack(currentStacks) * 100f);
        return $"ばくふう {prevRadius:0.0}→{nextRadius:0.0}m / れいきゃく {prevRefundPct}%→{nextRefundPct}%";
    }

    public override void Apply(SurvivalUpgradeContext context)
    {
        // トリガー型能力のため所持スタックのみ記録する
    }

    public override void OnOwnerOverHeatedServer(SurvivalUpgradeContext context, int stackCount, in SurvivalOverHeatEvent ev)
    {
        if (SurvivalModeManager.Instance == null || context.TargetState == null) return;

        float radius = GetRadiusForStack(stackCount);
        float refundRatio = GetRefundRatioForStack(stackCount);
        float damage = (_baseDamage + _damagePerExtraStack * Mathf.Max(0, stackCount - 1)) * context.TargetState.EffectiveAttackMultiplier;

        SurvivalModeManager.Instance.TriggerRadialShockwaveServer(
            ev.Position,
            radius,
            damage,
            1.8f,
            context.TargetClientId,
            SurvivalModeManager.SkillVfxKind.HeatVent,
            ignoreObject: null,
            extraParam: refundRatio);
    }
}
