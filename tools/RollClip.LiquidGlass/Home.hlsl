cbuffer Frame : register(b0) {
    uint2 resolution;
    uint shapeCount, groupCount;
    float seconds, resetHistory, scale, corner;
    float4 flow;        // pointer xy and local travel zw (physical px)
    float4 navLens;     // top nav lens centre xy and half size zw, zero when absent
    float4 controlLens; // slider/duration lens centre xy and half size zw, zero when absent
    float4 lensParams;  // x=navLift, y=controlLift, z=navUvScale, w=controlUvScale
    float4 navTrack;
    float4 coreState;   // x=centerY frac, y=brightness, z=recordingCopper, w=oneShotPulse
}
struct GlassShape {
    float4 rect;   // top left and size in physical pixels
    float4 clipRect; // left, top, right, bottom
    float4 motion; // hover, press, state, fuse radius
    float radius;
    uint kind, groupId, layerId;
    uint profile;  // 0=Clear, 1=Regular, 2=FrostedSheet, 3=Accent
    float3 padding;
};
StructuredBuffer<GlassShape> shapes : register(t5);
StructuredBuffer<float4> bounds : register(t6);
Texture2D<float4> source : register(t0);
Texture2D<float4> soft : register(t1);
Texture2D<float4> wide : register(t2);
Texture2D<float4> coarse : register(t3);
Texture2D<float4> history : register(t4);
RWTexture2D<float4> dst : register(u0);

float luma(float3 c) { return dot(c, float3(.2126, .7152, .0722)); }
// Match the tab surface in display space before composing back into the
// linear pyramid. Keep the shared blur and shape union across all panels.
float3 toLinear(float3 color) {
    color = saturate(color);
    return lerp(color / 12.92, pow((color + .055)/1.055,2.4), step(.04045,color));
}
float3 encode(float3 c) {
    c = saturate(c);
    return lerp(12.92 * c, 1.055 * pow(max(c, .000001), 1 / 2.4) - .055, step(.0031308, c));
}

float bhHash(float2 p) {
    return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453123);
}
float bhNoise(float2 p) {
    float2 i = floor(p);
    float2 f = p - i;
    float2 u = f * f * (3.0 - 2.0 * f);
    float a = bhHash(i);
    float b = bhHash(i + float2(1.0, 0.0));
    float c = bhHash(i + float2(0.0, 1.0));
    float d = bhHash(i + float2(1.0, 1.0));
    return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
}
float bhFbm(float2 p) {
    float v = 0.0;
    float a = 0.55;
    [unroll] for (int k = 0; k < 3; k++) {
        v += a * bhNoise(p);
        p = p * float2(2.03, 2.07) + float2(11.7, 5.3);
        a *= 0.48;
    }
    return v;
}

