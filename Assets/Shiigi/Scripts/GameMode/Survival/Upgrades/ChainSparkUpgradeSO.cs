using UnityEngine;

/// <summary>
/// ノーチャージ（速射）が敵に命中すると、近くの敵へシアン色の稲妻が連鎖する能力。
/// 重複取得するほど連鎖数が増え、クールタイムが短縮される。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_ChainSpark", menuName = "ShotGunOnline/Survival Upgrades/Chain Spark")]
public class ChainSparkUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(1)] [SerializeField] private int _baseChainCount = 2;
    [Min(1)] [SerializeField] private int _extraChainsPerStack = 2;
    [Min(1.5f)] [SerializeField] private float _chainRange = 4.5f;
    [Min(30f)] [SerializeField] private float _baseDamage = 190f;
    [Min(0f)] [SerializeField] private float _damagePerExtraStack = 70f;

    [Header("クールタイム（重複するほど短縮）")]
    [Min(0.1f)] [SerializeField] private float _baseCooldownSeconds = 1.2f;
    [Min(0f)] [SerializeField] private float _cooldownReductionPerStack = 0.4f;
    [Min(0.15f)] [SerializeField] private float _minCooldownSeconds = 0.35f;

    public override bool HasSkillCooldown => true;
    public override string CooldownShortLabel => "でんげき";

    public float GetCooldownForStack(int stackCount)
    {
        int extra = Mathf.Max(0, stackCount - 1);
        return Mathf.Max(_minCooldownSeconds, _baseCooldownSeconds - _cooldownReductionPerStack * extra);
    }

    public int GetChainCountForStack(int stackCount)
    {
        return _baseChainCount + _extraChainsPerStack * Mathf.Max(0, stackCount - 1);
    }

    public override string GetDisplayDescription(int currentStacks)
    {
        int nextStack = currentStacks + 1;
        int nextChains = GetChainCountForStack(nextStack);
        float nextCd = GetCooldownForStack(nextStack);
        if (currentStacks <= 0)
        {
            return $"ノーチャージめいちゅう時 でんげきが {nextChains}たいに れんさ（CT {nextCd:0.0}びょう）";
        }

        int prevChains = GetChainCountForStack(currentStacks);
        float prevCd = GetCooldownForStack(currentStacks);
        return $"でんげきれんさ {prevChains}→{nextChains}たい / CT {prevCd:0.0}→{nextCd:0.0}びょう";
    }

    public override void Apply(SurvivalUpgradeContext context)
    {
        // トリガー型能力のため所持スタックのみ記録する
    }

    public override void OnOwnerShotFiredServer(SurvivalUpgradeContext context, int stackCount, in SurvivalShotEvent ev)
    {
        if (!ev.IsNoCharge || !ev.HasHitEnemy) return;
        if (SurvivalModeManager.Instance == null || context.TargetState == null) return;

        float cooldown = GetCooldownForStack(stackCount);
        if (!context.TargetState.TryConsumeSkillCooldown(Id, cooldown)) return;

        int chains = GetChainCountForStack(stackCount);
        float damage = (_baseDamage + _damagePerExtraStack * Mathf.Max(0, stackCount - 1)) * context.TargetState.EffectiveAttackMultiplier;

        SurvivalModeManager.Instance.TriggerChainSparkServer(
            ev.FirstHitPosition,
            chains,
            _chainRange,
            damage,
            context.TargetClientId);
    }
}
