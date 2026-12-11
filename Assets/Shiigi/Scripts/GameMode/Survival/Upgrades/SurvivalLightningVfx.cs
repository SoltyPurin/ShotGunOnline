using UnityEngine;

/// <summary>
/// 2D見下ろし視点向けの軽量プロシージャル稲妻・落雷エフェクト（2層 LineRenderer 発光＋微振動フェードアウト）。
/// サンダーストライク（落雷柱）やチェインスパーク（連鎖電撃）で使用する。
/// </summary>
public class SurvivalLightningVfx : MonoBehaviour
{
    private static Material s_cachedLineMaterial;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticCache()
    {
        s_cachedLineMaterial = null;
    }

    private LineRenderer _glowLine;
    private LineRenderer _coreLine;
    private Vector3 _startPos;
    private Vector3 _endPos;
    private Color _glowColor;
    private Color _coreColor;
    private float _duration;
    private float _elapsed;
    private float _jitterTimer;
    private float _jitterAmplitude;
    private int _segments;

    public static SurvivalLightningVfx SpawnBolt(
        Vector3 start,
        Vector3 end,
        Color coreColor,
        Color glowColor,
        float baseWidth = 0.24f,
        float duration = 0.22f,
        float jitterAmplitude = 0.35f,
        int segments = 8)
    {
        var go = new GameObject("SurvivalLightningVfx");
        var vfx = go.AddComponent<SurvivalLightningVfx>();
        vfx._startPos = start;
        vfx._endPos = end;
        vfx._coreColor = coreColor;
        vfx._glowColor = glowColor;
        vfx._duration = Mathf.Max(0.08f, duration);
        vfx._jitterAmplitude = Mathf.Max(0.05f, jitterAmplitude);
        vfx._segments = Mathf.Clamp(segments, 4, 16);

        Material mat = GetOrCreateLineMaterial();

        var glowGo = new GameObject("GlowLine");
        glowGo.transform.SetParent(go.transform, false);
        vfx._glowLine = ConfigureLineRenderer(glowGo.AddComponent<LineRenderer>(), mat, baseWidth * 2.1f, glowColor, 17, vfx._segments + 1);

        var coreGo = new GameObject("CoreLine");
        coreGo.transform.SetParent(go.transform, false);
        vfx._coreLine = ConfigureLineRenderer(coreGo.AddComponent<LineRenderer>(), mat, baseWidth * 0.72f, coreColor, 18, vfx._segments + 1);

        vfx.RebuildJaggedPositions();
        return vfx;
    }

    public static void SpawnThunderPillar(Vector3 impactPosition, float impactRadius)
    {
        Vector3 skyStart = impactPosition + new Vector3(Random.Range(-0.4f, 0.4f), 9.5f, 0f);
        SpawnBolt(
            skyStart,
            impactPosition,
            coreColor: new Color(1.0f, 1.0f, 0.92f, 1f),
            glowColor: new Color(1.0f, 0.86f, 0.22f, 0.92f),
            baseWidth: 0.34f,
            duration: 0.26f,
            jitterAmplitude: 0.45f,
            segments: 10);

        SurvivalExplosionRingVfx.Spawn(impactPosition, impactRadius, new Color(1.0f, 0.88f, 0.26f, 0.95f));
    }

    public static void SpawnVioletThunderPillar(Vector3 impactPosition, float impactRadius)
    {
        Vector3 skyStart = impactPosition + new Vector3(Random.Range(-0.55f, 0.55f), 10.5f, 0f);
        SpawnBolt(
            skyStart,
            impactPosition,
            coreColor: new Color(0.98f, 0.86f, 1.0f, 1f),
            glowColor: new Color(0.72f, 0.22f, 1.0f, 0.96f),
            baseWidth: 0.44f,
            duration: 0.32f,
            jitterAmplitude: 0.55f,
            segments: 11);

        SurvivalExplosionRingVfx.Spawn(impactPosition, impactRadius, new Color(0.76f, 0.26f, 1.0f, 0.96f));
    }

    public static void SpawnChainSpark(Vector3 fromPos, Vector3 toPos)
    {
        SpawnBolt(
            fromPos,
            toPos,
            coreColor: new Color(0.92f, 0.99f, 1.0f, 1f),
            glowColor: new Color(0.24f, 0.86f, 1.0f, 0.92f),
            baseWidth: 0.16f,
            duration: 0.18f,
            jitterAmplitude: 0.28f,
            segments: 7);
    }

    public static void SpawnGoldenChainSpark(Vector3 fromPos, Vector3 toPos)
    {
        SpawnBolt(
            fromPos,
            toPos,
            coreColor: new Color(1.0f, 1.0f, 0.96f, 1f),
            glowColor: new Color(1.0f, 0.95f, 0.20f, 1f),
            baseWidth: 0.28f,
            duration: 0.26f,
            jitterAmplitude: 0.36f,
            segments: 8);

        SurvivalExplosionRingVfx.Spawn(toPos, 0.95f, new Color(1.0f, 0.94f, 0.22f, 0.95f));
    }

