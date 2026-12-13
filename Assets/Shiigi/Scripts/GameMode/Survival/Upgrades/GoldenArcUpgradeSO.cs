using UnityEngine;

/// <summary>
/// 【最終進化（Lv.1完成）】チェインスパークの上位進化「ゴールデン・アーク」。
/// ノーチャージ射撃時、射程内で連鎖できる敵すべてへ一斉に黄金色（黄色）の電撃が連鎖する。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_GoldenArc", menuName = "ShotGunOnline/Survival Upgrades/Golden Arc (Final Evolution)")]
public class GoldenArcUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("黄金連鎖パラメータ")]
    [Min(2f)] [SerializeField] private float _chainRange = 7.2f;
    [Min(10f)] [SerializeField] private float _baseDamage = 320f;
    [Min(0.2f)] [SerializeField] private float _cooldownSeconds = 0.55f;
    [Range(0.2f, 0.9f)] [SerializeField] private float _slowSpeedMultiplier = 0.45f;
    [Min(0f)] [SerializeField] private float _slowDurationSeconds = 1.5f;

    public override bool HasSkillCooldown => true;
    public override string CooldownShortLabel => "おうごん";

    public override string GetDisplayDescription(int currentStacks)
    {
        return $"【さいしゅうしんか】ノーチャージで はんいないの てきすべてに きいろのでんげきが れんさし {_slowDurationSeconds:0.0}びょう スロウ! (CT {_cooldownSeconds:0.00}s)";
    }

    public override void Apply(SurvivalUpgradeContext context)
    {
    }

    public override void OnOwnerShotFiredServer(SurvivalUpgradeContext context, int stackCount, in SurvivalShotEvent ev)
    {
        if (!ev.IsNoCharge || !ev.HasHitEnemy || SurvivalModeManager.Instance == null || context.TargetState == null) return;

        if (!context.TargetState.TryConsumeSkillCooldown(Id, _cooldownSeconds)) return;

        float damage = _baseDamage * context.TargetState.EffectiveAttackMultiplier;
        SurvivalModeManager.Instance.TriggerChainSparkServer(
            ev.FirstHitPosition,
            chainCount: 24,
            chainRange: _chainRange,
            rawDamage: damage,
            attackerClientId: context.TargetClientId,
            chainAllInRange: true,
            vfxKind: SurvivalModeManager.SkillVfxKind.GoldenChainSpark,
            slowSpeedMultiplier: _slowSpeedMultiplier,
            slowDurationSeconds: _slowDurationSeconds);
    }
}