float3 gargantua(float2 pixel, float2 res) {
    float centerY = coreState.x > 0.05 ? coreState.x : 0.44;
    float brightness = coreState.y > 0.01 ? coreState.y : 1.0;
    float recCopper = saturate(coreState.z);
    float pulse = saturate(coreState.w);

    // True circular coordinates in pixels -> normalized by core radius R_px.
    // At 1000x750 diameter is ~300 px (30% window width).
    float rPx = min(res.x * 0.15, res.y * 0.21);
    float2 delta = pixel - float2(res.x * 0.50, res.y * centerY);
    float2 p = delta / max(rPx, 1.0);

    // Gentle Gargantua tilt (~14 deg, lower-left to upper-right)
    const float cosT = 0.971338;
    const float sinT = 0.237703;
    float2 rp = float2(p.x * cosT - p.y * sinT, p.x * sinT + p.y * cosT);
    float r = length(rp);
    float ang = atan2(rp.y, rp.x);

    const float R = 1.0;
    // Pure obsidian event horizon interior guarantees high-contrast frameless title/status text.
    float horizon = smoothstep(R - 0.018, R + 0.026, r);
    float dr = max(0.0, r - R);

    // Crisp champagne-gold photon ring tightly hugging the circular event horizon.
    float ringD = (r - (R + 0.010)) / 0.030;
    float photonRing = exp(-(ringD * ringD)) * 1.45;
    float innerHalo = exp(-dr * 3.8) * 0.34 + exp(-dr * 1.65) * 0.065;
    float ringNoise = 0.88 + 0.24 * bhFbm(float2(dr * 4.8 - seconds * 0.04, ang * 2.0));
    float corona = (photonRing + innerHalo * ringNoise) * horizon;

    // Crisp warm diagonal accretion beam sweeping behind/past the black hole.
    float dy = rp.y - 0.06 + 0.08 * (1.0 - exp(-rp.x * rp.x * 0.16));
    float thick = 0.068 + 0.105 * smoothstep(0.6, 3.6, abs(rp.x));
    float streakF = 0.72 + 0.44 * bhFbm(float2(rp.x * 1.15 - seconds * 0.04, dy * 9.0 + abs(rp.x) * 0.55));
    float coreStreak = exp(-(dy * dy) / (thick * thick * 0.18)) * 0.95;
    float softStreak = exp(-(dy * dy) / (thick * thick * 1.35)) * 0.26;
    float beamLen = exp(-max(0.0, abs(rp.x) - 1.15) * 0.22);
    float beam = (coreStreak + softStreak) * beamLen * streakF * horizon;

    // Subtle one-shot optical focus/save ripple ring outside the horizon (0 at rest).
    float rippleR = R + 0.05 + pulse * 0.75;
    float ripD = (r - rippleR) / 0.055;
    float ripple = exp(-(ripD * ripD)) * sin(pulse * 3.14159265) * 0.52 * horizon;

    // Asymmetric subtle relativistic warmth
    float sideWarm = clamp(0.88 + 0.20 * (rp.x / (r + 0.8)), 0.72, 1.12);
    float total = (corona + beam + ripple) * sideWarm;

    // Deep coffee-black -> burnt copper -> warm champagne amber -> soft ivory core
    float tMid = smoothstep(0.04, 0.48, total);
    float tHot = smoothstep(0.45, 1.38, total);
    float3 lowCol = lerp(float3(0.42, 0.17, 0.045), float3(0.68, 0.18, 0.05), recCopper);
    float3 midCol = lerp(float3(0.95, 0.62, 0.27), float3(0.98, 0.44, 0.17), recCopper);
    float3 hotCol = lerp(float3(1.00, 0.93, 0.76), float3(1.00, 0.82, 0.62), recCopper);
    float3 lightCol = lerp(lerp(lowCol, midCol, tMid), hotCol, tHot) * total;

    // Deep obsidian-espresso ambient background matching Home-target-TR.png
    float vignette = exp(-dot(p * float2(0.42, 0.48), p * float2(0.42, 0.48)));
    float3 baseBg = lerp(float3(0.0018, 0.0009, 0.0005), float3(0.0115, 0.0052, 0.0022), vignette);
    baseBg = lerp(baseBg, float3(0.0002, 0.00015, 0.00015), 1.0 - horizon);
    float halo = exp(-dr * dr * 1.2) * 0.018 * horizon;
    float3 c = baseBg + halo * lerp(float3(1.20, 0.80, 0.42), float3(1.26, 0.55, 0.25), recCopper) + lightCol * 0.82;

    // Controlled brightness for Paused (~0.55) / Waiting (~0.78) / Ready (1.0)
    c *= lerp(0.55, 1.0, saturate((brightness - 0.55) / 0.45));
    // Soft HDR roll-off keeps text legible and avoids blown-out highlights.
    return c * 0.94 / (1.0 + 0.72 * luma(c));
}

[numthreads(8,8,1)]
void Backdrop(uint3 id : SV_DispatchThreadID) {
    if (any(id.xy >= resolution)) return;
    // Glass Lab reference plate, isolated from the production backdrop.
    if (seconds < 0) { dst[id.xy] = float4(0,0,0,1); return; }
    float2 res = float2(resolution);
    float2 pixel = float2(id.xy) + .5;
    // Resolve a 2x2 subpixel grid at the circular photon ring in linear light.
    // The renderer caches this pass. No extra full-size render targets.
    float centerY = coreState.x > 0.05 ? coreState.x : 0.44;
    float rPx = min(res.x * 0.15, res.y * 0.21);
    float rNorm = length(pixel - float2(res.x * 0.50, res.y * centerY)) / max(rPx, 1.0);
    [branch] if (abs(rNorm - 1.0) < 0.08) {
        float3 sum = gargantua(pixel + float2(-.25, -.25), res);
        sum += gargantua(pixel + float2(.25, -.25), res);
        sum += gargantua(pixel + float2(-.25, .25), res);
        sum += gargantua(pixel + float2(.25, .25), res);
        dst[id.xy] = float4(sum * .25, 1);
    } else {
        dst[id.xy] = float4(gargantua(pixel, res), 1);
    }
}

// Weighted four-corner reduction, with a central box sample.
[numthreads(8,8,1)]
void Reduce(uint3 id : SV_DispatchThreadID) {
    uint w, h; source.GetDimensions(w, h);
    if (id.x >= w / 2 || id.y >= h / 2) return;
    int2 p = id.xy * 2, high = int2(w, h) - 1;
    float4 sum = 0;
    [unroll] for (int i = 0; i < 4; i++) {
        int2 a = int2(i & 1, i >> 1);
        sum += source[p + a] + source[clamp(p + 3 * a - 1, int2(0, 0), high)];
    }
    dst[id.xy] = sum / 8;
}

[numthreads(8,1,1)]
void Adapt(uint3 id : SV_DispatchThreadID) {
    if (id.x >= groupCount) return;
    float4 box = bounds[id.x];
    float y = 0;
    [unroll] for (int i = 0; i < 16; ++i) {
        float2 p = lerp(box.xy, box.zw, (float2(i % 4, i / 4) + .5) / 4);
        y += luma(coarse[int2(clamp(p / 8, 0, float2(resolution / 8 - 1)))].rgb) / 16;
    }
    float old = history[id.xy].x;
    float next = resetHistory > 0 ? y : lerp(old, y, abs(old - y) > .008 ? .13 : 0);
    dst[id.xy] = float4(next, 0, 0, 1);
}

