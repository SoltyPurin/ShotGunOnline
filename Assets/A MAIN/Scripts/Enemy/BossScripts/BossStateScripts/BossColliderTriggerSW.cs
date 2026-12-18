using Unity.Netcode;
using UnityEngine;

public class BossColliderTriggerSW : NetworkBehaviour
{
    [SerializeField, Header("Boss自身の当たり判定")]
    internal CircleCollider2D _bossCollider;
}
