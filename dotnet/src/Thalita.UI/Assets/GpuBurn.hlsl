struct VSInput
{
    float3 Position : POSITION;
    float4 Color : COLOR;
};

struct VSOutput
{
    float4 Position : SV_POSITION;
    float4 Color : COLOR;
};

VSOutput VSMain(VSInput input)
{
    VSOutput output;
    output.Position = float4(input.Position, 1.0f);
    output.Color = input.Color;
    return output;
}

float4 Shade(VSOutput input, int iterations) : SV_TARGET
{
    float3 value = saturate(input.Color.rgb);
    [loop]
    for (int i = 0; i < iterations; i++)
    {
        value = abs(sin(value * float3(1.173f, 1.417f, 1.731f) + float(i) * 0.0031f));
        value = frac(value * 2.17f + input.Color.rgb * 0.37f);
    }
    return float4(value, input.Color.a);
}

float4 PSNormal(VSOutput input) : SV_TARGET { return Shade(input, 32); }
float4 PSHigh(VSOutput input) : SV_TARGET { return Shade(input, 96); }
float4 PSExtreme(VSOutput input) : SV_TARGET { return Shade(input, 192); }

struct FullscreenOutput
{
    float4 Position : SV_POSITION;
    float2 TexCoord : TEXCOORD0;
};

FullscreenOutput VSFullscreen(uint vertexId : SV_VertexID)
{
    FullscreenOutput output;
    float2 positions[3] = { float2(-1.0f, -1.0f), float2(-1.0f, 3.0f), float2(3.0f, -1.0f) };
    float2 position = positions[vertexId];
    output.Position = float4(position, 0.0f, 1.0f);
    output.TexCoord = float2((position.x + 1.0f) * 0.5f, (1.0f - position.y) * 0.5f);
    return output;
}

Texture2D<float4> RenderedScene : register(t0);

float4 PSPresent(FullscreenOutput input) : SV_TARGET
{
    uint width;
    uint height;
    RenderedScene.GetDimensions(width, height);
    uint2 pixel = min(uint2(input.TexCoord * float2(width, height)), uint2(width - 1, height - 1));
    return RenderedScene.Load(int3(pixel, 0));
}