float rounded(float2 p, float4 box, float radius) {
    float2 q = abs(p - box.xy - box.zw * .5) - box.zw * .5 + radius;
    return length(max(q, 0)) + min(max(q.x, q.y), 0) - radius;
}

// Return signed distance and its analytical gradient together.
// kind==1: exact ellipse/circle SDF for smooth-min metaball unions.
// kind==0: continuous-corner superellipse SDF (Liquid Glass Engineering spec: 1.528*r, n=3.26->2.0).
float3 distanceGradient(float2 p, GlassShape f) {
    float2 halfSize = max(f.rect.zw * .5, .001);
    float2 delta = p - f.rect.xy - halfSize;
    if (f.kind == 1) {
        float2 uv = delta / halfSize;
        float r = length(uv), b = min(halfSize.x, halfSize.y);
        return float3((r - 1) * b, uv * b / (max(.0001, r) * halfSize));
    }
    float halfMin = max(.001, min(halfSize.x, halfSize.y));
    float raw = 1.528 * max(0.0, f.radius);
    float e = min(raw, halfMin);
    float n = lerp(3.26, 2.0, smoothstep(.75, 1.0, raw / halfMin));
    float2 s = float2(delta.x < 0.0 ? -1.0 : 1.0, delta.y < 0.0 ? -1.0 : 1.0);
    float2 q = abs(delta) - (halfSize - e);
    if (q.x > 0.0 && q.y > 0.0) {
        float k = max(q.x, q.y);
        float2 u = q / k;
        float ux = u.x > 0.0 ? pow(u.x, n) : 0.0;
        float uy = u.y > 0.0 ? pow(u.y, n) : 0.0;
        float m = k * pow(max(ux + uy, 1e-12), 1.0 / n);
        if (m < 1e-5)
            return float3(-e, s * .70710678);
        float2 ratio = max(q / m, 0.0);
        float2 grad = float2(
            ratio.x > 0.0 ? pow(ratio.x, n - 1.0) : 0.0,
            ratio.y > 0.0 ? pow(ratio.y, n - 1.0) : 0.0);
        float gl = max(length(grad), 1e-5);
        return float3((m - e) / gl, s * grad / gl);
    }
    if (q.x > q.y)
        return float3(q.x - e, s.x, 0.0);
    return float3(q.y - e, 0.0, s.y);
}

// Invert Reduce's texel-centre mapping at any continuous pixel position.
float3 samplePyramid(Texture2D<float4> level, float2 p, uint factor) {
    int2 last = int2(resolution / factor) - 1;
    float2 pos = clamp(p / float(factor) - .5, 0.0, float2(last));
    int2 lo = int2(pos), hi = min(lo + 1, last);
    float2 w = frac(pos);
    return lerp(lerp(level[lo].rgb, level[int2(hi.x, lo.y)].rgb, w.x),
                lerp(level[int2(lo.x, hi.y)].rgb, level[hi].rgb, w.x), w.y);
}

float3 readAt(float2 p) {
    int2 a = clamp(int2(floor(p)), int2(0, 0), int2(resolution) - 2);
    float2 f = saturate(p - a);
    return lerp(lerp(source[a], source[a + int2(1, 0)], f.x),
                lerp(source[a + int2(0, 1)], source[a + 1], f.x), f.y).rgb;
}

// Adapted from rust-glass (Mohammad Amara / ArtefactApp, MIT; see docs/licenses/rust-glass.txt).
// Quarter-circle bevel lens with opposing thin outer ring, edge-clearer blur,
// directional rim lighting, inner glow/shadow, dark edge, light spill and tinted shadow.
float rgBevel(float t) {
    float u = 1.0 - saturate(t);
    return 1.0 - sqrt(max(1.0 - u * u, 0.0));
}
float rgLensShift(float depth, float innerAmt, float innerH, float outerAmt, float outerH) {
    return outerAmt * rgBevel(depth / max(outerH, 0.5))
         - innerAmt * rgBevel(depth / max(innerH, 0.5));
}
float3 rgVibrance(float3 c, float s) {
    return max(lerp(luma(c).xxx, c, s), 0.0);
}
float3 sampleBg(float2 p, float r) {
    if (r < 0.35) return readAt(p - .5);
    float lod = clamp(log2(1.0 + r * 0.75), 0.0, 3.0);
    if (lod < 1.0) return lerp(readAt(p - .5), samplePyramid(soft, p, 2), lod);
    if (lod < 2.0) return lerp(samplePyramid(soft, p, 2), samplePyramid(wide, p, 4), lod - 1.0);
    return lerp(samplePyramid(wide, p, 4), samplePyramid(coarse, p, 8), lod - 2.0);
}

