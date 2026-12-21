using UnityEngine;

/// <summary>
/// 敵を倒すたびに自分のHPを回復するサステイン系トリガーカード。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_VampireHeal", menuName = "ShotGunOnline/Survival Upgrades/Vampire Heal")]
public class VampireHealUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ（1スタックあたり回復量）")]
    [Min(1)] [SerializeField] private int _healNormalEnemy = 1;
    [Min(1)] [SerializeField] private int _healMiddleBoss = 4;
    [Min(1)] [SerializeField] private int _healBoss = 10;

    [Header("クールタイム")]
    [Min(0f)] [SerializeField] private float _cooldownSeconds = 1.0f;

    public override bool HasSkillCooldown => _cooldownSeconds > 0f;
    public override string CooldownShortLabel => "きゅうけつ";

    public override string GetDisplayDescription(int currentStacks)
    {
        int nextHeal = _healNormalEnemy * (currentStacks + 1);
        if (currentStacks <= 0)
        {
            return $"てきを たおすと HP +{nextHeal} かいふく（CT {_cooldownSeconds:0.0}びょう / ボスは大かいふく）";
        }

        int prevHeal = _healNormalEnemy * currentStacks;
        return $"げきは時かいふく HP +{prevHeal} → +{nextHeal}（CT {_cooldownSeconds:0.0}びょう）";
    }

    public override void Apply(SurvivalUpgradeContext context)
    {
        // トリガー型パッシブのため所持スタックのみ記録する
    }

    public override void OnOwnerKilledEnemyServer(SurvivalUpgradeContext context, int stackCount, in SurvivalKillEvent ev)
    {
        if (context.TargetState == null || stackCount <= 0) return;

        // すでにHP満タンならクールタイムを消費しない
        if (context.TargetState.IsIncapacitated || context.TargetState.CurrentHp >= context.TargetState.MaxHp)
        {
            return;
        }

        if (_cooldownSeconds > 0f && !context.TargetState.TryConsumeSkillCooldown(Id, _cooldownSeconds))
        {
            return;
        }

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
