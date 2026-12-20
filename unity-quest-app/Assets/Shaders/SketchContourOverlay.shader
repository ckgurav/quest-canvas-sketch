Shader "CanvasTrace/SketchContourOverlay"
{
    Properties
    {
        _MainTex ("Sketch or Reference Texture", 2D) = "white" {}
        _LineTint ("Line Tint Color", Color) = (0.0, 0.94, 1.0, 1.0)
        _Opacity ("Master Opacity", Range(0.0, 1.0)) = 0.85
        _LineThickness ("Projected Line Thickness (0.2=Razor Hairline, 1.0=Normal)", Range(0.15, 2.0)) = 0.45
        [Toggle] _UseOnDeviceFilter ("On-Device Photo-to-Sketch Mode", Float) = 0.0
        _NoiseSmoothing ("Noise Smoothing Radius", Range(0.2, 5.0)) = 1.6
        _EdgeThreshold ("Edge Threshold", Range(0.03, 0.65)) = 0.18
        _EdgeSoftness ("Edge Softness", Range(0.005, 0.25)) = 0.04
        _ContrastBoost ("Contrast Boost", Range(0.5, 2.5)) = 1.2
        [Toggle] _FlipX ("Mirror Horizontally", Float) = 0.0
        _GridDivisions ("Alignment Grid Divisions (0=Off, 3=Thirds, 4=Quarters)", Float) = 0.0
        _ShowBorder ("Show Canvas Border Frame", Range(0.0, 1.0)) = 1.0
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent+10"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
        }

        Cull Off
        Lighting Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            float4 _MainTex_TexelSize;

            fixed4 _LineTint;
            float _Opacity;
            float _LineThickness;
            float _UseOnDeviceFilter;
            float _NoiseSmoothing;
            float _EdgeThreshold;
            float _EdgeSoftness;
            float _ContrastBoost;
            float _FlipX;
            float _GridDivisions;
            float _ShowBorder;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                float2 uv = TRANSFORM_TEX(v.uv, _MainTex);
                if (_FlipX > 0.5)
                {
                    uv.x = 1.0 - uv.x;
                }
                o.uv = uv;
                return o;
            }

            float SampleSmoothedLum(float2 uv, float2 stepUV)
            {
                float c  = dot(tex2D(_MainTex, uv).rgb, float3(0.299, 0.587, 0.114));
                float n  = dot(tex2D(_MainTex, uv + float2(0.0, stepUV.y)).rgb, float3(0.299, 0.587, 0.114));
                float s  = dot(tex2D(_MainTex, uv - float2(0.0, stepUV.y)).rgb, float3(0.299, 0.587, 0.114));
                float e  = dot(tex2D(_MainTex, uv + float2(stepUV.x, 0.0)).rgb, float3(0.299, 0.587, 0.114));
                float w  = dot(tex2D(_MainTex, uv - float2(stepUV.x, 0.0)).rgb, float3(0.299, 0.587, 0.114));
                float ne = dot(tex2D(_MainTex, uv + stepUV).rgb, float3(0.299, 0.587, 0.114));
                float nw = dot(tex2D(_MainTex, uv + float2(-stepUV.x, stepUV.y)).rgb, float3(0.299, 0.587, 0.114));
                float se = dot(tex2D(_MainTex, uv + float2(stepUV.x, -stepUV.y)).rgb, float3(0.299, 0.587, 0.114));
                float sw = dot(tex2D(_MainTex, uv - stepUV).rgb, float3(0.299, 0.587, 0.114));

                float blurred = (c * 4.0 + (n + s + e + w) * 2.0 + (ne + nw + se + sw)) / 16.0;
                return saturate((blurred - 0.5) * _ContrastBoost + 0.5);
            }

            float ComputeSobelMag(float2 uv, float2 edgeStep, float2 blurStep, out float2 gradDir)
            {
                float tl = SampleSmoothedLum(uv + float2(-edgeStep.x,  edgeStep.y), blurStep);
                float tc = SampleSmoothedLum(uv + float2( 0.0,         edgeStep.y), blurStep);
                float tr = SampleSmoothedLum(uv + float2( edgeStep.x,  edgeStep.y), blurStep);
                float ml = SampleSmoothedLum(uv + float2(-edgeStep.x,  0.0),        blurStep);
                float mr = SampleSmoothedLum(uv + float2( edgeStep.x,  0.0),        blurStep);
                float bl = SampleSmoothedLum(uv + float2(-edgeStep.x, -edgeStep.y), blurStep);
                float bc = SampleSmoothedLum(uv + float2( 0.0,        -edgeStep.y), blurStep);
                float br = SampleSmoothedLum(uv + float2( edgeStep.x, -edgeStep.y), blurStep);

                float gx = -tl + tr - 2.0 * ml + 2.0 * mr - bl + br;
                float gy = -tl - 2.0 * tc - tr + bl + 2.0 * bc + br;
                float2 g = float2(gx, gy);
                float mag = length(g);
                gradDir = mag > 1e-4 ? (g / mag) : float2(1.0, 0.0);
                return mag;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                float lineAlpha = 0.0;
                float3 lineRgb = _LineTint.rgb;
                float2 texel = _MainTex_TexelSize.xy;

                if (_UseOnDeviceFilter > 0.5)
                {
                    float2 blurStep = texel * _NoiseSmoothing;
                    float2 edgeStep = texel * max(0.75, _LineThickness * 1.15);

                    float2 gradDir;
                    float mag = ComputeSobelMag(i.uv, edgeStep, blurStep, gradDir);

                    // GPU Non-Maximum Suppression along gradient normal so on-device lines stay razor-thin!
                    if (_LineThickness < 1.05 && mag > _EdgeThreshold * 0.6)
                    {
                        float2 dummy;
                        float magFwd = ComputeSobelMag(i.uv + gradDir * texel * 1.1, edgeStep, blurStep, dummy);
                        float magBwd = ComputeSobelMag(i.uv - gradDir * texel * 1.1, edgeStep, blurStep, dummy);
                        float ridgeFactor = saturate(1.0 - max(0.0, max(magFwd, magBwd) - mag) * 8.0);
                        mag *= lerp(1.0, ridgeFactor, saturate(1.15 - _LineThickness));
                    }

                    float softness = max(0.008, _EdgeSoftness * clamp(_LineThickness, 0.35, 1.5));
                    lineAlpha = smoothstep(_EdgeThreshold, _EdgeThreshold + softness, mag);
                }
                else
                {
                    // Companion-prepared transparent contour PNG:
                    // When stretched onto a large physical canvas, bilinear texture filtering blooms 1px lines into
                    // wide blurry bands. Sub-pixel ridge sharpening strips the bilinear halo down to the core hairline!
                    fixed4 texCol = tex2D(_MainTex, i.uv);
                    float a = texCol.a;

                    if (_LineThickness < 1.0)
                    {
                        float thinFactor = saturate(1.0 - _LineThickness); // 0 at 1.0 -> 0.85 at 0.15
                        float n = tex2D(_MainTex, i.uv + float2(0.0, texel.y * 0.85)).a;
                        float s = tex2D(_MainTex, i.uv - float2(0.0, texel.y * 0.85)).a;
                        float e = tex2D(_MainTex, i.uv + float2(texel.x * 0.85, 0.0)).a;
                        float w = tex2D(_MainTex, i.uv - float2(texel.x * 0.85, 0.0)).a;
                        float minNeighbor = min(min(n, s), min(e, w));
                        float maxNeighbor = max(max(n, s), max(e, w));

                        // Erode soft bilinear skirt & keep only local alpha ridge peak
                        float eroded = lerp(a, minNeighbor, thinFactor * 0.52);
                        float cutoff = thinFactor * 0.56;
                        float peakMask = a >= maxNeighbor * 0.92 ? 1.0 : lerp(1.0, 0.25, thinFactor);
                        lineAlpha = smoothstep(cutoff, min(0.99, cutoff + max(0.08, 0.42 * _LineThickness)), eroded) * peakMask;
                    }
                    else if (_LineThickness > 1.05)
                    {
                        float spread = (_LineThickness - 1.0) * 1.25;
                        float n = tex2D(_MainTex, i.uv + float2(0.0, texel.y * spread)).a;
                        float s = tex2D(_MainTex, i.uv - float2(0.0, texel.y * spread)).a;
                        float e = tex2D(_MainTex, i.uv + float2(texel.x * spread, 0.0)).a;
                        float w = tex2D(_MainTex, i.uv - float2(texel.x * spread, 0.0)).a;
                        lineAlpha = max(a, max(max(n, s), max(e, w)));
                    }
                    else
                    {
                        lineAlpha = a;
                    }
                }

                // Hairline alignment border & proportion grid using screen-space derivatives (fwidth) so it stays 1px thin!
                float2 uvFwidth = max(fwidth(i.uv), float2(0.0005, 0.0005));
                if (_ShowBorder > 0.5)
                {
                    float2 borderDist = min(i.uv, 1.0 - i.uv);
                    bool onOuterEdge = borderDist.x < uvFwidth.x * 1.4 || borderDist.y < uvFwidth.y * 1.4;
                    if (onOuterEdge)
                    {
                        lineAlpha = max(lineAlpha, 0.72);
                    }
                }

                if (_GridDivisions >= 2.0)
                {
                    float2 gridPhase = frac(i.uv * _GridDivisions);
                    float2 distToLine = min(gridPhase, 1.0 - gridPhase) / _GridDivisions;
                    float gridHit = (distToLine.x < uvFwidth.x * 0.9 || distToLine.y < uvFwidth.y * 0.9) ? 1.0 : 0.0;
                    lineAlpha = max(lineAlpha, gridHit * 0.30);
                }

                return fixed4(lineRgb, saturate(lineAlpha * _Opacity));
            }
            ENDHLSL
        }
    }
}
