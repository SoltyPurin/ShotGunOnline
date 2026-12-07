using UnityEngine;

/// <summary>
/// 敵を撃破した瞬間にその場で爆風を起こし、周囲の敵へ連鎖ダメージを与えるトリガー型カード。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_CorpseExplosion", menuName = "ShotGunOnline/Survival Upgrades/Corpse Explosion")]
public class CorpseExplosionUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(0.5f)] [SerializeField] private float _baseRadius = 2.4f;
    [Min(0f)] [SerializeField] private float _radiusPerExtraStack = 0.4f;
    [Min(10f)] [SerializeField] private float _baseExplosionDamage = 300f;
    [Min(0f)] [SerializeField] private float _damagePerExtraStack = 150f;

    public override void Apply(SurvivalUpgradeContext context)
    {
        // トリガー型パッシブのため所持スタックのみ記録し、実効果は OnOwnerKilledEnemyServer で発動する
    }

    public override void OnOwnerKilledEnemyServer(SurvivalUpgradeContext context, int stackCount, in SurvivalKillEvent ev)
    {
        if (SurvivalModeManager.Instance == null || context.TargetState == null) return;

        int extraStacks = Mathf.Max(0, stackCount - 1);
        float radius = _baseRadius + _radiusPerExtraStack * extraStacks;
        float damage = (_baseExplosionDamage + _damagePerExtraStack * extraStacks) * context.TargetState.EffectiveAttackMultiplier;

        SurvivalModeManager.Instance.TriggerSkillExplosionServer(
            ev.Position,
            radius,
            damage,
            context.TargetClientId,
            ev.VictimObject);
    }
}
