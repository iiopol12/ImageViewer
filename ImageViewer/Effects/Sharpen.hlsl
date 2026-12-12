sampler2D input : register(s0);
float4 sharpenParams : register(c0);
float4 ddxDdy : register(c1);
float4 radiusParams : register(c2);

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float r = max(radiusParams.x, 1.0);
    float2 dx = ddxDdy.xy * r;
    float2 dy = ddxDdy.zw * r;

    float4 center = tex2D(input, uv);
    float3 e = center.rgb;
    float3 b = tex2D(input, uv - dy).rgb;
    float3 d = tex2D(input, uv - dx).rgb;
    float3 f = tex2D(input, uv + dx).rgb;
    float3 h = tex2D(input, uv + dy).rgb;

    float mn = min(min(min(b.g, d.g), min(f.g, h.g)), e.g);
    float mx = max(max(max(b.g, d.g), max(f.g, h.g)), e.g);

    float amp = saturate(min(mn, center.a - mx) / max(mx, 1.0 / 256.0));
    amp = sqrt(amp);

    float gain = amp * sharpenParams.x * 3.0;
    float3 detail = e - (b + d + f + h) * 0.25;
    float3 c = e + detail * gain;

    c = clamp(c, 0.0, center.a);
    return float4(c, center.a);
}
