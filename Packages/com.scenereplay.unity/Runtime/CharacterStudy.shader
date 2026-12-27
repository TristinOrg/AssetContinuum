Shader "SceneReplay/Character study"
{
    Properties
    {
        _Color("Tint", Color) = (1,1,1,1)
        _Detail("Use vertex pigments", Float) = 0
        _Sheen("Sheen", Range(0,1)) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Cull Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            float4 _Color;
            float _Detail, _Sheen;

            struct Output
            {
                float4 clip : SV_POSITION;
                float3 normal : TEXCOORD0;
                float3 view : TEXCOORD1;
                float3 pigment : COLOR0;
            };
            Output vert(appdata_full v)
            {
                Output o;
                o.clip = UnityObjectToClipPos(v.vertex);
                o.normal = UnityObjectToWorldNormal(v.normal);
                o.view = WorldSpaceViewDir(v.vertex);
                o.pigment = lerp(_Color.rgb, GammaToLinearSpace(v.color.rgb), _Detail);
                return o;
            }
            // Neutral studio lighting for consistent fitting across previews.
            half4 frag(Output i, float facing : VFACE) : SV_Target
            {
                float3 n = normalize(i.normal) * (facing > 0 ? 1 : -1);
                float3 v = normalize(i.view);
                float3 key = normalize(float3(.56, .73, .82));
                float light = saturate(.56 + .44 * dot(n, key));
                float3 soft = lerp(float3(.37,.30,.37),float3(1.16,1.11,1.09),light*light);
                float edge = pow(1-saturate(dot(n,v)), 3);
                float gloss = pow(saturate(dot(n,normalize(v+key))), 27);
                float3 rgb = i.pigment*soft + (.021*edge+.042*gloss)*_Sheen;
                #ifdef UNITY_COLORSPACE_GAMMA
                    rgb = LinearToGammaSpace(rgb);
                #endif
                return half4(rgb,1);
            }
            ENDCG
        }
        UsePass "Legacy Shaders/VertexLit/SHADOWCASTER"
    }
}
