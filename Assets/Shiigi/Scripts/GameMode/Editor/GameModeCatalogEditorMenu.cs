using System.IO;
using Unity.Netcode;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Resources/GameModeCatalog.asset を生成・選択するエディタメニュー。
/// </summary>
public static class GameModeCatalogEditorMenu
{
    private const string CatalogAssetPath = "Assets/Resources/GameModeCatalog.asset";

    [MenuItem("ShotGunOnline/GameMode/Create or Reset Default Catalog")]
    public static void CreateOrUpdateDefaultCatalog()
    {
        EnsureFolderExists("Assets/Resources");

        var catalog = AssetDatabase.LoadAssetAtPath<GameModeCatalogSO>(CatalogAssetPath);
        if (catalog == null)
        {
            catalog = ScriptableObject.CreateInstance<GameModeCatalogSO>();
            AssetDatabase.CreateAsset(catalog, CatalogAssetPath);
        }

        if (catalog.EditableModes.Count == 0)
        {
            catalog.EditableModes.AddRange(GameModeCatalogSO.CreateDefaultEntries());
        }

        EditorUtility.SetDirty(catalog);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Selection.activeObject = catalog;
        EditorGUIUtility.PingObject(catalog);
        Debug.Log($"[GameModeCatalogEditor] カタログを準備しました: {CatalogAssetPath}");
    }

    [MenuItem("ShotGunOnline/GameMode/Select Catalog Asset")]
    public static void SelectCatalogAsset()
    {
        var catalog = AssetDatabase.LoadAssetAtPath<GameModeCatalogSO>(CatalogAssetPath);
        if (catalog == null)
        {
            CreateOrUpdateDefaultCatalog();
            return;
        }

        Selection.activeObject = catalog;
        EditorGUIUtility.PingObject(catalog);
    }

    /// <summary>
    /// シーンを複製して新しいゲームモードシーンを作成した際、シーン内 PrefabInstance（NetworkSyncManager 等）の
    /// GlobalObjectIdHash 更新がシーン未保存のまま残る NGO の仕様を補い、開いているシーンの NetworkObject を再記録・保存する。
    /// </summary>
    [MenuItem("ShotGunOnline/GameMode/Save Active Scene NetworkObject Hashes")]
    public static void SaveActiveSceneNetworkObjectHashes()
    {
        var scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || !scene.isLoaded) return;

        var netObjects = Object.FindObjectsByType<NetworkObject>(FindObjectsInactive.Include);
        for (int i = 0; i < netObjects.Length; i++)
        {
            var netObj = netObjects[i];
            if (netObj == null || netObj.gameObject.scene != scene) continue;

            if (PrefabUtility.IsPartOfAnyPrefab(netObj))
            {
                PrefabUtility.RecordPrefabInstancePropertyModifications(netObj);
            }
            EditorUtility.SetDirty(netObj);
        }

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Debug.Log($"[GameModeCatalogEditor] シーン '{scene.name}' 内の NetworkObject ({netObjects.Length} 件) の変更を記録・保存しました。");
    }

    private static void EnsureFolderExists(string folderPath)
    {
        if (AssetDatabase.IsValidFolder(folderPath)) return;

        string parent = Path.GetDirectoryName(folderPath)?.Replace('\\', '/');
        string folderName = Path.GetFileName(folderPath);
        if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent))
        {
            EnsureFolderExists(parent);
        }
        AssetDatabase.CreateFolder(parent, folderName);
    }
}
