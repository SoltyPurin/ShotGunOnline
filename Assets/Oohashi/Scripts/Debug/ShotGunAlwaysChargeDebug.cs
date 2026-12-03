#if UNITY_EDITOR || DEVELOPMENT_BUILD
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// ショットガンのチャージを押しっぱなしにするやつ
/// ShotGunRapidFireDebug.csの関数をいくつか拝借しました
/// リリースビルドには含まれない
/// </summary>
 [DisallowMultipleComponent]
public class ShotGunAlwaysChargeDebug : MonoBehaviour
{
    [SerializeField, Header("入力参照")]
    private InputPlayerShot _input = default;

    [Header("チャージ設定")]
    [Tooltip("チャージ押しっぱなしのON/OFF(ONでチャージしっぱなしになる)")]
    private bool _isAlwaysCharge = false;

    [Header("ショートカットキー設定")]
    [Tooltip("チャージ状態のONOFF切り替え")]
    [SerializeField] private KeyCode _toggleModeKey = KeyCode.F1;


    private void Awake()
    {
        if(_input == null)
        {
            _input = GetComponent<InputPlayerShot>();
        }
    }

    private void Update()
    {
        if (IsKeyDownLegacyOrNew(_toggleModeKey, Key.F6))
        {
            _isAlwaysCharge = !_isAlwaysCharge;
            Debug.Log($"<color=#00ff88>[ShotgunDebug]</color> チャージモード: {(_isAlwaysCharge ? "ON" : "OFF")}");
        }

        if (_isAlwaysCharge)
        {
            _input.ShotGunChargeAlwaysDebug();
        }
    }
    private static bool IsKeyDownLegacyOrNew(KeyCode legacyKey, Key fallbackNewKey)
    {
        if (Keyboard.current != null)
        {
            Key mapped = MapKeyCodeToInputSystemKey(legacyKey, fallbackNewKey);
            var control = Keyboard.current[mapped];
            if (control != null && control.wasPressedThisFrame)
            {
                return true;
            }
        }
        return Input.GetKeyDown(legacyKey);
    }

    private static Key MapKeyCodeToInputSystemKey(KeyCode legacyKey, Key fallbackKey)
    {
        switch (legacyKey)
        {
            case KeyCode.Return: return Key.Enter;
            case KeyCode.Alpha0: return Key.Digit0;
            case KeyCode.Alpha1: return Key.Digit1;
            case KeyCode.Alpha2: return Key.Digit2;
            case KeyCode.Alpha3: return Key.Digit3;
            case KeyCode.Alpha4: return Key.Digit4;
            case KeyCode.Alpha5: return Key.Digit5;
            case KeyCode.Alpha6: return Key.Digit6;
            case KeyCode.Alpha7: return Key.Digit7;
            case KeyCode.Alpha8: return Key.Digit8;
            case KeyCode.Alpha9: return Key.Digit9;
        }

        if (System.Enum.TryParse(legacyKey.ToString(), ignoreCase: true, out Key parsed) && parsed != Key.None)
        {
            return parsed;
        }
        return fallbackKey;
    }

}
#endif