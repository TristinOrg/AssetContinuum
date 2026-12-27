Shader "SceneReplay/Canopy"
{
    Properties { _Color ("Tint",Color) = (1,1,1,1) }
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
            struct Output
            {
                float4 clip : SV_POSITION;
                float3 normal : TEXCOORD0;
                float4 color : COLOR0;
            };
            Output vert(appdata_full v)
            {
                Output o;
                o.clip=UnityObjectToClipPos(v.vertex);
                o.normal=UnityObjectToWorldNormal(v.normal);
                o.color=float4(GammaToLinearSpace(v.color.rgb),v.color.a);
                return o;
            }
            half4 frag(Output i,float facing : VFACE) : SV_Target
            {
                float3 n=normalize(i.normal)*(facing>0 ? 1 : -1);
                float l=dot(n,normalize(float3(-.55,.8,.4)));
                float wrap=saturate(.46+.54*l);
                float3 sky=lerp(float3(.37,.40,.49),float3(1.16,1.1,.92),wrap);
                sky+=i.color.a*(.24+.26*saturate(-l))*float3(1,.93,.51);
                float3 rgb=i.color.rgb*sky;
                #ifdef UNITY_COLORSPACE_GAMMA
                    rgb=LinearToGammaSpace(rgb);
                #endif
                return half4(rgb*_Color.rgb,1);
            }
            ENDCG
        }
        UsePass "Legacy Shaders/VertexLit/SHADOWCASTER"
    }
}