groupshared uint hit[256];
groupshared uint indices[256];
groupshared uint count;
[numthreads(16,16,1)]
void Composite(uint3 id : SV_DispatchThreadID, uint3 tile : SV_GroupID, uint lane : SV_GroupIndex) {
    if (lane < shapeCount) {
        GlassShape item = shapes[lane];
        float2 origin = tile.xy * 16;
        float pad = 44 * scale + item.motion.w * .25;
        hit[lane] = all(item.rect.xy - pad < origin + 16) && all(item.rect.xy + item.rect.zw + pad > origin);
    }
    GroupMemoryBarrierWithGroupSync();
    // Preserve layer and group order; no atomic append ordering dependency.
    if (lane == 0) {
        count = 0;
        for (uint j = 0; j < shapeCount; j++) if (hit[j]) indices[count++] = j;
    }
    GroupMemoryBarrierWithGroupSync();
    if (any(id.xy >= resolution)) return;
    float2 p = id.xy + .5;
    float3 c = source[id.xy].rgb;
    float reach = 1 - smoothstep(0, 64 * scale, length(p - flow.xy));
    float2 warped = p - flow.zw * reach;
    [loop] for (uint i = 0; i < count;) {
        GlassShape shape = shapes[indices[i++]];
        float3 field = distanceGradient(warped, shape);
        [loop] while (i < count) {
            GlassShape other = shapes[indices[i]];
            if (other.groupId != shape.groupId) break;
            float3 next = distanceGradient(warped, other);
            float k = max(.001, other.motion.w);
            float h = saturate(.5 + .5 * (next.x - field.x) / k);
            field = lerp(next, field, h);
            field.x -= k * h * (1 - h);
            i++;
        }
        float d = field.x;
        float2 g = field.yz;
        uint prof = shape.profile;
        float isRegular = (prof == 1) ? 1.0 : 0.0;
        float isSheet   = (prof == 2) ? 1.0 : 0.0;
        float isAccent  = (prof == 3) ? 1.0 : 0.0;

        float4 gbox = bounds[shape.groupId];
        float2 gOrigin = 0.5 * (gbox.xy + gbox.zw);
        float2 gHalf = max(0.5 * (gbox.zw - gbox.xy) / scale, 1.0);
        float halfMin = min(gHalf.x, gHalf.y);

        float mask = all(p >= shape.clipRect.xy) && all(p < shape.clipRect.zw);
        float shadowOp   = isSheet > .5 ? .24 : .18;
        float shadowRad  = isSheet > .5 ? 26.0 : (isRegular > .5 ? 16.0 : 15.0);
        float shadowY    = isSheet > .5 ? 10.0 : 6.0;
        float shadowTint = isSheet > .5 ? .25 : (isRegular > .5 ? .35 : .45);

        float gLen = length(g);
        float2 gn = g / max(gLen, 0.0001);
        float ds = max(0.0, d - shadowY * scale * gn.y) / scale;
        float shSoft = 2.0 / (1.0 + exp(ds / max(shadowRad * 0.38, 1.0)));
        float contact = exp(-max(d, 0.0) / (1.2 * scale)) * 0.07;
        float shAlpha = saturate(shadowOp * shSoft + contact) * mask;
        float3 under = c * (1.0 - shAlpha);
        if (shAlpha > 0.004 && d > -1.0) {
            float2 sq = lerp(p - gn * (max(d, 0.0) + halfMin * 0.95 * scale), gOrigin, 0.55);
            float3 sbg = rgVibrance(encode(samplePyramid(coarse, sq, 8)), 2.2);
            under += toLinear(min(sbg * sbg * 1.05, 1.0) * shadowTint) * shAlpha * 0.35;
        }
        if (d >= 1) { c = under; continue; }

        float confidence = smoothstep(.18, .91, gLen);
        g = gn;
        float depth = max(0.0, -d) / scale;
        float press = saturate(shape.motion.y);
        float hover = saturate(shape.motion.x);
        float proximity = reach * saturate(length(flow.zw) / scale);

        // Material presets adapted from rust-glass Material::CLEAR / REGULAR / THICK (dark mode).
        float smallScale  = clamp(halfMin / 16.0, 0.70, 1.0);
        float innerAmt    = isSheet > .5 ? 22.0 : (isRegular > .5 ? 16.0 : 19.0);
        float innerH      = min(isSheet > .5 ? 18.0 : (isRegular > .5 ? 12.0 : 13.5), halfMin * 0.85);
        float outerAmt    = isSheet > .5 ? 3.0 : (isRegular > .5 ? 2.6 : 3.2);
        float outerH      = isSheet > .5 ? 3.8 : (isRegular > .5 ? 3.4 : 3.2);
        float dispAmt     = isSheet > .5 ? 0.07 : (isRegular > .5 ? 0.09 : 0.14);
        float matBlur     = isSheet > .5 ? 8.5 : (isRegular > .5 ? 4.8 : 0.55);
        float sat         = isSheet > .5 ? 1.32 : (isRegular > .5 ? 1.28 : 1.22);
        float rimStr      = (isSheet > .5 ? 0.44 : (isRegular > .5 ? 0.56 : 0.64)) * lerp(0.82, 1.0, smallScale);
        float rimW        = (isSheet > .5 ? 0.72 : (isRegular > .5 ? 0.68 : 0.66)) * smallScale;
        float rimBase     = isSheet > .5 ? 0.18 : (isRegular > .5 ? 0.22 : 0.24);
        float darkEdge    = isSheet > .5 ? 0.18 : (isRegular > .5 ? 0.20 : 0.22);
        float lightSpill  = isSheet > .5 ? 0.08 : (isRegular > .5 ? 0.07 : 0.06);
        float innerGlow   = isSheet > .5 ? 0.035 : (isRegular > .5 ? 0.045 : 0.055);
        float innerShadow = isSheet > .5 ? 0.045 : (isRegular > .5 ? 0.055 : 0.065);

        float2 light = normalize(float2(-0.64 + 0.18 * hover, -0.77) + 0.016 * reach * clamp(flow.zw / scale, -8, 8));
        float facing = dot(g, light) * confidence;
        float near = max(facing, 0.0);
        float far  = max(-facing, 0.0);

        float shift = rgLensShift(depth, innerAmt, innerH, outerAmt, outerH) * scale * confidence;
        float blur = matBlur * lerp(0.42, 1.0, smoothstep(0.0, max(innerH, 1.0), depth));
        float disp = dispAmt * lerp(1.0, -0.55, smoothstep(0.0, 0.5, far));
        float2 baseP = p + (p - warped) * 0.42;

        float3 bgLin;
        if (abs(shift * disp) > 0.35) {
            bgLin.r = sampleBg(baseP + g * shift * (1.0 + disp), blur).r;
            bgLin.g = sampleBg(baseP + g * shift, blur).g;
            bgLin.b = sampleBg(baseP + g * shift * (1.0 - disp), blur).b;
        } else {
            bgLin = sampleBg(baseP + g * shift, blur);
        }
        float3 glass = encode(bgLin);

        // Subtle ambient light spill on the curved bevel without milky fogging.
        float eSpill = lightSpill * 0.45 * exp(-depth / max(innerH * 0.65, 1.0));
        if (eSpill > 0.006) {
            float2 qSpill = p + g * (innerH * 0.65 + 4.0) * scale;
            glass = lerp(glass, rgVibrance(encode(samplePyramid(wide, qSpill, 4)), 1.35), eSpill);
        }

        // Vibrancy & adaptive dark scrim so text stays sharp even over bright background beams.
        glass = rgVibrance(glass, sat);
        float brightness = history[int2(shape.groupId, 0)].r;
        float brightAdapt = smoothstep(0.03, 0.30, brightness);
        float faceLo = isSheet > .5 ? 0.056 : (isRegular > .5 ? 0.050 : 0.036);
        float faceHi = isSheet > .5 ? lerp(0.34, 0.24, brightAdapt)
                     : (isRegular > .5 ? lerp(0.46, 0.33, brightAdapt) : lerp(0.82, 0.56, brightAdapt));
        glass = faceLo + glass * (faceHi - faceLo);
        float scrim = isSheet > .5 ? lerp(0.36, 0.54, brightAdapt)
                    : (isRegular > .5 ? lerp(0.28, 0.46, brightAdapt) : lerp(0.08, 0.22, brightAdapt));
        glass = lerp(glass, float3(0.052, 0.056, 0.068), scrim);

        if (isAccent > .5) {
            float lum = luma(glass);
            float3 ruby = float3(0.88, 0.16, 0.20);
            float3 toned = ruby * (0.86 + 0.26 * lum) + 0.05 * lum;
            glass = lerp(glass, toned, 0.62);
        }

        // Directional body shading: restrained near shade and tight far inner glow (no washed-out bleed).
        float body = max(min(halfMin * 0.72, 22.0), 1.0);
        float eBody = 1.0 - smoothstep(0.0, body, depth);
        glass *= 1.0 - innerShadow * eBody * eBody * near;
        glass = lerp(glass, 1.0, innerGlow * eBody * eBody * far);

        // Thin dark edge just inside the outline.
        float edgeBand = exp(-pow(max(depth - 0.16, 0.0) / 0.48, 2.0));
        if (edgeBand > 0.01) {
            float2 qBody = lerp(p - g * (halfMin * scale), gOrigin, 0.8);
            float3 bodyC = rgVibrance(encode(samplePyramid(coarse, qBody, 8)), 2.2);
            float kDark = darkEdge * edgeBand * (1.0 - 0.90 * smoothstep(0.1, 0.8, far));
            glass = lerp(glass, bodyC * 0.45, kDark);
        }

        // Fine directional specular rim with tight decay so icons and small pills stay crisp.
        float rw = max(rimW, 0.52);
        float lineRim = exp(-pow((depth - rw * 0.52) / (rw * 0.62), 2.0));
        float rimSoft = exp(-depth / (rw * 1.95)) * 0.28;
        float rimProf = 0.68 * lineRim + 0.32 * rimSoft;
        float halo = exp(-depth / 1.15) * min(innerGlow * 2.0, 0.18) * smoothstep(0.0, 0.5, far);
        float dir = (1.0 - 0.85 * darkEdge) * pow(max(near, 1e-5), 1.6) + pow(max(far, 1e-5), 1.25);
        float key = rimBase + (1.0 - rimBase) * min(dir, 1.0);
        float3 rimRgb = lerp(1.0, min(rgVibrance(glass, 1.35) * 1.45 + 0.18, 1.0), 0.22);
        float rimA = saturate(rimStr * (key * rimProf + dir * halo));
        glass = lerp(glass, rimRgb, rimA);

        // Interactive hover, press and pointer-proximity glow.
        glass += 0.042 * hover + 0.080 * press + 0.022 * proximity;
        if (isSheet < .5 && reach > 0.01) {
            float pGlow = (0.012 + 0.032 * hover + 0.050 * press) * reach * reach;
            glass += pGlow;
        }

        glass = toLinear(glass);
        c = lerp(under, glass, mask * saturate(.5 - d));
    }
    dst[id.xy] = float4(c, 1);
}

