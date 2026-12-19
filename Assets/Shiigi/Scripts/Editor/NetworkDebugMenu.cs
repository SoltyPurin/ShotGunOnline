using UnityEditor;
using UnityEngine;

/// <summary>
/// エディタ上でのネットワークデバッグ用メニューを提供する。
/// </summary>
public static class NetworkDebugMenu
{
    private const string ForceWssMenuPath = "Tools/Network/Force WSS (TCP) in Editor";
    // RelayUdpConnectivityProbe.EditorForceWssPrefKey と同一キー（ShotGun.Editor.asmdef から Assembly-CSharp を参照しないため直接定義）
    private const string ForceWssPrefKey = "ShotGunOnline.Network.ForceWssInEditor";

    [MenuItem(ForceWssMenuPath, false, 100)]
    private static void ToggleForceWssInEditor()
    {
        bool next = !EditorPrefs.GetBool(ForceWssPrefKey, false);
        EditorPrefs.SetBool(ForceWssPrefKey, next);
        Menu.SetChecked(ForceWssMenuPath, next);

        Debug.Log(next
            ? "[NetworkDebug] エディタでの Relay 接続を WSS (TCP) 強制モードにしました（次回のルーム作成・参加から適用）。"
            : "[NetworkDebug] エディタでの WSS (TCP) 強制モードを解除しました（通常の DTLS/UDP 優先に戻ります）。");
    }

    [MenuItem(ForceWssMenuPath, true, 100)]
    private static bool ValidateToggleForceWssInEditor()
    {
        bool current = EditorPrefs.GetBool(ForceWssPrefKey, false);
        Menu.SetChecked(ForceWssMenuPath, current);
        return true;
    }
}
