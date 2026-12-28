// Adds a picture times _Weight to the target: ReplayRender's motion blur is the mean of several moments.
Shader "Hidden/VRDanceManiax/Blur Add"
{
    Properties { _MainTex ("", 2D) = "black" {} _Weight ("", Float) = 1 }
    SubShader
    {
        Pass
        {
            ZTest Always ZWrite Off Cull Off Blend One One
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float _Weight;
            struct Varyings { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            Varyings vert(appdata_img v) { Varyings o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = v.texcoord; return o; }
            float4 frag(Varyings i) : SV_Target { return tex2D(_MainTex, i.uv) * _Weight; }
            ENDHLSL
        }
    }
}