// Render-target conversion to B8G8R8A8_UNORM without requiring BGRA UAV support.
float4 VS(uint vid : SV_VertexID) : SV_Position {
    return float4(vid == 1 ? 3 : -1, vid == 2 ? -3 : 1, 0, 1);
}

// Duration and volume lens thumbs adapted from rust-glass Material::LENS (MIT).
// Samples the composited panel, never a video frame.
float3 controlSurface(float3 baseColor, float2 p) {
    float2 v = (p - controlLens.xy) / scale;
    float2 h = controlLens.zw / scale;
    if (h.y < .5 || any(abs(v) > h + 14)) return baseColor;
    float lift = saturate(lensParams.y);
    float2 radial = float2(sign(v.x) * max(0, abs(v.x) - h.x + h.y), v.y);
    float lenR = length(radial);
    float2 n = radial / max(.0001, lenR);
    float d = lenR - h.y;
    float aa = .55 / scale;

    // Soft drop shadow underneath the lens capsule.
    float ds = max(0.0, d - lerp(3.0, 5.0, lift) * n.y);
    float shA = saturate(lerp(0.14, 0.22, lift) * (2.0 / (1.0 + exp(ds / 3.4))));
    baseColor *= 1.0 - shA;
    if (d >= aa) return baseColor;

    float depth = max(0.0, -d);
    float2 light = float2(-0.64, -0.77);
    float facing = dot(n, light);
    float near = max(facing, 0.0);
    float far  = max(-facing, 0.0);

    float innerAmt = lerp(13.0, 18.5, lift);
    float innerH   = min(lerp(8.5, 10.0, lift), h.y * 0.88);
    float outerAmt = lerp(3.0, 4.8, lift);
    float outerH   = 2.0;
    float shift    = rgLensShift(depth, innerAmt, innerH, outerAmt, outerH) * scale;
    float disp     = lerp(0.08, 0.14, lift) * lerp(1.0, -0.55, smoothstep(0.0, 0.5, far));

    float uvScale = lerp(0.88, max(0.72, lensParams.w), lift);
    float2 baseP  = controlLens.xy + v * scale * uvScale;
    float3 lin;
    if (abs(shift * disp) > 0.30) {
        lin.r = readAt(baseP - .5 + n * shift * (1.0 + disp)).r;
        lin.g = readAt(baseP - .5 + n * shift).g;
        lin.b = readAt(baseP - .5 + n * shift * (1.0 - disp)).b;
    } else {
        lin = readAt(baseP - .5 + n * shift);
    }
    float3 lens = rgVibrance(encode(lin), 1.12);
    float faceLo = lerp(0.045, 0.030, lift);
    float faceHi = lerp(0.92, 1.00, lift);
    lens = faceLo + lens * (faceHi - faceLo);

    // Restrained directional body shading so the thumb center stays crystal clear.
    float eBody = 1.0 - smoothstep(0.0, max(h.y * 0.78, 1.0), depth);
    lens *= 1.0 - 0.07 * eBody * eBody * near;
    lens = lerp(lens, 1.0, lerp(0.055, 0.085, lift) * eBody * eBody * far);

    // Crisp dark edge + delicate directional specular rim.
    float edgeBand = exp(-pow(max(depth - 0.16, 0.0) / 0.46, 2.0));
    float darkEdge = lerp(0.24, 0.42, lift);
    lens *= 1.0 - darkEdge * 0.42 * edgeBand * (1.0 - 0.90 * smoothstep(0.1, 0.8, far));

    float rw = 0.72;
    float lineRim = exp(-pow((depth - rw * 0.52) / (rw * 0.62), 2.0));
    float rimSoft = exp(-depth / (rw * 2.1)) * 0.34;
    float rimProf = 0.66 * lineRim + 0.34 * rimSoft;
    float halo = exp(-depth / 1.45) * 0.22 * smoothstep(0.0, 0.5, far);
    float dir = (1.0 - 0.72 * darkEdge) * pow(max(near, 1e-5), 1.55) + pow(max(far, 1e-5), 1.2);
    float key = lerp(0.24, 0.16, lift) + lerp(0.76, 0.84, lift) * min(dir, 1.0);
    float rimA = saturate(lerp(0.76, 0.94, lift) * (key * rimProf + dir * halo));
    float3 warmRim = lerp(float3(1.0, 0.96, 0.89), float3(1.0, 0.83, 0.60), smoothstep(0.25, 0.9, far) * 0.55);
    lens = lerp(lens, warmRim, rimA);

    return lerp(baseColor, lens, 1.0 - smoothstep(-aa, aa, d));
}

