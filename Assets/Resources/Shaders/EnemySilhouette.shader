// 장애물에 가려진 부분만 단색 실루엣으로 그립니다. (렌더러의 추가 머티리얼로 사용, EnemySilhouette.cs)
// 1패스: 보이는 픽셀에 스텐실 표시 → 2패스: 가려진(ZTest Greater) 픽셀 중 표시가 없는 곳만 색칠.
// EnemySilhouette.cs가 두 패스를 렌더 큐가 다른 머티리얼 두 개로 나눠(표시 3040 → 색칠 3050),
// 모든 적의 표시가 끝난 뒤 색칠하므로 여러 파츠로 된 적이 자기 몸에 가린 부분에는 실루엣이 생기지 않습니다.
// Resources 폴더에 두어 빌드에 포함되고 Shader.Find로 찾을 수 있습니다.
Shader "ProjectWS/EnemySilhouette"
{
    Properties
    {
        _SilhouetteColor ("Silhouette Color", Color) = (1, 0.25, 0.2, 0.55)
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent+50"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _SilhouetteColor;
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            UNITY_VERTEX_OUTPUT_STEREO
        };

        Varyings SilhouetteVert(Attributes input)
        {
            Varyings output;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
            output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
            return output;
        }
        ENDHLSL

        // 1) 화면에 보이는 부분 표시 (색은 그리지 않음)
        Pass
        {
            Name "SilhouetteMark"
            Tags { "LightMode" = "SRPDefaultUnlit" }

            ZWrite Off
            ZTest LEqual
            Cull Back
            ColorMask 0

            Stencil
            {
                Ref 128
                ReadMask 128
                WriteMask 128
                Comp Always
                Pass Replace
            }

            HLSLPROGRAM
            #pragma vertex SilhouetteVert
            #pragma fragment MarkFrag
            #pragma multi_compile_instancing

            half4 MarkFrag(Varyings input) : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }

        // 2) 가려진 부분만 실루엣 색으로
        Pass
        {
            Name "SilhouetteDraw"
            Tags { "LightMode" = "UniversalForwardOnly" }

            ZWrite Off
            ZTest Greater
            Cull Back
            Blend SrcAlpha OneMinusSrcAlpha

            Stencil
            {
                Ref 128
                ReadMask 128
                WriteMask 128
                Comp NotEqual
                Pass Keep
            }

            HLSLPROGRAM
            #pragma vertex SilhouetteVert
            #pragma fragment DrawFrag
            #pragma multi_compile_instancing

            half4 DrawFrag(Varyings input) : SV_Target
            {
                return _SilhouetteColor;
            }
            ENDHLSL
        }
    }
}
