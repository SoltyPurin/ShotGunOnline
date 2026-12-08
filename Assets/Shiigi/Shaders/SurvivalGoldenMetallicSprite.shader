Shader "Sprites/SurvivalGoldenMetallic"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)
        _FlashAmount ("Flash Amount", Range(0, 1)) = 0
        _ShadowGold ("Shadow Gold", Color) = (0.42, 0.24, 0.04, 1)
        _MidGold ("Mid Gold", Color) = (0.98, 0.74, 0.16, 1)
        _HighGold ("Highlight Gold", Color) = (1.0, 0.96, 0.68, 1)
        _SheenSpeed ("Sheen Speed", Float) = 2.6
        _SheenStrength ("Sheen Strength", Range(0, 2)) = 0.85
        _RimColor ("Rim Glow Color", Color) = (1.0, 0.92, 0.45, 1)
        _RimStrength ("Rim Glow Strength", Range(0, 2)) = 0.95
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "True"
        }

        Cull Off
        Lighting Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            float4 _MainTex_TexelSize;

            fixed4 _Color;
            float _FlashAmount;
            fixed4 _ShadowGold;
            fixed4 _MidGold;
            fixed4 _HighGold;
            float _SheenSpeed;
            float _SheenStrength;
            fixed4 _RimColor;
            float _RimStrength;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                float2 localPos : TEXCOORD1;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.color = v.color * _Color;
                o.localPos = v.vertex.xy;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                fixed4 tex = tex2D(_MainTex, i.uv);
                float alpha = tex.a * i.color.a;

                // 元スプライトの明度をメタリックゴールドの3段階グラデーションへ変換
                float lum = dot(tex.rgb, float3(0.299, 0.587, 0.114));
                float metallicCurve = saturate(pow(lum, 0.78) * 1.15);

                fixed3 goldColor = metallicCurve < 0.5
                    ? lerp(_ShadowGold.rgb, _MidGold.rgb, metallicCurve * 2.0)
                    : lerp(_MidGold.rgb, _HighGold.rgb, (metallicCurve - 0.5) * 2.0);

                // 斜めに走るメタリック光沢（シマー）
                float diag = i.localPos.x * 1.4 + i.localPos.y * 1.1;
                float wave = sin(diag * 3.2 - _Time.y * _SheenSpeed);
                float sheenBand = pow(saturate(wave * 0.5 + 0.5), 7.0);
                float sparkle = pow(saturate(sin(diag * 7.5 + _Time.y * (_SheenSpeed * 1.7)) * 0.5 + 0.5), 14.0);
                goldColor += _HighGold.rgb * (sheenBand * _SheenStrength + sparkle * 0.45);

                // シルエット周辺に明るい金色の縁取りグロウを追加
                float2 stepUv = _MainTex_TexelSize.xy * 1.6;
                float nAlpha =
                    tex2D(_MainTex, i.uv + float2(stepUv.x, 0)).a +
                    tex2D(_MainTex, i.uv - float2(stepUv.x, 0)).a +
                    tex2D(_MainTex, i.uv + float2(0, stepUv.y)).a +
                    tex2D(_MainTex, i.uv - float2(0, stepUv.y)).a;

                float edgeFactor = saturate((4.0 - nAlpha) * 0.45) * step(0.15, tex.a);
                goldColor = lerp(goldColor, _RimColor.rgb * 1.25, edgeFactor * saturate(_RimStrength));

                // ダメージ時の白フラッシュ互換
                goldColor = lerp(goldColor, fixed3(1, 1, 1), saturate(_FlashAmount));

                return fixed4(goldColor, alpha);
            }
            ENDCG
        }
    }
}
