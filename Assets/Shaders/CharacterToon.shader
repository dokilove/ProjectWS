// 캐릭터용 툰 셰이더 (URP Forward / Forward+). 2단 음영 + 림 라이트 + 뒤집은 껍질 방식 외곽선.
Shader "ProjectWS/CharacterToon"
{
    Properties
    {
        [MainTexture] _BaseMap("텍스처", 2D) = "white" {}
        [MainColor] _BaseColor("색", Color) = (1,1,1,1)

        [Header(Shade)]
        _ShadeColor("그늘 색", Color) = (0.66,0.60,0.68,1)
        _ShadeThreshold("그늘 경계 위치", Range(-1,1)) = 0.05
        _ShadeSoftness("그늘 경계 부드러움", Range(0.001,0.5)) = 0.04
        _ShadowOffset("자기 그림자 무시 거리(m)", Range(0,2)) = 0
        _Ambient("환경광 세기", Range(0,1)) = 0.35
        _LightTint("햇빛 색 반영(0=흰빛)", Range(0,1)) = 0.35
        _MinLight("최소 밝기", Range(0,1)) = 0.35

        [Header(Rim)]
        _RimColor("림 색", Color) = (1,0.95,0.85,1)
        _RimStrength("림 세기", Range(0,1)) = 0.15
        _RimPower("림 폭(클수록 얇음)", Range(1,10)) = 4

        [Header(Outline)]
        _OutlineColor("외곽선 색(텍스처에 곱함)", Color) = (0.32,0.24,0.24,1)
        _OutlineWidth("외곽선 두께(m)", Range(0,0.02)) = 0.004
        _OutlineMinPixels("멀 때 최소 두께(픽셀)", Range(0,3)) = 0.7
        _OutlinePush("외곽선 뒤로 밀기(m)", Range(0,0.1)) = 0.01

        [ToggleUI] _OutlineFromColor("정점 색의 부드러운 법선 사용(각진 메시)", Float) = 0

        [Enum(UnityEngine.Rendering.CullMode)] _Cull("면 숨김", Float) = 2
    }

    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" "IgnoreProjector"="True" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

        TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _BaseColor, _ShadeColor, _RimColor, _OutlineColor;
            half _ShadeThreshold, _ShadeSoftness, _Ambient, _LightTint, _MinLight, _RimStrength, _RimPower;
            float _ShadowOffset, _OutlineWidth, _OutlineMinPixels, _OutlinePush, _OutlineFromColor, _Cull;
        CBUFFER_END

        struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float2 uv : TEXCOORD0; half4 color : COLOR; UNITY_VERTEX_INPUT_INSTANCE_ID };
        struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float3 positionWS : TEXCOORD1; half3 normalWS : TEXCOORD2; half fog : TEXCOORD3; UNITY_VERTEX_OUTPUT_STEREO };

        Varyings ToonVert(Attributes v)
        {
            Varyings o = (Varyings)0;
            UNITY_SETUP_INSTANCE_ID(v); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
            o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
            o.positionCS = TransformWorldToHClip(o.positionWS);
            o.normalWS = TransformObjectToWorldNormal(v.normalOS);
            o.uv = TRANSFORM_TEX(v.uv, _BaseMap);
            o.fog = ComputeFogFactor(o.positionCS.z);
            return o;
        }

        // 빛의 방향과 무관한 평균 환경광 (면마다 얼룩지지 않게)
        half3 FlatAmbient() { return max(0, half3(unity_SHAr.w, unity_SHAg.w, unity_SHAb.w)); }

        // 햇빛 색이 텍스처 색을 덮지 않도록 밝기는 유지하고 색만 줄임
        half3 SoftTint(half3 c) { return lerp(Luminance(c).xxx, c, _LightTint); }
        half3 ToonLight(half3 sun) { return max(SoftTint(sun + FlatAmbient() * _Ambient), _MinLight); }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Cull [_Cull]
            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex ToonVert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            half4 Frag(Varyings i, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC) : SV_Target
            {
                half4 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv) * _BaseColor;
                half3 N = normalize(i.normalWS) * IS_FRONT_VFACE(face, 1, -1);
                half3 V = GetWorldSpaceNormalizeViewDir(i.positionWS);

                // 그림자 표본을 빛 쪽으로 옮겨, 앞머리가 얼굴에 드리우는 자기 그림자는 빼고 건물 그림자는 받게 함
                float3 shadowPos = i.positionWS + _MainLightPosition.xyz * _ShadowOffset;
                Light mainLight = GetMainLight(TransformWorldToShadowCoord(shadowPos), shadowPos, half4(1,1,1,1));

                half lit = smoothstep(_ShadeThreshold - _ShadeSoftness, _ShadeThreshold + _ShadeSoftness, dot(N, mainLight.direction));
                lit *= smoothstep(0.35, 0.65, mainLight.shadowAttenuation);

                half3 light = ToonLight(mainLight.color);
                half3 color = albedo.rgb * lerp(_ShadeColor.rgb, 1, lit) * light;

                #if defined(_ADDITIONAL_LIGHTS)
                InputData inputData = (InputData)0;
                inputData.positionWS = i.positionWS;
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                #if USE_CLUSTER_LIGHT_LOOP
                [loop] for (uint d = 0; d < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); d++)
                {
                    Light l = GetAdditionalLight(d, i.positionWS, half4(1,1,1,1));
                    color += albedo.rgb * l.color * l.distanceAttenuation * l.shadowAttenuation * smoothstep(0, 0.2, dot(N, l.direction));
                }
                #endif
                uint count = GetAdditionalLightsCount();
                LIGHT_LOOP_BEGIN(count)
                    Light l = GetAdditionalLight(lightIndex, i.positionWS, half4(1,1,1,1));
                    color += albedo.rgb * l.color * l.distanceAttenuation * l.shadowAttenuation * smoothstep(0, 0.2, dot(N, l.direction));
                LIGHT_LOOP_END
                #endif

                half rim = smoothstep(0.35, 0.55, pow(1 - saturate(dot(N, V)), _RimPower)) * lit;
                color += _RimColor.rgb * mainLight.color * rim * _RimStrength;

                return half4(MixFog(color, i.fog), 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Outline"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Cull Front
            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex OutlineVert
            #pragma fragment OutlineFrag
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            Varyings OutlineVert(Attributes v)
            {
                Varyings o = ToonVert(v);
                // 이 깊이에서 화면 1픽셀이 차지하는 월드 크기
                float w = (unity_OrthoParams.w > 0.5) ? 1.0 : o.positionCS.w;
                float pixel = 2.0 * w / (abs(UNITY_MATRIX_P._m11) * _ScreenParams.y);
                float width = _OutlineWidth <= 0 ? 0 : clamp(_OutlineMinPixels * pixel, _OutlineWidth, _OutlineWidth * 4);
                float3 viewDir = GetWorldSpaceNormalizeViewDir(o.positionWS);
                float3 dir = _OutlineFromColor > 0.5 ? TransformObjectToWorldNormal(v.color.rgb * 2 - 1) : o.normalWS;
                o.positionWS += dir * width;
                o.positionCS = TransformWorldToHClip(o.positionWS);
                // 눈·코처럼 얕은 부분 안쪽에는 선이 생기지 않도록 깊이만 뒤로 밂
                float4 pushed = TransformWorldToHClip(o.positionWS - viewDir * _OutlinePush);
                o.positionCS.z = pushed.z / pushed.w * o.positionCS.w;
                return o;
            }

            half4 OutlineFrag(Varyings i) : SV_Target
            {
                half3 c = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).rgb * _BaseColor.rgb * _OutlineColor.rgb;
                c *= ToonLight(_MainLightColor.rgb);
                return half4(MixFog(c, i.fog), 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ZWrite On ZTest LEqual ColorMask 0 Cull [_Cull]
            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            float3 _LightDirection, _LightPosition;
            float4 ShadowVert(Attributes v) : SV_POSITION
            {
                UNITY_SETUP_INSTANCE_ID(v);
                float3 p = TransformObjectToWorld(v.positionOS.xyz);
                float3 n = TransformObjectToWorldNormal(v.normalOS);
                #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 l = normalize(_LightPosition - p);
                #else
                float3 l = _LightDirection;
                #endif
                return ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(p, n, l)));
            }
            half4 ShadowFrag() : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ZWrite On ColorMask R Cull [_Cull]
            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex ToonVert
            #pragma fragment DepthFrag
            #pragma multi_compile_instancing
            half DepthFrag(Varyings i) : SV_Target { return i.positionCS.z; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormals" }
            ZWrite On Cull [_Cull]
            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex ToonVert
            #pragma fragment NormalsFrag
            #pragma multi_compile_instancing
            half4 NormalsFrag(Varyings i, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC) : SV_Target
            {
                return half4(normalize(i.normalWS) * IS_FRONT_VFACE(face, 1, -1), 0);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
