Shader "Maimai/MovieSprite"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite", 2D) = "white" {}
        [MainTexture] _VideoTex ("Video", 2D) = "black" {}
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" }
        Cull Off ZWrite Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _VideoTex;
            fixed4 frag(v2f_img i) : SV_Target { return tex2D(_VideoTex, i.uv); }
            ENDCG
        }
    }
}
