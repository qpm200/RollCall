// Clean-room D2D1 HLSL pixel shader for RollCall Apple Liquid Glass (iOS 26 / 27 optical profile).
// Compiled via fxc.exe into linked D2D1 ps_4_0 bytecode and executed via Microsoft.Graphics.Win2D PixelShaderEffect.
//
// Modes (uFlags.y):
//   0.0 = Circular Bevel Pane (58dp circular-arc wall refraction, 2.12x/2.65x saturation boost,
//         orthogonal normal.yx RGB chromatic dispersion, rimEdgeFrost, 4.6dp 2-stage specular,
//         iOS 27 0.67dp dark lateral hairline, pointer-following uGlow)
//   1.0 = Raised Transparent Lens / LensContent water droplet (outward bevel refraction,
//         8.2dp lip dispersion, optional center magnification uFlags.w, zero milky tint)

#define D2D_INPUT_COUNT 1
#define D2D_INPUT0_COMPLEX
#define D2D_REQUIRES_SCENE_POSITION

#include "d2d1effecthelpers.hlsli"

// All uniforms packed as 16-byte float4 vectors for clean Win2D Vector4 binding.
float4 uRect;      // (x, y, width, height) in DIPs
float4 uOptics;    // (radiusDip, bevelDip, refractionDip, dispersionDip)
float4 uTint;      // (r, g, b, a) straight tint color
float4 uStyle;     // (saturation, rimFocus, rimEdgeFrostStrength, darkHairlineStrength)
float4 uGlowSpec;  // (glowX_dip, glowY_dip, glowIntensity, specularStrength)
float4 uFlags;     // (dpiScale, mode [0=pane,1=lens], isDark [0/1], lensMagnify [>=1.0])

float3 Unpremultiply(float4 premul)
{
    float a = max(premul.a, 1e-4);
    return saturate(premul.rgb / a);
}

float3 ApplySaturation(float3 rgb, float sat)
{
    float luma = dot(rgb, float3(0.2126, 0.7152, 0.0722));
    return saturate(lerp(float3(luma, luma, luma), rgb, sat));
}

