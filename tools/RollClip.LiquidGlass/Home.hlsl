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

// Invert Reduce's texel-centre mapping, including odd-sized windows.
float3 upsampleGlass(Texture2D<float4> level, uint2 pixel, uint factor) {
    int2 last = int2(resolution / factor) - 1;
    float2 pos = clamp((float2(pixel) + .5) / float(factor) - .5, 0.0, float2(last));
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

// Adapted from liquidGL v3 (NaughtyDuk, MIT; see licenses/liquidGL.txt).
// A narrow, high-power bevel rides on a much gentler shoulder.
// Measure displacement in physical pixels so resizing cannot change lens power.
float bend(float edge) {
    float e2 = edge * edge, e4 = e2 * e2;
    return .31 * edge + 1.04 * e4 * e4 * e2;
}
float3 disperse(float2 p, float2 offset) {
    return float3(readAt(p + offset * .975).r, readAt(p + offset).g, readAt(p + offset * 1.025).b);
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

        float mask = all(p >= shape.clipRect.xy) && all(p < shape.clipRect.zw);
        float shadow = max(0, d - (7 + 2 * isSheet) * scale * g.y);
        float shadowStrength = lerp(.22, .16, isSheet);
        float3 under = c * (1 - mask * shadowStrength * exp2(-shadow * shadow / (lerp(165, 220, isSheet) * scale * scale)));
        if (d >= 1) { c = under; continue; }

        float confidence = smoothstep(.18, .91, length(g));
        g *= rsqrt(max(.00001, dot(g, g)));
        float b = max(1, min(shape.radius * .84, lerp(14, 10, isSheet) * scale));
        float t = saturate(-d / b);
        float slope = (1 - smoothstep(0, 1, t)) * lerp(1, confidence, smoothstep(0, 3, -d));
        // Adaptive Liquid Glass dark profile. Distances are logical pixels.
        float depth = max(0,-d) / scale;
        float cut = exp(-8.25/1000);
        float band = saturate((exp(-depth/1000)-cut)/(1-cut));
        float press = saturate(shape.motion.y);
        float hover = saturate(shape.motion.x);
        float refraction = (.4*8.25*band+12*exp(-depth/8)) * scale * confidence;
        float2 offset = g * refraction * lerp(.68,.28,isSheet) + (p-warped)*.46;
        float3 blurred = upsampleGlass(coarse,id.xy,8);
        float3 detail = upsampleGlass(wide,id.xy,4);
        float3 backdrop = lerp(detail,blurred,lerp(.52,.95,isSheet));
        float brightness = history[int2(shape.groupId,0)].r;
        float exposure = 1-.43*smoothstep(.04,.42,brightness);
        float3 diffuse = encode(backdrop * exposure);
        float3 glass = .069 + diffuse * (isSheet>.5 ? .19 : (isRegular>.5 ? .265 : .31));
        float3 bent = encode(disperse(p-.5,offset));
        glass = lerp(glass,.072+.5*bent, (.15+.56*band)*slope*(1-.6*isSheet));
        // Dark selected pill, matching the tab vibrancy transfer.
        float proximity = reach * saturate(length(flow.zw)/scale);
        float raised = saturate(.34*hover+.65*press+.22*proximity);
        glass = lerp(glass,.877*glass+.139,raised);
        if(isAccent>.5) glass = lerp(glass,float3(.85,.12,.16),.66);
        float2 axis = normalize(float2(-.65+.24*hover,-.77)+.018*reach*clamp(flow.zw/scale,-8,8));
        float spec = pow(abs(dot(g,axis)),5);
        float3 edgeTint = float3(.92,.96,1)+g.x*float3(.075,.01,-.09);
        float lip = exp(-2.4*abs(d/scale+.55));
        glass += edgeTint*(.085+.12*spec+.078*raised)*lip;
        glass += .026*spec*band;
        glass = toLinear(glass);
        c = lerp(under, glass, mask * saturate(.5 - d));
    }
    dst[id.xy] = float4(c, 1);
}

// Render-target conversion to B8G8R8A8_UNORM without requiring BGRA UAV support.
float4 VS(uint vid : SV_VertexID) : SV_Position {
    return float4(vid == 1 ? 3 : -1, vid == 2 ? -3 : 1, 0, 1);
}

