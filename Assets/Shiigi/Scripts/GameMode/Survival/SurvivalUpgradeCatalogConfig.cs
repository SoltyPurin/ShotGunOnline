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

    /// <summary>
    /// 有効な能力から重み付きランダムで重複なく count 個を抽選する。
    /// 戻り値は _upgrades 内のインデックス配列。
    /// </summary>
    public int[] PickRandomIndices(int count, Dictionary<int, int> currentStacks = null)
    {
        if (_upgrades == null || _upgrades.Count == 0 || count <= 0)
        {
            return Array.Empty<int>();
        }

        var pool = new List<int>(_upgrades.Count);
        for (int i = 0; i < _upgrades.Count; i++)
        {
            ISurvivalUpgradeEffect effect = _upgrades[i];
            if (effect == null || !effect.Enabled || effect.Weight <= 0) continue;
            if (effect.MaxStacks > 0 && currentStacks != null &&
                currentStacks.TryGetValue(i, out int stacks) && stacks >= effect.MaxStacks)
            {
                continue;
            }
            pool.Add(i);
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
}