D2D_PS_ENTRY(main)
{
    float dpiScale = max(uFlags.x, 0.5);
    float2 posPx = D2DGetScenePosition().xy;
    float2 posDip = posPx / dpiScale;

    float2 halfSize = max(uRect.zw * 0.5, float2(1.0, 1.0));
    float2 center = uRect.xy + halfSize;
    float halfMinor = max(min(halfSize.x, halfSize.y), 1.0);
    float rad = clamp(uOptics.x, 0.0, halfMinor);

    float2 d = posDip - center;
    float2 inner = halfSize - float2(rad, rad);
    float2 q = abs(d) - inner;

    float sdf = length(max(q, float2(0.0, 0.0))) + min(max(q.x, q.y), 0.0) - rad;
    float coverage = saturate((0.75 - sdf) / 1.5);
    float inset = max(0.0, -sdf);

    // Analytical outward normal of the rounded rectangle
    float2 n = float2(0.0, 0.0);
    if (q.x > 0.0 && q.y > 0.0)
    {
        float len = max(length(q), 1e-5);
        n = float2((d.x >= 0.0 ? 1.0 : -1.0) * (q.x / len),
                   (d.y >= 0.0 ? 1.0 : -1.0) * (q.y / len));
    }
    else if (q.x > q.y)
    {
        n = float2(d.x >= 0.0 ? 1.0 : -1.0, 0.0);
    }
    else
    {
        n = float2(0.0, d.y >= 0.0 ? 1.0 : -1.0);
    }

    float effBevel = max(min(uOptics.y, halfMinor * 0.65), 1e-3);
    float rise = 1.0 - saturate(inset / effBevel);

    float kLine = 0.72;
    float kRimTail = 4.6;
    float kPartHold = 7.0;
    float kPartReach = 10.5;
    float kHairline = 0.67;

    float2 shiftDip = float2(0.0, 0.0);
    float rimFacing = 0.0;
    float rimBand = saturate(1.0 - max(inset - kLine, 0.0) / 1.35);
    float rimTail = saturate(1.0 - max(inset - kLine, 0.0) / kRimTail);
    float rimEdgeFrost = 0.0;
    float endShade = 0.0;

    bool isLens = uFlags.y > 0.5;
    if (isLens)
    {
        // Raised transparent convex droplet: outward bevel pull + optional center magnification
        float mag = abs(uOptics.z) * smoothstep(0.0, effBevel, inset) * (1.0 - smoothstep(effBevel, halfMinor, inset));
        shiftDip = n * mag;

        float lensZoom = max(uFlags.w, 1.0);
        if (lensZoom > 1.001)
        {
            // Pull sample slightly toward lens center to optically magnify underlying text/content
            float zoomFactor = (1.0 / lensZoom) - 1.0;
            shiftDip += d * zoomFactor * smoothstep(0.0, effBevel * 0.75, inset);
        }

        rimFacing = smoothstep(0.55, 0.94, abs(n.y));
        rimEdgeFrost = rise * rise * uStyle.z;
        endShade = 0.05 * abs(n.x) * exp(-inset / 3.0);
    }
    else
    {
        // Circular Bevel Pane: zero distortion in center, thick circular-arc wall compression at rim
        float depth = min(abs(uOptics.z), halfMinor) * (1.0 - sqrt(max(0.0, 1.0 - rise * rise)));
        shiftDip = -n * depth;

        float r2 = n.y * n.y;
        float r4 = r2 * r2;
        float r16 = r4 * r4 * r4 * r4;
        rimFacing = lerp(r2, 0.5 * r2 * abs(n.y) * (1.0 + r16), uStyle.y);
        rimEdgeFrost = rise * rise * uStyle.z;
    }

    // Orthogonal normal.yx RGB chromatic dispersion along curved prism lip
    float dispersion = max(uOptics.w, 0.0);
    float pScale = 0.5 * dispersion
                 * (0.6 + 0.4 * abs(n.y) * max(1.0 - inset / kPartHold, 0.0))
                 * (1.0 - smoothstep(kPartHold, kPartReach, inset));
    float2 partDip = float2(n.y * pScale, n.x * pScale);

    float2 baseOffsetPx = shiftDip * dpiScale;
    float2 dispOffsetPx = partDip * dpiScale;

    // Use explicit D2DGetInputCoordinate(0) + D2DSampleInput instead of D2DSampleInputAtOffset:
    // Windows SDK d2d1effecthelpers.hlsli defines D2DSampleInputAtOffset(n, off) without parentheses
    // around `off`, so compound expressions like `baseOffsetPx + dispOffsetPx` suffer operator-precedence
    // corruption (treating baseOffsetPx as raw normalized UV instead of pixels).
    float4 coord0 = D2DGetInputCoordinate(0);
    float2 uvG = coord0.xy + baseOffsetPx * coord0.zw;
    float2 uvR = coord0.xy + (baseOffsetPx + dispOffsetPx) * coord0.zw;
    float2 uvB = coord0.xy + (baseOffsetPx - dispOffsetPx) * coord0.zw;

    // Sample unconditionally outside varying control flow to keep D2D1 mipmap gradients clean (zero fxc X4121 warnings)
    float4 sampG = D2DSampleInput(0, uvG);
    float4 sampR = D2DSampleInput(0, uvR);
    float4 sampB = D2DSampleInput(0, uvB);

    // Skip post-sample shading ALU on ~21.5% transparent pixels outside rounded capsule corners
    if (coverage <= 0.0001)
    {
        return float4(0.0, 0.0, 0.0, 0.0);
    }

    float3 refractedRgb = float3(
        Unpremultiply(sampR).r,
        Unpremultiply(sampG).g,
        Unpremultiply(sampB).b);

    // High-clarity optical saturation boost
    float3 col = ApplySaturation(refractedRgb, uStyle.x);

    // Subtle edge micro-frost strictly confined to the curved bevel lip (keeps center crystal clear)
    if (rimEdgeFrost > 0.001)
    {
        float3 frostTarget = uFlags.z > 0.5 ? float3(0.86, 0.91, 1.0) : float3(1.0, 1.0, 1.0);
        col = lerp(col, frostTarget, saturate(rimEdgeFrost * 0.28));
    }

    // Apply subtle straight glass tint (0.0 for pure transparent LensContent water droplet)
    col = lerp(col, uTint.rgb, saturate(uTint.a));

    // Gentle lateral end-shade for convex water droplet depth
    if (endShade > 0.001)
    {
        col *= (1.0 - endShade);
    }

    // Two-stage directional specular rim highlight (crisp 0.72dp edge + 4.6dp soft tail)
    float topBias = n.y < 0.0 ? 1.15 : 0.78;
    float specBase = (rimBand * 0.72 + rimTail * 0.28) * rimFacing * topBias * uGlowSpec.w;
    col = saturate(col + float3(specBase, specBase, specBase));

    // Subtle all-around crisp inner glass rim sheen
    float innerRim = saturate(1.0 - inset / 1.45) * (uFlags.z > 0.5 ? 0.22 : 0.34);
    col = saturate(col + float3(innerRim, innerRim, innerRim));

    // Interactive pointer-following internal specular glow (uGlow)
    if (uGlowSpec.z > 0.001)
    {
        float2 gp = posDip - uGlowSpec.xy;
        float glowRadius = max(min(uRect.z, uRect.w) * 0.85, 36.0);
        float gDist = length(gp) / glowRadius;
        float gFalloff = saturate(1.0 - gDist);
        float gAdd = gFalloff * gFalloff * uGlowSpec.z * (uFlags.z > 0.5 ? 0.32 : 0.28);
        col = saturate(col + float3(gAdd, gAdd, gAdd));
    }

    // iOS 27 0.67dp dark lateral side hairline (ensures razor-sharp contour over bright white PPT slides)
    if (inset < kHairline + 0.55)
    {
        float hl = saturate((kHairline - inset) + 0.5) * (0.35 + 0.65 * abs(n.x)) * uStyle.w;
        float3 hlColor = uFlags.z > 0.5 ? float3(0.0, 0.0, 0.0) : float3(0.10, 0.14, 0.22);
        col = lerp(col, hlColor, saturate(hl));
    }

    // Direct2D expects premultiplied RGBA output
    float outA = coverage;
    return float4(col * outA, outA);
}
