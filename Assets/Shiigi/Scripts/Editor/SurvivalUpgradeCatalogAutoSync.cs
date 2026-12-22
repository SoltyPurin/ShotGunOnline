#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Assets/Shiigi/Data/Upgrades 配下の SurvivalUpgradeEffectSO アセットの追加・削除・移動を検知し、
/// SurvivalUpgradeCatalog.asset の _upgrades リストを自動同期するエディタ拡張。
/// これにより新規スキルアセットを作成するだけで抽選候補・スキル一覧UIの両方へ自動反映される。
/// </summary>
public sealed class SurvivalUpgradeCatalogAutoSync : AssetPostprocessor
{
    private const string UpgradesFolderPath = "Assets/Shiigi/Data/Upgrades";
    private const string CatalogAssetPath = "Assets/Shiigi/Data/SurvivalUpgradeCatalog.asset";

    private static bool _syncScheduled;

    private static void OnPostprocessAllAssets(
        string[] importedAssets,
        string[] deletedAssets,
        string[] movedAssets,
        string[] movedFromAssetPaths)
    {
        if (_syncScheduled) return;

        if (TouchesUpgradesFolder(importedAssets) ||
            TouchesUpgradesFolder(deletedAssets) ||
            TouchesUpgradesFolder(movedAssets) ||
            TouchesUpgradesFolder(movedFromAssetPaths))
        {
            _syncScheduled = true;
            EditorApplication.delayCall += RunDelayedSync;
        }
    }

    private static void RunDelayedSync()
    {
        _syncScheduled = false;
        SyncCatalog(logIfUnchanged: false);
    }

    [MenuItem("Tools/ShotGunOnline/Sync Survival Upgrade Catalog")]
    public static void SyncCatalogMenu()
    {
        SyncCatalog(logIfUnchanged: true);
    }

    public static void SyncCatalog(bool logIfUnchanged = false)
    {
        var catalog = AssetDatabase.LoadAssetAtPath<ScriptableObject>(CatalogAssetPath);
        if (catalog == null) return;

        string[] guids = AssetDatabase.FindAssets("t:SurvivalUpgradeEffectSO", new[] { UpgradesFolderPath });
        var discovered = new List<ScriptableObject>(guids.Length);
        var discoveredSet = new HashSet<ScriptableObject>();

        for (int i = 0; i < guids.Length; i++)
        {
            string path = AssetDatabase.GUIDToAssetPath(guids[i]);
            var asset = AssetDatabase.LoadAssetAtPath<ScriptableObject>(path);
            if (asset != null && discoveredSet.Add(asset))
            {
                discovered.Add(asset);
            }
        }

        discovered.Sort((a, b) => string.CompareOrdinal(a.name, b.name));

        var so = new SerializedObject(catalog);
        SerializedProperty listProp = so.FindProperty("_upgrades");
        if (listProp == null || !listProp.isArray) return;

        // 既存の並び順を維持しつつ、削除済み(null)や重複を除去し、未登録の新規アセットを末尾に追加する
        var merged = new List<ScriptableObject>(discovered.Count);
        var seen = new HashSet<ScriptableObject>();

        for (int i = 0; i < listProp.arraySize; i++)
        {
            var existing = listProp.GetArrayElementAtIndex(i).objectReferenceValue as ScriptableObject;
            if (existing != null && discoveredSet.Contains(existing) && seen.Add(existing))
            {
                merged.Add(existing);
            }
        }

        for (int i = 0; i < discovered.Count; i++)
        {
            if (seen.Add(discovered[i]))
            {
                merged.Add(discovered[i]);
            }
        }

        bool changed = listProp.arraySize != merged.Count;
        if (!changed)
        {
            for (int i = 0; i < merged.Count; i++)
            {
                if (listProp.GetArrayElementAtIndex(i).objectReferenceValue != merged[i])
                {
                    changed = true;
                    break;
                }
            }
        }

        if (!changed)
        {
            if (logIfUnchanged)
            {
                Debug.Log($"[SurvivalUpgradeCatalogAutoSync] カタログは最新です（全 {merged.Count} 件）。");
            }
            return;
        }

        listProp.arraySize = merged.Count;
        for (int i = 0; i < merged.Count; i++)
        {
            listProp.GetArrayElementAtIndex(i).objectReferenceValue = merged[i];
        }

        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(catalog);
        AssetDatabase.SaveAssets();
        Debug.Log($"[SurvivalUpgradeCatalogAutoSync] SurvivalUpgradeCatalog を自動同期しました（全 {merged.Count} 件）。");
    }

    private static bool TouchesUpgradesFolder(string[] paths)
    {
        if (paths == null) return false;
        for (int i = 0; i < paths.Length; i++)
        {
            string p = paths[i];
            if (!string.IsNullOrEmpty(p) &&
                p.StartsWith(UpgradesFolderPath, StringComparison.OrdinalIgnoreCase) &&
                p.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}
#endif
