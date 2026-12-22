using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// レベルアップ時の3択アップグレードを管理するカタログ ScriptableObject。
/// SurvivalUpgradeEffectSO（ISurvivalUpgradeEffect 実装）のアセットをリストに追加するだけで
/// コードを変更せずにランダム3択へ組み込める。
/// </summary>
[CreateAssetMenu(fileName = "SurvivalUpgradeCatalog", menuName = "ShotGunOnline/Survival Upgrade Catalog")]
public class SurvivalUpgradeCatalogConfig : ScriptableObject
{
    [Header("抽選対象のアップグレード能力（SurvivalUpgradeEffectSO）")]
    [SerializeField] private List<SurvivalUpgradeEffectSO> _upgrades = new List<SurvivalUpgradeEffectSO>();

    public IReadOnlyList<SurvivalUpgradeEffectSO> Upgrades => _upgrades;

    public ISurvivalUpgradeEffect FindByIndex(int index)
    {
        if (_upgrades == null || index < 0 || index >= _upgrades.Count) return null;
        return _upgrades[index];
    }

    public int IndexOf(SurvivalUpgradeEffectSO effect)
    {
        if (_upgrades == null || effect == null) return -1;
        return _upgrades.IndexOf(effect);
    }

    /// <summary>
    /// 有効かつ出現条件（MaxStacks / 排他グループ / 前提カード / CanOffer）を満たす能力から
    /// 重み付きランダムで重複なく count 個を抽選する。
    /// minRarity を指定するとレア宝箱報酬など「Rare以上確定」の抽選も行える。
    /// </summary>
    public int[] PickRandomIndices(
        int count,
        IReadOnlyDictionary<int, int> currentStacks = null,
        SurvivalPlayerState playerState = null,
        SurvivalUpgradeRarity minRarity = SurvivalUpgradeRarity.Common,
        IReadOnlyList<int> excludeIndices = null,
        bool bossChestOnly = false)
    {
        if (_upgrades == null || _upgrades.Count == 0 || count <= 0)
        {
            return Array.Empty<int>();
        }

        IReadOnlyDictionary<int, int> effectiveStacks = currentStacks ?? playerState?.OwnedUpgradeStacks;

        var pool = new List<int>(_upgrades.Count);
        for (int i = 0; i < _upgrades.Count; i++)
        {
            ISurvivalUpgradeEffect effect = _upgrades[i];
            if (effect == null) continue;
            if (bossChestOnly)
            {
                if (!effect.BossChestOnly) continue;
            }
            else
            {
                if (effect.BossChestOnly) continue;
                if (effect.Rarity < minRarity) continue;
            }
            if (excludeIndices != null && ContainsIndex(excludeIndices, i)) continue;
            if (!effect.CanOffer(i, playerState, effectiveStacks, this)) continue;

            pool.Add(i);
        }

        // ボス宝箱限定スキルがすべて取得済み等で0件だった場合は、通常のEpic以上へフォールバック
        if (pool.Count == 0 && bossChestOnly)
        {
            for (int i = 0; i < _upgrades.Count; i++)
            {
                ISurvivalUpgradeEffect effect = _upgrades[i];
                if (effect == null || effect.BossChestOnly) continue;
                if (effect.Rarity < SurvivalUpgradeRarity.Epic) continue;
                if (excludeIndices != null && ContainsIndex(excludeIndices, i)) continue;
                if (!effect.CanOffer(i, playerState, effectiveStacks, this)) continue;
                pool.Add(i);
            }
        }

        // minRarity で絞り込んだ結果候補が0件だった場合は通常条件へフォールバックして空提示を防ぐ
        if (pool.Count == 0 && (minRarity > SurvivalUpgradeRarity.Common || bossChestOnly))
        {
            for (int i = 0; i < _upgrades.Count; i++)
            {
                ISurvivalUpgradeEffect effect = _upgrades[i];
                if (effect == null || effect.BossChestOnly) continue;
                if (!effect.CanOffer(i, playerState, effectiveStacks, this)) continue;
                pool.Add(i);
            }
        }

        int pickCount = Mathf.Min(count, pool.Count);
        int[] result = new int[pickCount];

        for (int k = 0; k < pickCount; k++)
        {
            int totalWeight = 0;
            for (int i = 0; i < pool.Count; i++)
            {
                totalWeight += Mathf.Max(1, _upgrades[pool[i]].Weight);
            }

            int roll = UnityEngine.Random.Range(0, totalWeight);
            int chosenPoolPos = 0;
            for (int i = 0; i < pool.Count; i++)
            {
                int w = Mathf.Max(1, _upgrades[pool[i]].Weight);
                if (roll < w)
                {
                    chosenPoolPos = i;
                    break;
                }
                roll -= w;
            }

            result[k] = pool[chosenPoolPos];
            pool.RemoveAt(chosenPoolPos);
        }

        return result;
    }

    private static bool ContainsIndex(IReadOnlyList<int> list, int target)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] == target) return true;
        }
        return false;
    }
}