// Adaptive Liquid Glass, Ayman Omara (MIT). See docs/licenses/AdaptiveLiquidGlass.txt.
// tab_lens_content.frag and tab_vibrancy.frag, specialized to a dark
// three-slot bar and a single alpha mask. All distances below are in DIPs.
StructuredBuffer<uint> navMask : register(t7);
float glyph(float2 uv) {
    float2 q = clamp(uv * 3 - .5, 0, float2(790.999,154.999));
    int2 cell = int2(q);
    int k = cell.y * 792 + cell.x;
    float2 f = frac(q);
    return lerp(lerp(navMask[k] >> 24, navMask[k+1] >> 24, f.x),
                lerp(navMask[k+792] >> 24, navMask[k+793] >> 24, f.x), f.y) / 255.0;
}

float coverage(float2 uv) {
    if (scale >= 2) return glyph(uv);
    float delta = .255 / scale;
    return .25 * (glyph(uv+delta)+glyph(uv-delta)+
        glyph(uv+float2(delta,-delta))+glyph(uv+float2(-delta,delta)));
}

float3 tabContent(float2 pos, float2 n, float depth, float lift) {
    float cut = exp(-14.0/5.5);
    float v = saturate((exp(-depth/5.5) - cut) / (1 - cut));
    float wx = smoothstep(0,.72,abs(n.x)) * lift;
    float2 bendPx = n * (-.18 * 14.0 * v * wx);
    float blur = 1.25 * v * wx;
    float2 sp = pos + bendPx;
    if (blur < .012) return coverage(sp).xxx;
    float3 total = 0;
    float wsum = 0;
    [loop] for(int j=0;j<7;j++) {
        float a = (j-1) * 1.0471976;
        float2 tap = sp + (j == 0 ? 0 : blur) * (n*cos(a) + float2(-n.y,n.x)*sin(a));
        float weight = j == 0 ? 1.0 : .75;
        float m = glyph(tap);
        float2 shift = bendPx * .12;
        total += weight * lerp(m.xxx,float3(glyph(tap+shift),m,glyph(tap-shift)),v);
        wsum += weight;
        if(blur < .25) break;
    }
    return total/wsum;
}