// The duration and volume controls use the same lift and capsule optics
// as the selected tab. Sample the composited panel, never a video frame.
float3 controlSurface(float3 baseColor, float2 p) {
    float2 v = (p-controlLens.xy)/scale;
    float2 h = controlLens.zw/scale;
    if (h.y<.5 || any(abs(v)>h+10)) return baseColor;
    float lift = saturate(lensParams.y);
    float2 radial = float2(sign(v.x)*max(0,abs(v.x)-h.x+h.y),v.y);
    float2 n = radial/max(.0001,length(radial));
    float d = length(radial)-h.y;
    float aa = .55/scale;
    baseColor *= 1-.1*lift*exp(-.02*pow(max(0,d-4*n.y),2));
    if(d>=aa) return baseColor;
    float depth = max(0,-d);
    float band = saturate((exp(-depth/6)-exp(-20.0/6))/(1-exp(-20.0/6)));
    float2 offset = n * (4+5*lift)*scale*band;
    float3 bent = encode(disperse(controlLens.xy-.5+v*scale*max(.5,lensParams.w),offset));
    float3 lens = lerp(.877*baseColor+.139,.058+bent,.64*lift);
    lens += float3(.01,.065,.11)*(1-.5*lift);
    float spec = pow(abs(dot(n,float2(-.64,-.768))),5);
    lens += (.1+.17*spec+.1*lift)*exp(-2.3*abs(d+.56));
    return lerp(baseColor,lens,1-smoothstep(-aa,aa,d));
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
    float cut = exp(-20.0/6.0);
    float v = saturate((exp(-depth/6) - cut) / (1 - cut));
    float wx = smoothstep(0,.7,abs(n.x)) * lift;
    float2 bendPx = n * (-.4 * 20 * v * wx);
    float blur = 2.5 * v * wx;
    float2 sp = pos + bendPx;
    if (blur < .012) return coverage(sp).xxx;
    float3 total = 0;
    float wsum = 0;
    [loop] for(int j=0;j<7;j++) {
        float a = (j-1) * 1.0471976;
        float2 tap = sp + (j == 0 ? 0 : blur) * (n*cos(a) + float2(-n.y,n.x)*sin(a));
        float weight = j == 0 ? 1.0 : .75;
        float m = glyph(tap);
        float2 shift = bendPx * .15;
        total += weight * lerp(m.xxx,float3(glyph(tap+shift),m,glyph(tap-shift)),v);
        wsum += weight;
        if(blur < .25) break;
    }
    return total/wsum;
}

// Sample the bar before compositing the lifted lens. The long edges
// pull the underlying bar inward, leaving a dark lip over its ends.
float3 barSample(float2 delta, float2 halfBar, float3 glass, float3 page, float aa) {
    float2 q = float2(max(0,abs(delta.x)-halfBar.x+halfBar.y),delta.y);
    float edge = length(q)-halfBar.y-4;
    return lerp(page,glass+.085*exp(-2.4*abs(edge+.52)),1-smoothstep(-aa,aa,edge));
}

float3 paintTabs(float3 baseColor, float2 p) {
    float2 local = (p - navTrack.xy) / scale;
    float2 halfBar = navTrack.zw / (2*scale);
    float2 delta = local - halfBar;
    [branch] if (navTrack.z < 1 || any(abs(delta) > halfBar + 19)) return baseColor;
    float lift = saturate(lensParams.x);
    float2 origin = (navLens.xy-navTrack.xy)/scale;
    float2 v = local-origin;
    float2 h = navLens.zw/scale + float2(2,0) + float2(8.95,11.3)*lift;
    float2 radial = float2(sign(v.x)*max(0,abs(v.x)-h.x+h.y),v.y);
    float2 n = radial/max(length(radial),.0001);
    float d = length(radial)-h.y;
    float aa = .55/scale;
    float mask = 1-smoothstep(-aa,aa,d);
    float2 rim = float2(max(0,abs(delta.x)-halfBar.x+halfBar.y),delta.y);
    float bd = length(rim)-halfBar.y-4;
    baseColor *= 1-.10*lift*exp(-.02*pow(max(0,d-6*n.y),2));
    if (bd > aa && mask == 0) return baseColor;

    float3 backdrop = encode(upsampleGlass(coarse,uint2(p),8));
    float3 glass = .069 + backdrop*.31 + .043*lift;
    float3 c = barSample(delta,halfBar,glass,baseColor,aa);
    float3 pill = .877*glass+.139;
    float3 lensBg = c;
    [branch] if(mask > 0 && lift > .001) {
        // tabLensDark displacement and outward tail from liquid_glass.frag.
        float depth = max(0,-d);
        float cut = exp(-8.25/1000);
        float profile = saturate((exp(-depth/1000)-cut)/(1-cut));
        float bendPx = (.4*8.25*profile+12*exp(-depth/8)) *
                       (1-smoothstep(0,.7,abs(n.x))) * lift;
        float2 sp = delta + n*bendPx;
        float2 split = n*bendPx*.3;
        float3 page = encode(readAt(p-.5+n*bendPx*scale))*.5;
        lensBg = barSample(sp,halfBar,glass,page,aa);
        lensBg.r = barSample(sp+split,halfBar,glass,page,aa).r;
        lensBg.b = barSample(sp-split,halfBar,glass,page,aa).b;
        float3 rimHue = float3(.27,.28,.29) + n.x*float3(-.014,-.067,-.11);
        lensBg += .066 + rimHue*exp(-2.3*abs(d+.56));
    }
    c = lerp(c,lerp(pill,lensBg,lift),mask);

    float lb = dot(glass,float3(.3,.59,.11));
    float3 plain = saturate(.96-.03*(lb-.075)+.37*(glass-lb));
    float3 selected = saturate(float3(.025,.68,1)+.15*(lb-.075));
    float2 uv = local * float2(264,52)/(2*halfBar);
    float3 normal = lerp(c,plain,coverage(uv));
    [branch] if(mask > 0) {
        float2 cellCenter = float2((floor(uv.x/88)+.5)*88,26);
        float2 zoomed = uv - (uv-cellCenter)*(1-1/(1+float2(.21,.19)*lift));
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