    public static void SpawnCrimsonNovaBurst(Vector3 center, float radius)
    {
        SurvivalExplosionRingVfx.Spawn(center, radius, new Color(1.0f, 0.12f, 0.28f, 0.98f));
        SurvivalExplosionRingVfx.Spawn(center, radius * 0.68f, new Color(1.0f, 0.82f, 0.88f, 0.95f));

        const int rays = 6;
        float baseAngle = Random.Range(0f, Mathf.PI * 2f);
        for (int i = 0; i < rays; i++)
        {
            float ang = baseAngle + (Mathf.PI * 2f * i / rays);
            Vector3 tip = center + new Vector3(Mathf.Cos(ang) * radius * 0.95f, Mathf.Sin(ang) * radius * 0.95f, 0f);
            SpawnBolt(
                center,
                tip,
                coreColor: new Color(1.0f, 0.92f, 0.95f, 1f),
                glowColor: new Color(1.0f, 0.12f, 0.30f, 0.98f),
                baseWidth: 0.22f,
                duration: 0.24f,
                jitterAmplitude: 0.28f,
                segments: 5);
        }
    }

    private void Update()
    {
        _elapsed += Time.deltaTime;
        _jitterTimer += Time.deltaTime;

        if (_jitterTimer >= 0.045f)
        {
            _jitterTimer = 0f;
            RebuildJaggedPositions();
        }

        float t = Mathf.Clamp01(_elapsed / _duration);
        float alpha = 1f - t * t;

        ApplyAlpha(_glowLine, _glowColor, alpha);
        ApplyAlpha(_coreLine, _coreColor, alpha);

        if (_elapsed >= _duration)
        {
            Destroy(gameObject);
        }
    }

    private void RebuildJaggedPositions()
    {
        Vector3 delta = _endPos - _startPos;
        Vector3 perp = new Vector3(-delta.y, delta.x, 0f);
        if (perp.sqrMagnitude > 0.0001f)
        {
            perp.Normalize();
        }
        else
        {
            perp = Vector3.right;
        }

        int pointCount = _segments + 1;
        for (int i = 0; i < pointCount; i++)
        {
            float frac = (float)i / _segments;
            Vector3 p = Vector3.Lerp(_startPos, _endPos, frac);
            if (i > 0 && i < _segments)
            {
                float envelope = Mathf.Sin(frac * Mathf.PI);
                p += perp * Random.Range(-_jitterAmplitude, _jitterAmplitude) * envelope;
            }
            p.z = -0.1f;

            if (_glowLine != null) _glowLine.SetPosition(i, p);
            if (_coreLine != null) _coreLine.SetPosition(i, p);
        }
    }

    private static LineRenderer ConfigureLineRenderer(
        LineRenderer lr,
        Material mat,
        float width,
        Color color,
        int sortingOrder,
        int positionCount)
    {
        lr.useWorldSpace = true;
        lr.positionCount = positionCount;
        lr.startWidth = width;
        lr.endWidth = width * 0.75f;
        lr.numCapVertices = 2;
        lr.numCornerVertices = 2;
        lr.sortingOrder = sortingOrder;
        if (mat != null)
        {
            lr.sharedMaterial = mat;
        }
        lr.startColor = color;
        lr.endColor = color;
        return lr;
    }

    private static void ApplyAlpha(LineRenderer lr, Color baseColor, float alphaMultiplier)
    {
        if (lr == null) return;
        Color c = baseColor;
        c.a = baseColor.a * alphaMultiplier;
        lr.startColor = c;
        lr.endColor = c;
    }

    private static Material GetOrCreateLineMaterial()
    {
        if (s_cachedLineMaterial != null) return s_cachedLineMaterial;

        // 暗いダンジョン内でも発光色が沈まないよう URP 2D Unlit を優先する
        Shader shader = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default")
                     ?? Shader.Find("Sprites/Default");
        if (shader != null)
        {
            s_cachedLineMaterial = new Material(shader)
            {
                hideFlags = HideFlags.HideAndDontSave,
            };
            return s_cachedLineMaterial;
        }

        // フォールバック: ビルド時にシェーダーが剥がれても確実に含まれる SpriteRenderer 標準マテリアルを取得
        var probeGo = new GameObject("TempSpriteMatProbe") { hideFlags = HideFlags.HideAndDontSave };
        var probeSr = probeGo.AddComponent<SpriteRenderer>();
        Material defaultSpriteMat = probeSr.sharedMaterial;
        Destroy(probeGo);

        if (defaultSpriteMat != null)
        {
            s_cachedLineMaterial = defaultSpriteMat;
            return s_cachedLineMaterial;
        }

        Shader internalShader = Shader.Find("Hidden/Internal-Colored");
        if (internalShader != null)
        {
            s_cachedLineMaterial = new Material(internalShader)
            {
                hideFlags = HideFlags.HideAndDontSave,
            };
        }
        return s_cachedLineMaterial;
    }
}
