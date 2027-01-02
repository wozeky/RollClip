cbuffer Frame : register(b0) {
    uint2 resolution;
    uint shapeCount, groupCount;
    float seconds, resetHistory, scale, corner;
    float4 flow;        // pointer xy and local travel zw (physical px)
    float4 navLens;     // top nav lens centre xy and half size zw, zero when absent
    float4 controlLens; // slider/duration lens centre xy and half size zw, zero when absent
    float4 lensParams;  // x=navLift, y=controlLift, z=navUvScale, w=controlUvScale
    float4 navTrack;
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
    float aspect = res.x / res.y;
    float2 uv = (pixel / res - float2(.50, .50)) * 2.0;
    uv.x *= aspect;

    // Gentle Gargantua tilt (~14 deg, lower-left to upper-right)
    const float cosT = 0.971338;
    const float sinT = 0.237703;
    float2 rp = float2(uv.x * cosT - uv.y * sinT, uv.x * sinT + uv.y * cosT);
    float r = length(rp);
    float ang = atan2(rp.y, rp.x);

    const float R = 0.34;
    float horizon = smoothstep(R - 0.008, R + 0.015, r);
    float beam = clamp(0.80 - 0.40 * (rp.x / (r + 0.35)), 0.32, 1.25);

    // Gravitationally lensed upper dome & ember lower under-arc
    float dr = max(0.0, r - R);
    float upperM = smoothstep(-0.25, 0.30, -rp.y / (r + 0.04));
    float lowerM = smoothstep(-0.12, 0.38,  rp.y / (r + 0.04));
    float archF = 0.65 + 0.55 * bhFbm(float2(dr * 18.0 - seconds * 0.08, ang * 1.4 + dr * 3.5));
    float upperArch = (exp(-dr * 7.2) * 0.85 + exp(-dr * 2.6) * 0.24) * upperM * archF;
    float lowerArch = (exp(-dr * 10.5) * 0.52 + exp(-dr * 4.0) * 0.10) * lowerM * archF;
    float photon = exp(-abs(r - (R + 0.007)) * 95.0) * (0.95 * upperM + 0.50 * lowerM);
    float arch = (upperArch + lowerArch + photon) * horizon * beam;

    // Foreground tilted accretion disk sweeping smoothly across the front
    float dy = rp.y - 0.075 + 0.055 * (1.0 - exp(-rp.x * rp.x * 1.4));
    float thick = 0.032 + 0.068 * smoothstep(0.18, 1.30, abs(rp.x));
    float diskF = 0.58 + 0.62 * bhFbm(float2(rp.x * 2.2 - seconds * 0.15, dy * 19.0 + abs(rp.x) * 1.6));
    float diskEnv = exp(-(dy * dy) / (thick * thick));
    float diskLen = exp(-max(0.0, abs(rp.x) - 0.25) * 0.88);
    float sideDiff = abs(rp.x) - (R + 0.09);
    float sideFlare = exp(-(sideDiff * sideDiff) / 0.025) * exp(-(dy * dy) / 0.006) * 0.55;
    float disk = (diskEnv * diskLen * 0.92 + sideFlare) * diskF * beam;

    float total = arch + disk;

    // Deep obsidian -> burnt copper/ember -> champagne gold -> crisp ivory core
    float ember = lowerM * 0.65 * (1.0 - smoothstep(0.0, 0.22, abs(dy) / (thick + 0.02)));
    float tMid = smoothstep(0.04, 0.50, total);
    float tHot = smoothstep(0.45, 1.45, total);
    float3 lowCol = float3(0.78, 0.25 - 0.07 * ember, 0.07);
    float3 midCol = float3(0.98, 0.68 - 0.14 * ember, 0.36 - 0.10 * ember);
    float3 hotCol = float3(1.00, 0.95, 0.87);
    float3 c = lerp(lerp(lowCol, midCol, tMid), hotCol, tHot) * total;

    // Subtle warm obsidian ambient halo so top nav & bottom dock catch crisp bevel light
    float halo = exp(-r * r * 0.75) * 0.026 * horizon;
    c += float3(0.0020, 0.0020, 0.0024) + halo * float3(1.15, 0.88, 0.70);

    // Controlled HDR roll-off so white UI text stays sharp and legible across all panels.
    return c * 0.58 / (1.0 + 1.35 * luma(c));
}

[numthreads(8,8,1)]
void Backdrop(uint3 id : SV_DispatchThreadID) {
    if (any(id.xy >= resolution)) return;
    // Glass Lab reference plate, isolated from the production backdrop.
    if (seconds < 0) { dst[id.xy] = float4(0,0,0,1); return; }
    float2 res = float2(resolution);
    float2 pixel = float2(id.xy) + .5;
    // Resolve a 2x2 subpixel grid at the photon ring in linear light.
    // The renderer caches this pass. No extra full-size render targets.
    float radius = length(pixel - .5 * res) * (2.0 / res.y);
    [branch] if (abs(radius - .347) < .035) {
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

    float rw = 0.68;
    float lineRim = exp(-pow((depth - rw * 0.52) / (rw * 0.62), 2.0));
    float rimSoft = exp(-depth / (rw * 1.95)) * 0.28;
    float rimProf = 0.68 * lineRim + 0.32 * rimSoft;
    float halo = exp(-depth / 1.2) * 0.18 * smoothstep(0.0, 0.5, far);
    float dir = (1.0 - 0.72 * darkEdge) * pow(max(near, 1e-5), 1.6) + pow(max(far, 1e-5), 1.25);
    float key = lerp(0.22, 0.14, lift) + lerp(0.78, 0.86, lift) * min(dir, 1.0);
    float rimA = saturate(lerp(0.72, 0.92, lift) * (key * rimProf + dir * halo));
    lens = lerp(lens, 1.0, rimA);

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

