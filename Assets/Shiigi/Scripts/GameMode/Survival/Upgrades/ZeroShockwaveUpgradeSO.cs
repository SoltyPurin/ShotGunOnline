using UnityEngine;

/// <summary>
/// 【最終進化（Lv.1完成）】バックブラストの上位進化「アブソリュート・ゼロ」。
/// フルチャージ射撃時、周囲へ白銀＆極光の特大360°衝撃波を放ち、広範囲の敵を大きく吹き飛ばし大ダメージを与える。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_ZeroShockwave", menuName = "ShotGunOnline/Survival Upgrades/Zero Shockwave (Final Evolution)")]
public class ZeroShockwaveUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("極光衝撃波パラメータ")]
    [Min(2f)] [SerializeField] private float _radius = 6.2f;
    [Min(10f)] [SerializeField] private float _baseDamage = 460f;
    [Min(0.5f)] [SerializeField] private float _knockbackCharge = 3.2f;
    [Min(0.4f)] [SerializeField] private float _cooldownSeconds = 1.4f;

    public override bool HasSkillCooldown => true;
    public override string CooldownShortLabel => "きょっこう";

    public override string GetDisplayDescription(int currentStacks)
    {
        return $"【さいしゅうしんか】フルチャージで しゅうい {_radius:0.0}m に きょっこうしょうげきは＋きょうノックバック! (CT {_cooldownSeconds:0.0}s)";
    }

    public override void Apply(SurvivalUpgradeContext context)
    {
    }

    public override void OnOwnerShotFiredServer(SurvivalUpgradeContext context, int stackCount, in SurvivalShotEvent ev)
    {
        if (!ev.IsFullCharge || SurvivalModeManager.Instance == null || context.TargetState == null) return;

        if (!context.TargetState.TryConsumeSkillCooldown(Id, _cooldownSeconds)) return;

        float damage = _baseDamage * context.TargetState.EffectiveAttackMultiplier;
        SurvivalModeManager.Instance.TriggerRadialShockwaveServer(
            ev.Origin,
            _radius,
            damage,
            _knockbackCharge,
            context.TargetClientId,
            SurvivalModeManager.SkillVfxKind.ZeroShockwave);
    }
}
