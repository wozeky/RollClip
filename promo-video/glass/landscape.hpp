// Aurora edition backlit silk waves, radiant pearl moon with subtle concentric
// halo, time-of-day transitions (Aurora / Midnight Violet / Mint Sunrise), and
// optical glass droplets.
namespace landscape_detail {

constexpr int kRidgeCount = 12;
constexpr int kTileCols = 16;
constexpr int kDropletCount = 8;

struct Palette {
  V skyTop, skyMid, skyHor;
  V moonCore, moonLimb, moonGlow, haloRing;
  V rimBase, rimPeak;
  V hillTop[kRidgeCount], hillBot[kRidgeCount];
  float auraScale, ringScale, hillGlowScale;
  float edgeBase, edgeSun, crestSpec;
};

struct Ridge {
  float baseY, phi, freq, amp, spread, project;
  float blur, invTwoBlur, invEdgeW;
  V lo, hi, rim, rimPeak;
};

inline V blendMode(V aurora, V nightCol, V blueCol, float night, float blue) {
  return mix(mix(aurora, nightCol, night), blueCol, blue);
}

inline Palette makePalette(float night, float blue) {
  // Aurora: luminous blue-violet & sapphire-indigo silk waves, lilac sky,
  // orchid pink rim lighting, radiant pearl moon.
  // Night: deep midnight violets with glowing orchid-violet edges.
  // Blue: turquoise teal mint sunrise with rich ocean-teal foreground depth.
  static constexpr V kAuroraTop[kRidgeCount] = {
      {162, 128, 232}, {138, 112, 228}, {116, 96, 222}, {96, 80, 214},
      {80, 66, 200},   {66, 54, 184},   {54, 43, 166},  {44, 34, 148},
      {36, 26, 128},   {29, 20, 108},   {23, 15, 88},   {18, 11, 72}};
  static constexpr V kAuroraBot[kRidgeCount] = {
      {72, 52, 152}, {58, 40, 138}, {46, 30, 124}, {35, 22, 110},
      {27, 16, 94},  {20, 12, 80},  {15, 9, 66},   {12, 6, 54},
      {9, 5, 44},    {7, 3, 35},    {5, 2, 28},    {4, 2, 22}};

  Palette p{};
  p.skyTop = blendMode({50, 40, 118}, {10, 6, 28}, {14, 78, 118}, night, blue);
  p.skyMid = blendMode({120, 86, 184}, {26, 12, 56}, {36, 148, 174}, night, blue);
  p.skyHor =
      blendMode({214, 156, 232}, {68, 28, 102}, {166, 242, 224}, night, blue);

  // Pearlescent disc stops kept below clipping so spherical luster stays visible
  p.moonCore =
      blendMode({250, 242, 255}, {230, 214, 252}, {246, 255, 249}, night, blue);
  p.moonLimb =
      blendMode({214, 180, 242}, {154, 118, 218}, {168, 242, 234}, night, blue);
  p.moonGlow =
      blendMode({238, 174, 244}, {164, 88, 230}, {168, 248, 234}, night, blue);
  p.haloRing =
      blendMode({250, 212, 254}, {198, 134, 250}, {198, 255, 244}, night, blue);

  p.rimBase =
      blendMode({255, 96, 198}, {226, 98, 255}, {140, 255, 230}, night, blue);
  p.rimPeak =
      blendMode({255, 162, 230}, {246, 168, 255}, {204, 255, 246}, night, blue);

  p.auraScale = mix(mix(0.24f, 0.17f, night), 0.25f, blue);
  p.ringScale = mix(mix(1.00f, 0.72f, night), 0.86f, blue);
  p.hillGlowScale = mix(mix(0.11f, 0.07f, night), 0.12f, blue);
  p.edgeBase = mix(mix(0.19f, 0.31f, night), 0.17f, blue);
  p.edgeSun = mix(mix(0.13f, 0.15f, night), 0.12f, blue);
  p.crestSpec = mix(mix(0.14f, 0.24f, night), 0.15f, blue);

  for (int n = 0; n < kRidgeCount; n++) {
    float f = n / float(kRidgeCount - 1);
    float fCurve = f * (0.68f + 0.32f * f);
    float fBlue = sat(f * 1.12f);
    float fBlueCurve = fBlue * (0.62f + 0.38f * fBlue);
    V nightTop = mix(V{74, 34, 128}, V{17, 7, 40}, fCurve);
    V nightBot = mix(V{24, 9, 56}, V{4, 2, 15}, fCurve);
    V blueTop = mix(V{106, 222, 212}, V{9, 58, 94}, fBlueCurve);
    V blueBot = mix(V{20, 96, 124}, V{3, 18, 40}, fBlueCurve);
    p.hillTop[n] = blendMode(kAuroraTop[n], nightTop, blueTop, night, blue);
    p.hillBot[n] = blendMode(kAuroraBot[n], nightBot, blueBot, night, blue);
  }
  return p;
}

inline void blur1D(const V *src, V *dst, int len, float step) {
  const int d1 = int(step);
  const float f1 = step - d1;
  const float s2 = step * 2.f;
  const int d2 = int(s2);
  const float f2 = s2 - d2;
  const int last = len - 1;

  auto sample = [&](int idx, int d, float f, int sign) -> V {
    int p = idx + sign * d;
    int q = p + sign;
    p = p < 0 ? 0 : (p > last ? last : p);
    q = q < 0 ? 0 : (q > last ? last : q);
    return src[p] + (src[q] - src[p]) * f;
  };

  constexpr float kW0 = 6.f / 16.f;
  constexpr float kW1 = 4.f / 16.f;
  constexpr float kW2 = 1.f / 16.f;

  const int safeLo = min(len, d2 + 1);
  const int safeHi = max(safeLo, len - d2 - 1);

  for (int i = 0; i < safeLo; i++) {
    V a1 = sample(i, d1, f1, -1) + sample(i, d1, f1, 1);
    V a2 = sample(i, d2, f2, -1) + sample(i, d2, f2, 1);
    dst[i] = src[i] * kW0 + a1 * kW1 + a2 * kW2;
  }
  for (int i = safeLo; i < safeHi; i++) {
    V l1 = src[i - d1] + (src[i - d1 - 1] - src[i - d1]) * f1;
    V r1 = src[i + d1] + (src[i + d1 + 1] - src[i + d1]) * f1;
    V l2 = src[i - d2] + (src[i - d2 - 1] - src[i - d2]) * f2;
    V r2 = src[i + d2] + (src[i + d2 + 1] - src[i + d2]) * f2;
    dst[i] = src[i] * kW0 + (l1 + r1) * kW1 + (l2 + r2) * kW2;
  }
  for (int i = safeHi; i < len; i++) {
    V a1 = sample(i, d1, f1, -1) + sample(i, d1, f1, 1);
    V a2 = sample(i, d2, f2, -1) + sample(i, d2, f2, 1);
    dst[i] = src[i] * kW0 + a1 * kW1 + a2 * kW2;
  }
}

} // namespace landscape_detail

