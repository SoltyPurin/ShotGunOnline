using UnityEngine;

/// <summary>
/// ショットガンの見た目を大きくし、射撃の範囲（射角）とリーチ（射程）を同時に強化する能力。
/// </summary>
[CreateAssetMenu(fileName = "Upgrade_GiantGun", menuName = "ShotGunOnline/Survival Upgrades/Giant Gun")]
public class GiantGunUpgradeSO : SurvivalUpgradeEffectSO
{
    [Header("効果パラメータ")]
    [Min(0.05f)] [SerializeField] private float _gunScaleAdd = 0.35f;
    [Min(1.0f)] [SerializeField] private float _spreadMultiplierScale = 1.18f;
    [Min(1.0f)] [SerializeField] private float _rangeMultiplierScale = 1.18f;

    public override string GetDisplayDescription(int currentStacks)
    {
        int nextPct = Mathf.RoundToInt(_gunScaleAdd * (currentStacks + 1) * 100f);
        if (currentStacks <= 0)
        {
            return $"じゅうが デカくなり、はんい +18% & リーチ +18% アップ！";
        }
        return $"さらに じゅうが巨大化 (+{nextPct}%)！ はんい & リーチが さらにアップ";
    }

    public override void Apply(SurvivalUpgradeContext context)
    {
        if (context.TargetState == null) return;
        context.TargetState.Upgrades.GunScaleMultiplier += _gunScaleAdd;
        context.TargetState.Upgrades.ShotSpreadMultiplier *= _spreadMultiplierScale;
        context.TargetState.Upgrades.ShotRangeMultiplier *= _rangeMultiplierScale;
    }
}
