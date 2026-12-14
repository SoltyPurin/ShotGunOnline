using UnityEngine;

/// <summary>
/// 経験値ソウルの回収範囲を広げ、ソウル取得時に一時的な移動速度バフを得るカード。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_SoulStorm", menuName = "ShotGunOnline/Survival Upgrades/Soul Storm")]
public class SoulStormUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(0.05f)] [SerializeField] private float _collectRadiusBonusAdd = 0.35f;
    [Min(0.05f)] [SerializeField] private float _baseSpeedBuffBonus = 0.20f;
    [Min(0f)] [SerializeField] private float _speedBuffPerExtraStack = 0.05f;
    [Min(0.5f)] [SerializeField] private float _speedBuffDurationSeconds = 2.2f;

    public override string GetDisplayDescription(int currentStacks)
    {
        int radiusPct = Mathf.RoundToInt(_collectRadiusBonusAdd * 100f);
        int nextSpeedPct = Mathf.RoundToInt((_baseSpeedBuffBonus + _speedBuffPerExtraStack * currentStacks) * 100f);
        if (currentStacks <= 0)
        {
            return $"ソウルはんい +{radiusPct}%・とると {_speedBuffDurationSeconds:0.0}びょう いどう +{nextSpeedPct}%";
        }

        int prevSpeedPct = Mathf.RoundToInt((_baseSpeedBuffBonus + _speedBuffPerExtraStack * (currentStacks - 1)) * 100f);
        return $"ソウルはんい さらに+{radiusPct}%・かそく +{prevSpeedPct}% → +{nextSpeedPct}%";
    }

    public override void Apply(SurvivalUpgradeContext context)
    {
        if (context.TargetState == null) return;
        context.TargetState.Upgrades.SoulCollectRadiusMultiplier += _collectRadiusBonusAdd;
    }

    public override void OnOwnerCollectedSoulServer(SurvivalUpgradeContext context, int stackCount, in SurvivalSoulCollectEvent ev)
    {
        if (context.TargetState == null || stackCount <= 0) return;

        int extraStacks = Mathf.Max(0, stackCount - 1);
        float buffBonus = _baseSpeedBuffBonus + _speedBuffPerExtraStack * extraStacks;
        context.TargetState.ApplyTimedMoveSpeedBuff(buffBonus, _speedBuffDurationSeconds);
        context.TargetAgent?.ApplyState(context.TargetState);
        context.MarkStatesDirty();
    }
}
