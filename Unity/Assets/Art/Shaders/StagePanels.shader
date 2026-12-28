// The soft panels behind the stage: vertex color times texture, blended, no light or fog.
// Each panel drifts up and down and its opacity breathes, at its own pace (uv2: x = panel's random number, y = its height).
Shader "VRDanceManiax/Stage Panels"
{
    Properties
    {
        [MainTexture] _MainTex ("Panel picture", 2D) = "white" {}
        [MainColor] _Color ("Tint", Color) = (1,1,1,1)
        _Drift ("Drift (part of the panel's height, 0 = still)", Range(0, 1)) = 0.33
        _Breathe ("Opacity change (0 = none)", Range(0, 0.6)) = 0.2
        _Period ("Seconds for one drift", Range(4, 60)) = 15
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        Cull Off ZWrite Off Blend One OneMinusSrcAlpha
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST; half4 _Color; float _Drift, _Breathe, _Period;
            CBUFFER_END
            float _StageClock;      // seconds, set by ReplayRender while it films (a video frame can take longer than its share); 0: game time
            struct A { float4 p : POSITION; half4 c : COLOR; float2 uv : TEXCOORD0; float2 own : TEXCOORD1; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 p : SV_POSITION; half4 c : COLOR; float2 uv : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };
            V vert(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float t = (_StageClock > 0 ? _StageClock : _Time.y) / _Period;
                float r = i.own.x, pace = 0.75 + 0.5 * frac(r * 7.31);
                float3 pos = i.p.xyz;
                pos.y += 0.5 * _Drift * i.own.y * sin(TWO_PI * (t * pace + r));
                o.p = TransformObjectToHClip(pos);
                o.c = i.c * _Color;
                o.c.a *= 1 + _Breathe * sin(TWO_PI * (t * (1.45 - 0.6 * pace) + frac(r * 13.7)));
                o.uv = i.uv;
                return o;
            }
            half4 frag(V i) : SV_Target
            {
                half4 c = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv) * i.c;
                c.rgb *= c.a;
                return c;
            }
            ENDHLSL
        }
    }
}
