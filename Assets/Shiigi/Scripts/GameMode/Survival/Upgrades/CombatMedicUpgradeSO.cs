using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 蘇生速度を上げ、味方を蘇生した瞬間に自分と味方の両方へ一時攻撃バフ＋無敵＋自己回復を付与する協力特化カード（マルチプレイ専用）。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_CombatMedic", menuName = "ShotGunOnline/Survival Upgrades/Combat Medic")]
public class CombatMedicUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(0.05f)] [SerializeField] private float _reviveSpeedBonusAdd = 0.30f;
    [Min(0.05f)] [SerializeField] private float _attackBuffPerStack = 0.35f;
    [Min(1.0f)] [SerializeField] private float _attackBuffDurationSeconds = 5.0f;
    [Min(0.5f)] [SerializeField] private float _revivedInvincibilitySeconds = 3.0f;
    [Min(0)] [SerializeField] private int _selfHealPerStack = 20;

    public override bool CanOffer(
        int selfCatalogIndex,
        SurvivalPlayerState playerState,
        IReadOnlyDictionary<int, int> ownedIndexStacks,
        SurvivalUpgradeCatalogConfig catalog)
    {
        return base.CanOffer(selfCatalogIndex, playerState, ownedIndexStacks, catalog) &&
               SurvivalPlayerAgent.ActiveAgents.Count >= 2;
    }

    public override string GetDisplayDescription(int currentStacks)
    {
        int revPct = Mathf.RoundToInt(_reviveSpeedBonusAdd * 100f);
        int nextAtkPct = Mathf.RoundToInt(_attackBuffPerStack * (currentStacks + 1) * 100f);
        int nextHeal = _selfHealPerStack * (currentStacks + 1);
        if (currentStacks <= 0)
        {
            return $"そせい +{revPct}%・たすけると 2りとも こうげき +{nextAtkPct}% & むてき";
        }

        int prevAtkPct = Mathf.RoundToInt(_attackBuffPerStack * currentStacks * 100f);
        return $"そせいさらに+{revPct}%・そせい時こうげき +{prevAtkPct}%→+{nextAtkPct}%・じぶんHP+{nextHeal}";
    }

    public override void Apply(SurvivalUpgradeContext context)
    {
        if (context.TargetState == null) return;
        context.TargetState.Upgrades.ReviveSpeedMultiplier += _reviveSpeedBonusAdd;
    }

    public override void OnOwnerRevivedAllyServer(SurvivalUpgradeContext context, int stackCount, in SurvivalReviveEvent ev)
    {
        if (context.TargetState == null || stackCount <= 0) return;

        float atkBonus = _attackBuffPerStack * stackCount;
        context.TargetState.ApplyTimedAttackBuff(atkBonus, _attackBuffDurationSeconds);
        context.TargetAgent?.OnRevivedEffect(_revivedInvincibilitySeconds);

        int selfHeal = _selfHealPerStack * stackCount;
        if (selfHeal > 0 && context.TargetState.Heal(selfHeal))
        {
            context.NotifyHealthChanged(context.TargetClientId);
        }
        context.TargetAgent?.ApplyState(context.TargetState);

        // 蘇生された味方にも同じ攻撃バフと延長無敵を付与する
        if (context.AllPlayerStates != null)
        {
            for (int i = 0; i < context.AllPlayerStates.Count; i++)
            {
                var st = context.AllPlayerStates[i];
                if (st == null || st.ClientId != ev.RevivedClientId) continue;
                st.ApplyTimedAttackBuff(atkBonus, _attackBuffDurationSeconds);
                var revivedAgent = SurvivalPlayerAgent.FindByClientId(ev.RevivedClientId);
                revivedAgent?.OnRevivedEffect(_revivedInvincibilitySeconds);
                revivedAgent?.ApplyState(st);
                break;
            }
        }

        context.MarkStatesDirty();
    }
}
