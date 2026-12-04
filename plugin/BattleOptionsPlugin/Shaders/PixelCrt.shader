// Extra Options' CRT Filter (PixelCrt.cs). One pass from the game's own picture of the field, world
// map or battle (_MainTex: 320x180, 960x540 or 384x216) to a screen-sized picture:
//  * a pixel grid: every grid cell is one source texel (or the centre texel of a d x d block, so the
//    world map's 960x540 comes out at the field's 320x180), drawn as a k x k block of screen pixels with
//    k a whole number, so every pixel on screen is the same size;
//  * a CRT: each grid row is a beam whose height grows with its brightness (scanlines between rows),
//    a little horizontal softening between cells, an aperture-grille mask on the screen's own pixels.
// Built into pixel-crt.bundle with Unity 2019.4.26f1 (tools/unity/BuildPixelCrt.cs).
Shader "Hidden/ExtraOptions/PixelCrt"
{
    Properties { _MainTex ("Source", 2D) = "black" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;   // 1/w, 1/h, w, h of the source
            float4 _Src;    // grid origin in source texels (x, y), texels per cell d, unused
            float4 _Grid;   // grid cells (w, h), screen pixels per cell k, CRT on (1) or pixel grid only (0)
            float4 _Out;    // output size (w, h), the grid's bottom-left corner in output pixels (x, y)
            float4 _Crt;    // scanlines 0-1, mask 0-1, horizontal sharpness, brightness
            float _Gamma;   // 2.2 in a gamma colour space (blend in linear light), 1 in a linear one

            float3 Fetch(float2 cell)
            {
                cell = clamp(cell, 0, _Grid.xy - 1);
                float2 texel = _Src.xy + cell * _Src.z + floor(_Src.z * 0.5) + 0.5;
                return tex2Dlod(_MainTex, float4(texel * _MainTex_TexelSize.xy, 0, 0)).rgb;
            }

            float3 Lin(float3 c) { return pow(max(c, 0), _Gamma); }

            // a row's beam at distance dist (in rows) from its centre: brighter rows are taller
            float3 Beam(float3 c, float dist)
            {
                float3 sigma = lerp(0.20, 0.34, sqrt(saturate(c)));
                float3 x = dist / sigma;
                return c * exp(-0.5 * x * x);
            }

            fixed4 frag(v2f_img i) : SV_Target
            {
                float2 p = i.uv * _Out.xy;               // output pixel (centres at .5)
                float2 g = (p - _Out.zw) / _Grid.z;      // grid position, in cells
                if (g.x < 0 || g.y < 0 || g.x >= _Grid.x || g.y >= _Grid.y) return fixed4(0, 0, 0, 1);
                if (_Grid.w < 0.5) return fixed4(Fetch(floor(g)), 1);

                // horizontal: between the two nearest cells, sharpened towards the nearer
                float x = g.x - 0.5, i0 = floor(x), fx = saturate((x - i0 - 0.5) * _Crt.z + 0.5);
                // vertical: the two nearest rows' beams
                float y = g.y - 0.5, j0 = floor(y), fy = y - j0;
                float3 r0 = lerp(Lin(Fetch(float2(i0, j0))), Lin(Fetch(float2(i0 + 1, j0))), fx);
                float3 r1 = lerp(Lin(Fetch(float2(i0, j0 + 1))), Lin(Fetch(float2(i0 + 1, j0 + 1))), fx);
                float3 flat = fy < 0.5 ? r0 : r1;
                float3 beams = Beam(r0, fy) + Beam(r1, 1 - fy);
                float3 c = lerp(flat, beams, _Crt.x);

                // aperture grille: red, green, blue stripes one screen pixel wide
                float m = fmod(floor(p.x), 3);
                float a = 1 - _Crt.y;
                float3 mask = m < 1 ? float3(1, a, a) : m < 2 ? float3(a, 1, a) : float3(a, a, 1);
                c *= mask * _Crt.w;
                c += flat * 0.06 * _Crt.x;               // a little glow so dark rows don't go fully black
                return fixed4(pow(saturate(c), 1 / _Gamma), 1);
            }
            ENDCG
        }

        // Pass 1: the menus (the game's Overlay picture, drawn at screen size). Each cell of a grid lined
        // up with the game's pixels (n screen pixels a cell: the game's pixel or half of it) becomes the
        // average of the menu pixels under it; then the game's scanlines (rows k screen pixels apart)
        // and mask over it, so text and windows sit on the same CRT as the picture behind them.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _OView;    // the overlay's part on screen: u low, u high, v low, v high
            float4 _OOut;     // output size (w, h), the screen's bottom-left corner in output pixels (x, y)
            float4 _Screen;   // screen width, height, CRT on (1), unused
            float4 _Cell;     // screen pixels a cell n, grid origin on screen (x, y), screen pixels a game row k
            float4 _Crt;      // scanlines, mask, unused, brightness
            float _Gamma;

            float3 Beam(float3 c, float dist)
            {
                float3 sigma = lerp(0.20, 0.34, sqrt(saturate(c)));
                float3 x = dist / sigma;
                return exp(-0.5 * x * x);
            }

            fixed4 frag(v2f_img i) : SV_Target
            {
                float2 s = i.uv * _OOut.xy - _OOut.zw;   // screen pixel
                float n = _Cell.x;
                float2 base = _Cell.yz + floor((s - _Cell.yz) / n) * n;
                float4 acc = 0;
                int N = (int)n;
                [loop] for (int y = 0; y < 8; y++)
                {
                    if (y >= N) break;
                    [loop] for (int x = 0; x < 8; x++)
                    {
                        if (x >= N) break;
                        float2 q = (base + float2(x, y) + 0.5) / _Screen.xy;
                        acc += tex2Dlod(_MainTex, float4(_OView.xz + q * (_OView.yw - _OView.xz), 0, 0));
                    }
                }
                float4 c = acc / max(1, N * N);
                if (_Screen.z < 0.5) return c;

                float3 lin = pow(max(c.rgb, 0), _Gamma);
                float gy = (s.y - _Cell.z) / _Cell.w - 0.5;
                float fy = gy - floor(gy);
                float3 rows = lin * (Beam(lin, fy) + Beam(lin, 1 - fy));
                float3 o = lerp(lin, rows, _Crt.x);
                float m = fmod(floor(s.x), 3);
                float a = 1 - _Crt.y;
                float3 mask = m < 1 ? float3(1, a, a) : m < 2 ? float3(a, 1, a) : float3(a, a, 1);
                o = o * mask * _Crt.w + lin * 0.06 * _Crt.x;
                return float4(pow(saturate(o), 1 / _Gamma), c.a);
            }
            ENDCG
        }
    }
}
