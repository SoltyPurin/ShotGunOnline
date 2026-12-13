using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class DirectionArrow : MonoBehaviour
{
    [SerializeField, Header("プレイヤーのオブジェクト")]
    private GameObject _player = default;
    private RectTransform _rectTransform;
    private Vector3 _direction = default;
    private Vector3 _enemyPosition = default;
    public Vector3 EnemyPosition
    {
        get { return _enemyPosition; }
    }

    private void Awake()
    {
        _rectTransform = GetComponent<RectTransform>();
    }

    private void FixedUpdate()
    {
        if (_player == null) return;

        _enemyPosition = FindNearEnemy("Enemy", "MediumArmor");
        _direction = (_enemyPosition - _player.transform.position).normalized;
        float angle = Mathf.Atan2(_direction.y, _direction.x) * Mathf.Rad2Deg;
        if (_rectTransform != null)
        {
            _rectTransform.rotation = Quaternion.Euler(0, 0, angle);
        }
    }

    /// <summary>
    /// 一番近い敵を探す
    /// </summary>
    /// <param name="tagName">通常エネミーのタグの名前</param>
    /// <param name="armor">盾持ちのタグの名前</param>
    /// <returns>一番近い敵の位置</returns>
    private Vector3 FindNearEnemy(string tagName, string armor)
    {
        Vector3 playerPos = _player.transform.position;
        GameObject nearest = null;
        float minSqrDistance = float.MaxValue;

        FindNearestWithTag(tagName, playerPos, ref nearest, ref minSqrDistance);
        FindNearestWithTag(armor, playerPos, ref nearest, ref minSqrDistance);

        return nearest != null ? nearest.transform.position : Vector3.zero;
    }

    private static void FindNearestWithTag(string tag, Vector3 origin, ref GameObject nearest, ref float minSqrDistance)
    {
        GameObject[] candidates = GameObject.FindGameObjectsWithTag(tag);
        for (int i = 0; i < candidates.Length; i++)
        {
            GameObject enemy = candidates[i];
            if (enemy == null) continue;
            float sqrDist = (origin - enemy.transform.position).sqrMagnitude;
            if (sqrDist < minSqrDistance)
            {
                minSqrDistance = sqrDist;
                nearest = enemy;
            }
        }
    }
}
