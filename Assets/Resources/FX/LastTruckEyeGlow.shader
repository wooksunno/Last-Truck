// 좀비 눈 빛 (MonsterEyeGlow가 쓴다).
// 카메라를 보는 사각형 하나에 "가운데 밝은 점 + 넓게 번지는 빛"을 더하기(Additive)로 그린다.
// 색은 HDR(1보다 큰 값)이라 화면에 Bloom이 켜져 있으면 더 크게 번진다.
Shader "LastTruck/EyeGlow"
{
    Properties
    {
        [HDR] _Color ("Color", Color) = (4, 0.25, 0.12, 1)
        _Core ("Core Size", Range(0.02, 0.6)) = 0.18
        _Halo ("Halo Strength", Range(0, 2)) = 0.7
        _Fade ("Fade", Range(0, 1)) = 1
    }
    SubShader
    {
        Tags { "Queue" = "Transparent+50" "RenderType" = "Transparent" "IgnoreProjector" = "True" "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Blend One One
            ZWrite Off
            ZTest LEqual
            Cull Off

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            float4 _Color;
            float _Core;
            float _Halo;
            float _Fade;

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv * 2.0 - 1.0;
                return o;
            }

            float4 frag (v2f i) : SV_Target
            {
                float r = length(i.uv);                         // 0 = 가운데, 1 = 가장자리
                float core = saturate(1.0 - r / _Core);
                core = core * core * 3.0;                        // 또렷한 점
                float halo = exp(-r * r * 6.0) * _Halo;          // 넓게 번지는 빛
                float edge = saturate((1.0 - r) * 4.0);          // 사각형 가장자리에서 0
                float a = (core + halo) * edge * _Fade;
                return float4(_Color.rgb * a, 0);
            }
            ENDCG
        }
    }
    FallBack Off
}
