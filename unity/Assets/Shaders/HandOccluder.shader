// HandOccluder.shader
// Depth-only occluder for the tracked-hand mesh in passthrough MR.
//
// The hand writes to the depth buffer but produces NO color (ColorMask 0).
// Result: you never see a virtual white hand (so the real hand / real LEGO
// shows through passthrough), but the hand still occludes virtual objects
// rendered behind it -- so reaching for / grabbing a virtual piece looks
// correct (your real hand appears in front of it).
//
// Rendered at Queue "Geometry-1" so its depth is laid down before regular
// opaque geometry; transparent virtual objects (Queue 3000+) still depth-test
// against it, so they are occluded too.
//
// NOTE: this only occludes by the HAND mesh shape. A real LEGO brick held in
// the hand that sticks out beyond the mesh is NOT occluded -- that needs the
// Environment Depth API. See memory / DEV notes.
Shader "Custom/HandOccluder"
{
    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry-1"
            "RenderPipeline" = "UniversalPipeline"
        }

        Pass
        {
            Name "HandOccluder"
            Tags { "LightMode" = "SRPDefaultUnlit" }

            ColorMask 0     // no color output -> invisible
            ZWrite On       // write depth -> occludes virtual objects behind it
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing   // enables Single Pass Instanced (stereo) variant
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID          // carries the eye/instance index in
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_OUTPUT_STEREO              // carries the eye index through to the frag
            };

            Varyings vert (Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);                       // read which eye we're rendering
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);        // pick the correct per-eye matrix
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                return OUT;
            }

            half4 frag (Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                return half4(0, 0, 0, 0); // masked out by ColorMask 0 anyway
            }
            ENDHLSL
        }
    }
    Fallback Off
}
