Shader "Sprites/SurvivalFinalBossAura"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)
        _FlashAmount ("Flash Amount", Range(0, 1)) = 0
        _DarkShadow ("Dark Shadow", Color) = (0.14, 0.03, 0.16, 1)
        _MidCrimson ("Mid Crimson", Color) = (0.68, 0.08, 0.24, 1)
        _HighCore ("Highlight Core", Color) = (1.0, 0.42, 0.62, 1)
        _RimColor ("Aura Rim Color", Color) = (1.0, 0.14, 0.48, 1)
        _RimStrength ("Aura Rim Strength", Range(0, 2)) = 1.25
        _PulseSpeed ("Pulse Speed", Float) = 3.4
        _VeinStrength ("Energy Vein Strength", Range(0, 2)) = 0.72
        _OriginalBlend ("Original Sprite Blend", Range(0, 1)) = 0.28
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
            fixed4 _DarkShadow;
            fixed4 _MidCrimson;
            fixed4 _HighCore;
            fixed4 _RimColor;
            float _RimStrength;
            float _PulseSpeed;
            float _VeinStrength;
            float _OriginalBlend;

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

                float lum = dot(tex.rgb, float3(0.299, 0.587, 0.114));
                float curve = saturate(pow(lum, 0.85) * 1.12);

                fixed3 bossColor = curve < 0.5
                    ? lerp(_DarkShadow.rgb, _MidCrimson.rgb, curve * 2.0)
                    : lerp(_MidCrimson.rgb, _HighCore.rgb, (curve - 0.5) * 2.0);

                // 元スプライトのディテールを少し残して違和感を抑える
                bossColor = lerp(bossColor, tex.rgb * fixed3(1.15, 0.55, 0.72), _OriginalBlend);

                // 下から上へ這い上がる深紅〜紫の覚醒オーラ波
                float pulse = 0.55 + 0.45 * sin(_Time.y * _PulseSpeed);
                float wave = sin(i.localPos.y * 5.0 - _Time.y * (_PulseSpeed * 1.35) + sin(i.localPos.x * 4.0));
                float vein = pow(saturate(wave * 0.5 + 0.5), 6.0);
                bossColor += _RimColor.rgb * (vein * _VeinStrength * pulse);

                // シルエット周囲に脈動する深紅・紫のオーラ縁取り
                float2 stepUv = _MainTex_TexelSize.xy * 1.8;
                float nAlpha =
                    tex2D(_MainTex, i.uv + float2(stepUv.x, 0)).a +
                    tex2D(_MainTex, i.uv - float2(stepUv.x, 0)).a +
                    tex2D(_MainTex, i.uv + float2(0, stepUv.y)).a +
                    tex2D(_MainTex, i.uv - float2(0, stepUv.y)).a;

                float edgeFactor = saturate((4.0 - nAlpha) * 0.52) * step(0.12, tex.a);
                float rimBoost = (0.85 + 0.45 * pulse) * _RimStrength;
                bossColor = lerp(bossColor, _RimColor.rgb * 1.35, saturate(edgeFactor * rimBoost));

                // ダメージ時の白フラッシュ互換
                bossColor = lerp(bossColor, fixed3(1, 1, 1), saturate(_FlashAmount));

                return fixed4(bossColor, alpha);
            }
            ENDCG
        }
    }
}
