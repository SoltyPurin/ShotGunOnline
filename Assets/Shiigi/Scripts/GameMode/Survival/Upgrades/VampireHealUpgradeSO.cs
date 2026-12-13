using UnityEngine;

/// <summary>
/// 敵を倒すたびに自分のHPを回復するサステイン系トリガーカード。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_VampireHeal", menuName = "ShotGunOnline/Survival Upgrades/Vampire Heal")]
public class VampireHealUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ（1スタックあたり回復量）")]
    [Min(1)] [SerializeField] private int _healNormalEnemy = 3;
    [Min(1)] [SerializeField] private int _healMiddleBoss = 8;
    [Min(1)] [SerializeField] private int _healBoss = 20;

    public override string GetDisplayDescription(int currentStacks)
    {
        int nextHeal = _healNormalEnemy * (currentStacks + 1);
        if (currentStacks <= 0)
        {
            return $"てきを たおすたびに HP +{nextHeal} かいふく（ボスは大かいふく）";
        }

        int prevHeal = _healNormalEnemy * currentStacks;
        return $"げきは時かいふく HP +{prevHeal} → +{nextHeal} にアップ";
    }

    public override void Apply(SurvivalUpgradeContext context)
    {
        // トリガー型パッシブのため所持スタックのみ記録する
    }

    public override void OnOwnerKilledEnemyServer(SurvivalUpgradeContext context, int stackCount, in SurvivalKillEvent ev)
    {
        if (context.TargetState == null || stackCount <= 0) return;

        int baseHeal = ev.EnemyType switch
        {
            EnemyType.Boss => _healBoss,
            EnemyType.Middle => _healMiddleBoss,
            _ => _healNormalEnemy,
        };

        int healAmount = Mathf.Max(1, baseHeal * stackCount);
        if (context.TargetState.Heal(healAmount))
        {
            context.TargetAgent?.ApplyState(context.TargetState);
            context.NotifyHealthChanged(context.TargetClientId);
            context.MarkStatesDirty();
        }
    }
}