// Backlit parallel silk waves with pearl moon, subtle concentric halo, and
// smooth curved shading.
void Film::world(float X, float Y, float sunX, float sunY, float zoom,
                 float phase, float night, float blue) {
  using namespace landscape_detail;
  dark = night;
  cool = blue;

  const int M = min(W, 648);
  const int K = round(M * H);
  const float invM = 1.f / M;
  const float invZoom = 1.f / zoom;
  const float r = 0.291f * min(1.6f, zoom);
  const float invR = 1.f / r;
  const float discAA = 1.25f * invM * invR;
  const bool applyBlur = (W > 500);
  const bool directOut = (!applyBlur && M == W && K == N);

  const Palette pal = makePalette(night, blue);

  Ridge ridges[kRidgeCount];
  for (int n = 0; n < kRidgeCount; n++) {
    float depth = 2.75f - 0.135f * n;
    float project = 2.4f / depth;
    float blur = 1.05f * invM + 0.005f * G(n * 0.45f) + 0.003f * max(0, n - 7);
    float edgeW = 0.0068f * zoom + blur;
    float farMix = (n < 3) ? (0.24f - 0.08f * n) : 0.f;
    V rimLayer = mix(pal.rimBase, pal.haloRing, farMix);
    ridges[n] = {
        Y + zoom * (0.358f + n * 0.17f),
        phase + 1.66f * n + t * (0.31f + 0.033f * n),
        (4.75f + hash1(n + 10) * 2.19f) / project,
        0.066f + 0.037f * hash1(n + 1),
        zoom * (0.279f + 0.09f * hash1(n + 4)),
        project,
        blur,
        1.f / (2.f * blur),
        1.f / edgeW,
        pal.hillBot[n],
        pal.hillTop[n],
        rimLayer,
        pal.rimPeak,
    };
  }

  const float coc =
      applyBlur
          ? (1.3f + 3.61f * G((t - 5.12f) * 3.f) + 1.8f * G((t - 3.9f) * 1.2f))
          : 0.f;
  const float blurStep = coc * 0.55f;

  Img skyBuf;
  if (!directOut)
    skyBuf = Img(M, K);
  Img &target = directOut ? out : skyBuf;

  vector<V> col(K);
  vector<V> colBlur(applyBlur ? K : 0);
  vector<V> tile(kTileCols * K);

  float ry[kRidgeCount], rslope[kRidgeCount], rsurf[kRidgeCount];
  float rca[kRidgeCount], rsa[kRidgeCount], rcb[kRidgeCount], rsb[kRidgeCount];
  float rb[kRidgeCount];
  int j0[kRidgeCount], j1[kRidgeCount];

  for (int iBase = 0; iBase < M; iBase += kTileCols) {
    const int cols = min(kTileCols, M - iBase);
    for (int ci = 0; ci < cols; ci++) {
      const int i = iBase + ci;
      const float x = (i + 0.5f) * invM - 0.5f;
      const float dx = x - sunX;
      const float dx2 = dx * dx;
      const float sunAz16 = G(dx * 1.6f);
      const float sunAz195 = G(dx * 1.95f);

      // Evaluate ridge profiles and exact front-to-back occlusion spans
      int occ = K;
      for (int n = kRidgeCount - 1; n >= 0; n--) {
        const Ridge &rg = ridges[n];
        float a = (x * invZoom + rg.project * X) * rg.freq + rg.phi;
        float b = 0.71f * rg.phi + 1.56f * a + 0.75f * n;
        float cAng = 0.56f * a + 2.f * n;
        float sa = sinf(a), ca = cosf(a);
        float sb = sinf(b), cb = cosf(b);
        float sc = sinf(cAng), cc = cosf(cAng);
        float y = rg.baseY + zoom * (rg.amp * sa + 0.021f * cb + 0.052f * sc);

        int startJ = max(0, int((y - rg.blur) * M));
        int endJ = occ;
        j0[n] = startJ;
        j1[n] = endJ;

        if (startJ < endJ) {
          ry[n] = y;
          rslope[n] = rg.freq * (rg.amp * ca - 0.0328f * sb + 0.0291f * cc);
          rsurf[n] = rg.spread * (0.86f + 0.23f * sinf(0.6f * b + 1.7f * n));
          rca[n] = ca;
          rsa[n] = sa;
          rcb[n] = cb;
          rsb[n] = sb;
          rb[n] = b;
        }
        int opaqueJ = int(ceilf((y + rg.blur) * M));
        if (opaqueJ < occ)
          occ = max(0, opaqueJ);
      }

      // 1. Sky + Radiant Pearl Moon + Subtle Concentric Halo (only down to occ)
      const float skyGain = 0.94f * invZoom;
      const float skyOff = 0.06f + skyGain * (0.03f - Y);
      const float ux = dx * invR;
      const float uxShift = ux + 0.24f;
      const float uxShift2 = uxShift * uxShift;
      const bool nearMoonX = fabsf(ux) < 2.55f;

      for (int j = 0; j < occ; j++) {
        float y = (j + 0.5f) * invM;
        float gy = sat(skyOff + skyGain * y);
        // Smooth C-infinity quadratic atmospheric sky blend
        V sA = mix(pal.skyTop, pal.skyMid, gy);
        V sB = mix(pal.skyMid, pal.skyHor, gy);
        V v = mix(sA, sB, gy);

        float dy = y - sunY;
        float d2 = dx2 + dy * dy;
        float u2 = d2 * invR * invR;

        // Continuous silky lunar aura (no moat gap outside disc edge)
        float bloom = 1.f / (1.f + 0.62f * u2);
        v += pal.moonGlow * (pal.auraScale * bloom);

        if (nearMoonX && u2 < 6.5f) {
          float u = sqrtf(u2);
          // Continuous close corona + delicate gossamer concentric halo rings
          if (u > 0.95f) {
            float du = max(0.f, u - 0.99f);
            float corona = 0.14f * bump(du * 4.2f) * pal.ringScale;
            float r1 = 0.048f * G((u - 1.15f) * 21.f);
            float r2 = 0.032f * G((u - 1.38f) * 16.f);
            float r3 = 0.018f * G((u - 1.66f) * 12.f);
            float rings = (r1 + r2 + r3) * pal.ringScale;
            v += pal.moonGlow * corona + pal.haloRing * rings +
                 pal.moonCore * (r1 * 0.25f * pal.ringScale);
          }
          // Radiant pearl moon disc with soft spherical sheen & inner pearl ring
          if (u < 1.f + discAA) {
            float mask = S(1.f + discAA, 1.f - discAA, u);
            float uy = dy * invR;
            float uyShift = uy + 0.28f;
            float luster = G(sqrtf(uxShift2 + uyShift * uyShift) * 1.45f);
            float innerRing = G((u - 0.87f) * 14.f);
            float limb = sat(u2);
            V moonCol = mix(pal.moonCore, pal.moonLimb, limb * 0.78f) +
                        wh * (0.065f * luster + 0.045f * innerRing);
            v = mix(v, moonCol, mask);
          }
        }
        col[j] = v;
      }

      // 2. Layered silk ridges (back-to-front, visible spans only)
      for (int n = 0; n < kRidgeCount; n++) {
        const int sJ = j0[n], eJ = j1[n];
        if (sJ >= eJ)
          continue;

        const Ridge &rg = ridges[n];
        const float y = ry[n];
        const float slope = rslope[n];
        const float invSurf = 1.f / rsurf[n];
        const float cosAPlus = rca[n] * 0.908966f - rsa[n] * 0.416871f;
        const float illum =
            0.93f + (0.14f * cosAPlus + 0.12f * sinf(1.45f * rb[n])) +
            0.095f * (sunX - x) * slope;
        const float glow = sunAz195 * G((y - sunY) * 2.f);

        const V low = rg.lo * (0.82f + 0.17f * illum + 0.09f * rsb[n]);
        const V high = rg.hi * (illum - 0.03f) +
                       pal.moonGlow * (pal.hillGlowScale * glow);
        const V edge =
            rg.rim * (pal.edgeBase + pal.edgeSun * sunAz16 + 0.058f * rcb[n]);
        const V sheenCol =
            rg.rim * ((0.088f + 0.024f * slope) * (0.38f + 0.62f * sunAz16));
        const V crestCol =
            rg.rimPeak * (pal.crestSpec * (0.42f + 0.58f * sunAz16));

        const float blur = rg.blur;
        const float invTwoBlur = rg.invTwoBlur;
        const float invEdgeW = rg.invEdgeW;
        const float slopeK = 0.092f * slope;
        // A ridge can start above the viewport during the replay zoom.
        const int opaqueStart = clamp(int(ceilf((y + blur) * M)), sJ, eJ);

        auto shadePixel = [&](float q) -> V {
          float l = sat(q * invSurf);
          float nz = sqrtf(max(0.f, l * (2.f - l)));
          float ny = 1.f - l;
          float diff = sat(ny * 0.94f + 0.068f - 0.062f * nz + slopeK * nz);
          float silk = diff * diff * (2.2f - 1.2f * diff);
          V c = mix(low, high, silk);
          c += sheenCol * G((l - 0.18f) * 3.9f);
          float crest = bump(q * invEdgeW);
          c += edge * (crest + 0.34f * G(q * 22.f)) + crestCol * crest;
          return c;
        };

        for (int j = sJ; j < opaqueStart; j++) {
          float q = (j + 0.5f) * invM - y;
          float alpha = ss((q + blur) * invTwoBlur);
          col[j] = mix(col[j], shadePixel(q), alpha);
        }
        for (int j = opaqueStart; j < eJ; j++) {
          float q = (j + 0.5f) * invM - y;
          col[j] = shadePixel(q);
        }
      }

      // 3. L1 vertical lens blur & store into transpose tile
      const V *srcCol = col.data();
      if (applyBlur) {
        blur1D(col.data(), colBlur.data(), K, blurStep);
        srcCol = colBlur.data();
      }
      memcpy(tile.data() + ci * K, srcCol, K * sizeof(V));
    }

    // Transpose 16-column tile into row-major target image
    for (int j = 0; j < K; j++) {
      V *rowOut = &target.at(iBase, j);
      for (int ci = 0; ci < cols; ci++)
        rowOut[ci] = tile[ci * K + j];
    }
  }

  if (directOut)
    return;

  // 4. L1 horizontal lens blur on row-major skyBuf
  if (applyBlur) {
    vector<V> rowTmp(M);
    for (int j = 0; j < K; j++) {
      V *rowPtr = &skyBuf.at(0, j);
      memcpy(rowTmp.data(), rowPtr, M * sizeof(V));
      blur1D(rowTmp.data(), rowPtr, M, blurStep);
    }
  }

  if (M == W && K == N) {
    out.px.swap(skyBuf.px);
    return;
  }

  // 5. Fast bilinear upscale skyBuf (M x K) -> out (W x N) with precomputed X LUT
  const float scale = float(M) / W;
  vector<int> ix(W);
  vector<float> fx(W);
  const float maxX = M - 1.0001f;
  const float maxY = K - 1.0001f;
  for (int i = 0; i < W; i++) {
    float xx = clamp((i + 0.5f) * scale - 0.5f, 0.f, maxX);
    ix[i] = int(xx);
    fx[i] = xx - ix[i];
  }
  for (int j = 0; j < N; j++) {
    float yy = clamp((j + 0.5f) * scale - 0.5f, 0.f, maxY);
    int iy = int(yy);
    float fy = yy - iy;
    const V *r0 = &skyBuf.at(0, iy);
    const V *r1 = &skyBuf.at(0, iy + 1);
    V *dst = &out.at(0, j);
    for (int i = 0; i < W; i++) {
      int k = ix[i];
      float f = fx[i];
      V top = r0[k] + (r0[k + 1] - r0[k]) * f;
      V bot = r1[k] + (r1[k + 1] - r1[k]) * f;
      dst[i] = top + (bot - top) * fy;
    }
  }
}

