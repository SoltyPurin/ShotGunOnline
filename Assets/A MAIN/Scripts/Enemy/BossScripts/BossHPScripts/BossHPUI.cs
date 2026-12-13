using Unity.Netcode;
using UnityEngine;

public class BossHPUI : EnemyDamageUI
{
    [SerializeField, Header("ウェーブ取得用のスクリプト")]
    private WaveManager _waveManager = default;

    [SerializeField, Header("ボスのHP表示用のキャンバス")]
    private GameObject _canvas = default;

    private GameObject _bossObject = default;
    private BossHP _bossHP = default;
    private bool _isSearchBossWave = false;

    private void Start()
    {
        _canvas.SetActive(false);
    }

    private void FixedUpdate()
    {
        if (!_isSearchBossWave && _waveManager.IsBossWave)
        {
            FindBoss();
        }
    }

    /// <summary>
    /// ボス探して代入
    /// </summary>
    public void FindBoss()
    {
        _bossObject = GameObject.FindWithTag("Boss");
        if (_bossObject != null)
        {
            UnsubscribeBossHP();
            _isSearchBossWave = true;
            _canvas.SetActive(true);
            _bossHP = _bossObject.GetComponent<BossHP>();

            // 初期化とイベント登録
            if (_bossHP != null)
            {
                Initialize();
            }
        }
    }

    private void Initialize()
    {
        float maxHp = _bossHP.MaxHP.Value > 0 ? _bossHP.MaxHP.Value : _bossHP.EnemyHP.Value;
        _hpSlider.maxValue = maxHp;
        _hpSlider.value = _bossHP.EnemyHP.Value;

        // 値が変更された時だけ自動で発火するイベントを登録
        _bossHP.EnemyHP.OnValueChanged += OnHPChanged;
        _bossHP.MaxHP.OnValueChanged += OnMaxHPChanged;
    }

    // HPが変化した時だけ実行される軽量な処理
    private void OnHPChanged(float previousValue, float newValue)
    {
        UpdateHP(newValue);
    }

    private void OnMaxHPChanged(float previousValue, float newValue)
    {
        if (newValue > 0)
        {
            UpdateHP(_bossHP != null ? _bossHP.EnemyHP.Value : _hpSlider.value, newValue);
        }
    }

    [ClientRpc]
    public void CanvasDeactiveClientRpc()
    {
        Debug.Log(
      $"CanvasDeactiveClientRpc実行 IsServer:{IsServer} IsClient:{IsClient}"
  );

        UnsubscribeBossHP();
        _isSearchBossWave = false;

        if (_canvas == null)
        {
            Debug.LogError("Canvasがnullです");
            return;
        }

        _canvas.SetActive(false);

        Debug.Log($"CanvasのActive状態：{_canvas.activeSelf}");
        //_canvas.SetActive(false);
    }

    private void UnsubscribeBossHP()
    {
        if (_bossHP != null)
        {
            if (_bossHP.EnemyHP != null)
            {
                _bossHP.EnemyHP.OnValueChanged -= OnHPChanged;
            }
            if (_bossHP.MaxHP != null)
            {
                _bossHP.MaxHP.OnValueChanged -= OnMaxHPChanged;
            }
        }
    }

    private void OnDestroy()
    {
        // オブジェクト破棄時にイベント解除（メモリリーク防止）
        UnsubscribeBossHP();
    }
}
