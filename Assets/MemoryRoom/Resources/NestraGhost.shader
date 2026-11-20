Shader "NESTRA/Ghost"
{
    // Translucent "hologram" look for previews: the object keeps its real colour, is drawn
    // semi-transparent, and gets a soft glowing rim. A depth pre-pass hides the overlap between
    // the parts of one piece of furniture so it reads as a single clean silhouette.
    Properties
    {
        _Color ("Color", Color) = (1, 1, 1, 0.6)
        _RimColor ("Rim Color", Color) = (0.37, 0.9, 0.66, 1)
        _RimPower ("Rim Power", Range(0.5, 6)) = 2.2
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }

        Pass
        {
            ZWrite On
            ColorMask 0
        }

        CGPROGRAM
        #pragma surface surf Lambert alpha:fade
        #pragma target 3.0

        fixed4 _Color;
        fixed4 _RimColor;
        half _RimPower;

        struct Input
        {
            float3 viewDir;
        };

        void surf(Input IN, inout SurfaceOutput o)
        {
            o.Albedo = _Color.rgb;
            o.Alpha = _Color.a;
            half rim = 1.0 - saturate(dot(normalize(IN.viewDir), o.Normal));
            o.Emission = _RimColor.rgb * pow(rim, _RimPower) * _RimColor.a;
        }
        ENDCG
    }

    Fallback Off
}
