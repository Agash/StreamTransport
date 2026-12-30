// RGB to 4:2:0 Y'CbCr, written as a luma plane and an interleaved chroma plane. Each thread makes
// one chroma sample and the 2x2 luma block it covers. Chroma is left-sited, as H.264, H.265 and AV1
// assume when nothing says otherwise: each sample sits on its block's left column and between its
// two rows, so it is a [1 2 1] filter across the column and its neighbours, averaged over the two
// rows. With Pack 1 the output is twice the colour width: the left half is the colour, the right half
// the source alpha as grey (a, a, a), which the same matrix turns into luma with neutral chroma. With
// Pack 2 the output is twice the colour height, the colour on top and the alpha below. Those are the
// side-by-side and stacked alpha layouts every StreamTransport platform writes and reads.

cbuffer Parameters : register(b0)
{
    uint OutWidth;      // luma width written
    uint OutHeight;     // luma height written
    uint ColourWidth;   // width of the colour picture in the output
    uint ColourHeight;  // height of the colour picture in the output
    uint Pack;          // 1: the right half carries alpha; 2: the bottom half
    uint3 Padding;
    float4 RowY;        // Y' = dot(rgb, RowY.xyz) + RowY.w
    float4 RowCb;
    float4 RowCr;
    float4 Visible;     // the picture inside the source texture, in texels: left, top, width, height
};

Texture2DArray<float4> Source : register(t0);
SamplerState Linear : register(s0);
RWTexture2D<float> Luma : register(u0);
RWTexture2D<float2> Chroma : register(u1);

float3 Colour(uint2 p)
{
    bool alpha = (Pack == 1 && p.x >= ColourWidth) || (Pack == 2 && p.y >= ColourHeight);
    uint2 at = alpha ? (Pack == 1 ? uint2(p.x - ColourWidth, p.y) : uint2(p.x, p.y - ColourHeight)) : p;
    float2 texel = Visible.xy + (float2(at) + 0.5) / float2(ColourWidth, ColourHeight) * Visible.zw;
    // Inside the picture's outer texel centres, so filtering takes nothing from beyond its edge.
    texel = clamp(texel, Visible.xy + 0.5, Visible.xy + Visible.zw - 0.5);
    float width, height, slices;
    Source.GetDimensions(width, height, slices);
    float4 s = Source.SampleLevel(Linear, float3(texel / float2(width, height), 0), 0);
    return alpha ? s.aaa : s.rgb;
}

[numthreads(8, 8, 1)]
void Main(uint3 id : SV_DispatchThreadID)
{
    uint2 c = id.xy;
    uint2 l = c * 2;
    if (l.x >= OutWidth || l.y >= OutHeight)
    {
        return;
    }

    uint2 right = uint2(min(l.x + 1, OutWidth - 1), l.y);
    uint2 below = uint2(l.x, min(l.y + 1, OutHeight - 1));
    uint2 diagonal = uint2(right.x, below.y);
    float3 s00 = Colour(l);
    float3 s10 = Colour(right);
    float3 s01 = Colour(below);
    float3 s11 = Colour(diagonal);

    Luma[l] = dot(s00, RowY.xyz) + RowY.w;
    Luma[right] = dot(s10, RowY.xyz) + RowY.w;
    Luma[below] = dot(s01, RowY.xyz) + RowY.w;
    Luma[diagonal] = dot(s11, RowY.xyz) + RowY.w;

    // The left neighbour stays inside the half it belongs to: the colour's first column, or the alpha's.
    // Stacked halves split rows, and an even colour height keeps each 2x2 block in one of them.
    uint start = Pack == 1 && l.x >= ColourWidth ? ColourWidth : 0;
    uint left = max(l.x, start + 1) - 1;
    float3 sl0 = Colour(uint2(left, l.y));
    float3 sl1 = Colour(uint2(left, below.y));
    float3 average = (sl0 + sl1 + 2 * (s00 + s01) + s10 + s11) * 0.125;
    Chroma[c] = float2(dot(average, RowCb.xyz) + RowCb.w, dot(average, RowCr.xyz) + RowCr.w);
}
