using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

public class ClickDetect : MonoBehaviour
{
    private void Update()
    {
        // 左クリックを検知（New Input System の場合は Mouse.current.leftButton.wasPressedThisFrame）
        if (Mouse.current.leftButton.wasPressedThisFrame)
        {
            GameObject selected = EventSystem.current.currentSelectedGameObject;
            if (selected != null && selected.TryGetComponent(out Button button))
            {
                button.onClick.Invoke();
            }
        }
    }
}
