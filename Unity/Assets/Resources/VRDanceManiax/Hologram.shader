// The player's hands and arms, in one of two looks chosen by the global _HoloStyle (HoloShapes.Style, the menu):
//   0 = flat, anime-style blue: two tones (cel shading, lit from above and in front of the eye, so it does not
//       depend on the scene's lights) and a thin light edge.
//   1 = glow: deep blue facing the eye, brightening to a glowing light-blue rim where the surface turns away
//       (HDR, so it blooms).
// Nothing moves on its own in either look.
// Opaque on purpose: the parts of a hand overlap, and a see-through look showed every joint's round end.
// Vertex color alpha fades parts out with a dither pattern. The arms (HoloArms) fade toward the shoulders for each
// pixel instead, by where it is along the upper arm (_ArmFade, with the place along the arm in uv3).
// Fade by Vertex Alpha = 0 ignores vertex colors (for models that carry their own).
// Smooth Fade fades by real transparency instead of the dither (set Src/Dst Blend to SrcAlpha/OneMinusSrcAlpha
// and a transparent render queue; HoloShapes.FadeMaterial does that).
Shader "VRDanceManiax/Hologram"
{
    Properties
    {
        _Color ("Lit Color", Color) = (0.35, 0.62, 1.0, 1)
        _ShadeColor ("Shade Color", Color) = (0.16, 0.33, 0.78, 1)
        _ShadeStep ("Shade Step", Range(-1, 1)) = 0.1
        _ShadeSoftness ("Shade Softness", Range(0.001, 0.5)) = 0.04
        _RimColor ("Edge Color", Color) = (0.75, 0.9, 1.0, 1)
        _Rim ("Edge Width", Range(0, 1)) = 0.25
        [HDR] _GlowColor ("Glow: Face Color", Color) = (0.04, 0.2, 0.55, 1)
        [HDR] _GlowRimColor ("Glow: Rim Color", Color) = (0.35, 0.8, 1.8, 1)
        _GlowRimPower ("Glow: Rim Sharpness", Range(0.5, 8)) = 2.2
        _VertexAlpha ("Fade by Vertex Alpha", Range(0, 1)) = 1
        [Toggle] _SmoothFade ("Smooth Fade (see-through, for a transparent queue)", Float) = 0
        [HideInInspector] _SrcBlend ("Src Blend", Float) = 1
        [HideInInspector] _DstBlend ("Dst Blend", Float) = 0
        // the arms' fade toward the shoulders, worked out for each pixel (HoloArms sets these)
        [HideInInspector] _ArmFade ("Arm Fade", Float) = 0
        [HideInInspector] _ArmFadeRange ("Arm Fade From, To", Vector) = (0.55, 0.95, 0, 0)
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _Color;
            half4 _ShadeColor;
            half4 _RimColor;
            half4 _GlowColor;
            half4 _GlowRimColor;
            half _GlowRimPower;
            half _ShadeStep, _ShadeSoftness, _Rim, _VertexAlpha, _SmoothFade, _SrcBlend, _DstBlend;
            float _ArmFade;
            float4 _ArmFadeRange;
        CBUFFER_END
        // set for all materials at once by HoloShapes.Style
        half _HoloStyle;

        // 1 for most of the arm, going smoothly to 0 toward the shoulder. "along" is where the point is along the
        // upper arm in the model's rest pose (0 at the shoulder, 1 at the elbow), kept in uv3 by HoloArms; it is
        // a straight measure, so it stays exact between vertices and the fade is smooth for every pixel (a fade
        // baked into vertex alpha followed the triangles' edges and looked torn).
        half ArmFade(float along)
        {
            return _ArmFade < 0.5 ? 1.0 : smoothstep(_ArmFadeRange.x, _ArmFadeRange.y, along);
        }

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            half4 color : COLOR;
            float2 uv3 : TEXCOORD3;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        // fades by vertex alpha with a 4x4 ordered dither, so an opaque part can still fade out
        void DitherClip(half alpha, float2 pixel)
        {
            if (alpha >= 0.999) return;
            const float bayer[16] = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
            uint2 p = uint2(pixel) % 4;
            clip(alpha - (bayer[p.y * 4 + p.x] + 0.5) / 16.0);
        }
        ENDHLSL

        Pass
        {
            Name "Hologram"
            Tags { "LightMode" = "UniversalForward" }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float along : TEXCOORD2;
                half4 color : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.along = v.uv3.x;
                o.color = v.color;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half fade = lerp(1.0, i.color.a, _VertexAlpha) * ArmFade(i.along);
                if (_SmoothFade < 0.5) DitherClip(fade, i.positionCS.xy);
                else clip(fade - 0.004);
                float3 n = normalize(i.normalWS);
                float3 viewDir = normalize(GetWorldSpaceViewDir(i.positionWS));
                if (_HoloStyle > 0.5)
                {
                    half glowRim = pow(1.0 - saturate(abs(dot(n, viewDir))), _GlowRimPower);
                    return half4(_GlowColor.rgb + _GlowRimColor.rgb * glowRim, _SmoothFade < 0.5 ? 1.0 : fade);
                }
                // two tones: light from above, a little in front of the eye and to its right
                float3 camRight = UNITY_MATRIX_V[0].xyz;
                float3 lightDir = normalize(float3(0, 1, 0) + viewDir * 0.6 + camRight * 0.3);
                half lit = smoothstep(_ShadeStep - _ShadeSoftness, _ShadeStep + _ShadeSoftness, dot(n, lightDir));
                half3 col = lerp(_ShadeColor.rgb, _Color.rgb, lit);
                // a thin, crisp light edge along the outline
                half edge = 1.0 - saturate(dot(n, viewDir));
                half rim = smoothstep(1.0 - _Rim, 1.0 - _Rim + 0.04, edge) * step(0.001, _Rim);
                col = lerp(col, _RimColor.rgb, rim);
                return half4(col, _SmoothFade < 0.5 ? 1.0 : fade);
            }
            ENDHLSL
        }

        // depth for URP's depth prepass / depth priming and the depth texture
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.color = v.color;
                return o;
            }

            half frag(Varyings i) : SV_Target
            {
                DitherClip(lerp(1.0, i.color.a, _VertexAlpha), i.positionCS.xy);
                return 0;
            }
            ENDHLSL
        }
    }
    FallBack Off
}
