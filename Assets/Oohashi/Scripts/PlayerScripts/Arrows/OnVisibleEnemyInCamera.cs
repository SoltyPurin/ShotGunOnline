using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class OnVisibleEnemyInCamera : MonoBehaviour
{
    [SerializeField, Header("敵の方向を示す矢印")]
    private GameObject _arrow = default;
    [SerializeField, Header("矢印のスクリプト")]
    private DirectionArrow _directionArrow = default;
    private Camera _mainCamera;

    private void Awake()
    {
        _mainCamera = Camera.main;
    }

    private void Update()
    {
        if (_mainCamera == null)
        {
            _mainCamera = Camera.main;
            if (_mainCamera == null) return;
        }

        Vector3 pos = _mainCamera.WorldToViewportPoint(_directionArrow.EnemyPosition);
        bool isOnScreen = pos.z > 0 && pos.x >= 0 && pos.x <= 1 && pos.y >= 0 && pos.y <= 1;
        bool shouldShow = !isOnScreen;

        if (_arrow != null && _arrow.activeSelf != shouldShow)
        {
            _arrow.SetActive(shouldShow);
        }
    }
}