// Sample the bar before compositing the lifted lens, with harmonized directional rim lighting.
float3 barSample(float2 delta, float2 halfBar, float3 glass, float3 page, float aa) {
    float2 q = float2(max(0, abs(delta.x) - halfBar.x + halfBar.y), delta.y);
    float lenQ = length(q);
    float edge = lenQ - halfBar.y - 4;
    float2 bn = float2(delta.x < 0 ? -q.x : q.x, q.y) / max(lenQ, 0.0001);
    float facing = dot(bn, float2(-0.64, -0.77));
    float near = max(facing, 0.0);
    float far  = max(-facing, 0.0);
    float dir = 0.80 * pow(max(near, 1e-5), 1.6) + pow(max(far, 1e-5), 1.25);
    float sd = max(-edge, 0.0);
    float lineRim = exp(-pow((sd - 0.40) / 0.48, 2.0));
    float rimSoft = exp(-sd / 1.9) * 0.28;
    float rimA = saturate(0.42 * (0.24 + 0.76 * min(dir, 1.0)) * (0.68 * lineRim + 0.32 * rimSoft));
    float3 col = lerp(glass, float3(0.96, 0.98, 1.0), rimA);
    return lerp(page, col, 1 - smoothstep(-aa, aa, edge));
}

float3 paintTabs(float3 baseColor, float2 p) {
    float2 local = (p - navTrack.xy) / scale;
    float2 halfBar = navTrack.zw / (2*scale);
    float2 delta = local - halfBar;
    [branch] if (navTrack.z < 1 || any(abs(delta) > halfBar + 19)) return baseColor;
    float lift = saturate(lensParams.x);
    float2 origin = (navLens.xy-navTrack.xy)/scale;
    float2 v = local-origin;
    float2 h = navLens.zw/scale + float2(2,0) + float2(5.5, 5.0)*lift;
    float2 radial = float2(sign(v.x)*max(0,abs(v.x)-h.x+h.y),v.y);
    float2 n = radial/max(length(radial),.0001);
    float d = length(radial)-h.y;
    float aa = .55/scale;
    float mask = 1-smoothstep(-aa,aa,d);
    float2 rim = float2(max(0,abs(delta.x)-halfBar.x+halfBar.y),delta.y);
    float bd = length(rim)-halfBar.y-4;
    baseColor *= 1-.10*lift*exp(-.02*pow(max(0,d-6*n.y),2));
    if (bd > aa && mask == 0) return baseColor;

    float3 backdrop = encode(samplePyramid(coarse, p, 8));
    float3 glass = .058 + backdrop*.28 + .028*lift;
    float3 c = barSample(delta,halfBar,glass,baseColor,aa);

    // Unified glass pill for both resting active tab and traveling lens:
    // subtle translucent refraction + directional specular rim at rest, smoothly amplifying when lifted.
    float3 pill = c;
    [branch] if (mask > 0) {
        float depth = max(0.0, -d);
        float2 light = float2(-0.64, -0.77);
        float facing = dot(n, light);
        float near = max(facing, 0.0);
        float far  = max(-facing, 0.0);

        float innerAmt = lerp(5.5, 14.5, lift);
        float innerH   = min(lerp(7.5, 11.0, lift), h.y * 0.88);
        float outerAmt = lerp(1.6, 3.8, lift);
        float outerH   = lerp(2.2, 2.6, lift);
        float shift    = rgLensShift(depth, innerAmt, innerH, outerAmt, outerH);
        float2 sp      = delta + n * shift;
        float disp     = 0.12 * lift;
        float3 page    = encode(readAt(p - .5 + n * shift * scale)) * lerp(0.85, 0.72, lift);
        float3 refr    = barSample(sp, halfBar, glass, page, aa);
        if (lift > .02 && abs(shift * disp) > 0.18) {
            float2 split = n * shift * disp;
            refr.r = barSample(sp + split, halfBar, glass, page, aa).r;
            refr.b = barSample(sp - split, halfBar, glass, page, aa).b;
        }
        // Subtle frosted glass lift so the active tab stays clearly legible and translucent at rest.
        float3 bodyTint = lerp(0.82 * glass + 0.095, 0.76 * glass + 0.065, lift);
        pill = lerp(refr, bodyTint, lerp(0.56, 0.24, lift));

        // Subtle inner edge depth + harmonized directional specular rim (even when resting!).
        float eBody = 1.0 - smoothstep(0.0, max(h.y * 0.78, 1.0), depth);
        pill *= 1.0 - lerp(0.04, 0.07, lift) * eBody * eBody * near;
        pill = lerp(pill, 1.0, lerp(0.045, 0.08, lift) * eBody * eBody * far);

        float edgeBand = exp(-pow(max(depth - 0.16, 0.0) / 0.48, 2.0));
        pill *= 1.0 - lerp(0.14, 0.28, lift) * 0.45 * edgeBand * (1.0 - 0.90 * smoothstep(0.1, 0.8, far));

        float rw = 0.68;
        float lineRim = exp(-pow((depth - rw * 0.52) / (rw * 0.62), 2.0));
        float rimSoft = exp(-depth / (rw * 1.95)) * 0.28;
        float rimProf = 0.68 * lineRim + 0.32 * rimSoft;
        float halo = exp(-depth / 1.2) * lerp(0.12, 0.22, lift) * smoothstep(0.0, 0.5, far);
        float dir = 0.82 * pow(max(near, 1e-5), 1.6) + pow(max(far, 1e-5), 1.25);
        float key = lerp(0.28, 0.18, lift) + lerp(0.72, 0.82, lift) * min(dir, 1.0);
        float rimA = saturate(lerp(0.52, 0.84, lift) * (key * rimProf + dir * halo));
        pill = lerp(pill, float3(0.97, 0.99, 1.0), rimA);
    }
    c = lerp(c, pill, mask);

    float lb = dot(glass,float3(.3,.59,.11));
    float3 plain = saturate(.78-.03*(lb-.075)).xxx;
    float3 selected = float3(1,1,1);
    float2 uv = local * float2(264,52)/(2*halfBar);
    float3 normal = lerp(c,plain,coverage(uv));
    [branch] if(mask > 0) {
        float2 cellCenter = float2((floor(uv.x/88)+.5)*88,26);
        float2 zoomed = uv - (uv-cellCenter)*(1-1/(1+float2(.12,.11)*lift));
        float3 alpha = tabContent(zoomed,n,max(0,-d),lift);
        return lerp(normal,lerp(c,selected,alpha),mask);
    }
    return normal;
}

float4 PS(float4 pos : SV_Position) : SV_Target {
    float2 p = pos.xy;
    float3 c = source[int2(p)].rgb;
    c = controlSurface(encode(c),p);
    float alpha = saturate(.5 - rounded(p, float4(0, 0, resolution), corner));
    return float4(paintTabs(c,p) * alpha, alpha);
}

