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

    [Header("クールタイム（重複するほど短縮）")]
    [Min(0f)] [SerializeField] private float _baseCooldownSeconds = 3.0f;
    [Min(0f)] [SerializeField] private float _cooldownReductionPerStack = 1.0f;
    [Min(0.1f)] [SerializeField] private float _minCooldownSeconds = 0.8f;

    public override bool HasSkillCooldown => true;
    public override string CooldownShortLabel => "ばくは";

    public float GetCooldownForStack(int stackCount)
    {
        int extraStacks = Mathf.Max(0, stackCount - 1);
        return Mathf.Max(_minCooldownSeconds, _baseCooldownSeconds - _cooldownReductionPerStack * extraStacks);
    }

    public override string GetDisplayDescription(int currentStacks)
    {
        int nextStack = currentStacks + 1;
        float nextCd = GetCooldownForStack(nextStack);
        if (currentStacks <= 0)
        {
            return $"てきを たおすと ばくはつ（CT {nextCd:0.0}びょう）";
        }

        float prevCd = GetCooldownForStack(currentStacks);
        return $"ばくはつCT {prevCd:0.0}→{nextCd:0.0}びょう / はんい・いりょくアップ";
    }

    public override void Apply(SurvivalUpgradeContext context)
    {
        // トリガー型パッシブのため所持スタックのみ記録し、実効果は OnOwnerKilledEnemyServer で発動する
    }

    public override void OnOwnerKilledEnemyServer(SurvivalUpgradeContext context, int stackCount, in SurvivalKillEvent ev)
    {
        if (SurvivalModeManager.Instance == null || context.TargetState == null) return;

        float cooldown = GetCooldownForStack(stackCount);
        if (!context.TargetState.TryConsumeSkillCooldown(Id, cooldown))
        {
            return;
        }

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