void Film::bubbles(float u) {
  using namespace landscape_detail;
  const V rimTint =
      blendMode({255, 186, 244}, {214, 144, 255}, {184, 255, 244}, dark, cool);
  const V causticTint =
      blendMode({255, 208, 248}, {202, 138, 255}, {206, 255, 246}, dark, cool);

  vector<V> patch;
  vector<float> mask;

  for (int m = 0; m < kDropletCount; m++) {
    float side = (m % 2) ? 1.f : -1.f;
    float x = 0.5f + side * (0.24f + 0.22f * hash1(m + 5)) +
              0.079f * sinf(m + u * 1.83f);
    float y = fmodf(2.f + hash1(32 + m) * 2.05f - 0.1f * u, 2.05f) - 0.09f;
    float r = 0.011f + hash1(m + 6) * 0.024f;

    float cx = x * W;
    float cy = y * W;
    float R = r * W;
    if (R < 1.f)
      continue;

    int x0 = max(0, int(floorf(cx - R - 1.5f)));
    int x1 = min(W, int(ceilf(cx + R + 1.5f)));
    int y0 = max(0, int(floorf(cy - R - 1.5f)));
    int y1 = min(N, int(ceilf(cy + R + 1.5f)));
    if (x0 >= x1 || y0 >= y1)
      continue;

    int pw = x1 - x0;
    int ph = y1 - y0;
    patch.resize(pw * ph);
    mask.assign(pw * ph, 0.f);

    const float invR = 1.f / R;
    const float aaW = 1.25f * invR;
    const float maxDist = 1.f + aaW;
    const float maxDist2 = maxDist * maxDist;
    const float depthAlpha = 0.78f + 0.16f * sat((r - 0.011f) / 0.024f);

    for (int py = y0; py < y1; py++) {
      float b = (py + 0.5f - cy) * invR;
      float b2 = b * b;
      int rowOff = (py - y0) * pw;
      for (int px_i = x0; px_i < x1; px_i++) {
        float a = (px_i + 0.5f - cx) * invR;
        float k = a * a + b2;
        if (k >= maxDist2)
          continue;

        float dist = sqrtf(k);
        float edgeAA = S(maxDist, 1.f - aaW, dist);
        if (edgeAA <= 0.f)
          continue;

        float z = sqrtf(max(0.f, 1.f - min(k, 1.f)));
        float f1 = 1.f - z;
        float fres = f1 * f1 * f1;

        // Convex lens refraction with subtle chromatic dispersion near the limb
        float refractMag = R * (1.76f * z + 0.30f * f1);
        float rx = cx - a * refractMag;
        float ry = cy - b * refractMag;
        float disp = R * 0.075f * f1;
        V refr = out.get(rx, ry);
        if (disp > 0.25f) {
          refr.x = out.get(rx - a * disp, ry - b * disp).x;
          refr.z = out.get(rx + a * disp, ry + b * disp).z;
        }

        // Subtle dark internal-refraction band inside the glass limb
        float tir = 1.f - 0.24f * G((z - 0.23f) * 6.5f);
        V c = refr * (tir * (0.91f + 0.14f * b));

        // Directional Fresnel rim (brighter along top-left & opposite caustic)
        float rimDir = 0.45f + 0.55f * fabsf(0.58f * a + 0.81f * b);
        c = mix(c, rimTint * 0.90f + wh * 0.14f,
                fres * rimDir * (0.62f - 0.12f * dark));

        // Crisp dual specular glints (upper-left) + internal focused caustic
        float spec1 = G((a + 0.34f) * 10.f) * G((b + 0.44f) * 10.f);
        float spec2 = G((dist - 0.74f) * 10.f) * sat(-0.72f * a - 0.69f * b);
        float causticTerm = sat(0.54f * a + 0.84f * b);
        float caustic = G((dist - 0.64f) * 6.f) * causticTerm * causticTerm;
        float upperRim = fres * sat(-0.48f * a - 0.84f * b);

        c += wh * (0.96f * spec1 + 0.30f * spec2) +
             causticTint * (0.36f * caustic + 0.24f * upperRim);

        int idx = rowOff + (px_i - x0);
        patch[idx] = c;
        mask[idx] = edgeAA * (depthAlpha + (1.f - depthAlpha) * fres * 0.65f);
      }
    }

    for (int py = y0; py < y1; py++) {
      int rowOff = (py - y0) * pw;
      V *dstRow = &out.at(x0, py);
      for (int dx = 0; dx < pw; dx++) {
        float a = mask[rowOff + dx];
        if (a > 0.f)
          dstRow[dx] = mix(dstRow[dx], patch[rowOff + dx], a);
      }
    }
  }
}
