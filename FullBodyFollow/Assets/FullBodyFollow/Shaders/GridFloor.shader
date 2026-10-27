Shader "FullBodyFollow/GridFloor"
{
    Properties { _Color("Floor",Color)=(.42,.42,.42,1) _GridColor("Grid",Color)=(.37,.37,.37,1) _Spacing("Spacing (m)",Float)=.5 _Width("Width (m)",Float)=.008 }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            struct appdata { float4 vertex:POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct v2f { float4 vertex:SV_POSITION; float2 world:TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };
            float4 _Color,_GridColor;float _Spacing,_Width;
            v2f vert(appdata v) { v2f o;UNITY_SETUP_INSTANCE_ID(v);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);o.vertex=UnityObjectToClipPos(v.vertex);o.world=mul(unity_ObjectToWorld,v.vertex).xz;return o; }
            fixed4 frag(v2f i):SV_Target
            {
                float2 cell=abs(frac(i.world/_Spacing+.5)-.5)*_Spacing;
                float dist=min(cell.x,cell.y);float aa=max(fwidth(dist),.0001);
                float gridMask=1-smoothstep(_Width*.5-aa,_Width*.5+aa,dist);
                return lerp(_Color,_GridColor,gridMask);
            }
            ENDCG
        }
    }
}
