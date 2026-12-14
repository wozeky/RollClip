// Backlit parallel ridges. A strip at each depth projects to an arch in screen
// space. The front face has a circular shoulder whose normal changes towards
// the valley.
void Film::world(float X, float Y, float sunX, float sunY, float zoom,
                 float phase, float night, float blue) {
  dark = night;
  cool = blue;
  int M = min(W, 648), K = round(M * H);
  Img sky(M, K);
  float r = .291f * min(1.6f, zoom);
  auto palette = [&](V a, V b, V c) { return mix(mix(a, b, night), c, blue); };
  V s1 = palette({181, 66, 9}, {18, 0, 8}, {84, 153, 233}),
    s2 = palette({255, 181, 78}, {70, 23, 3}, {201, 244, 255});
  V disc = palette({255, 231, 187}, {136, 55, 7}, {242, 255, 255});
  for (int j = 0; j < K; j++) {
    float y = (j + .5f) / M;
    V v = mix(s1, s2, sat(.07f + .94f * (y - Y + .03f) / zoom));
    for (int i = 0; i < M; i++) {
      float x = (i + .5f) / M - .5f;
      float d = sq(y - sunY) + sq(x - sunX);
      sky.at(i, j) = mix(v + peach * ((.13f - .12f * night) * G(d * 1.8f)),
                         disc, S(1.01f, .99f, d / sq(r)));
    }
  }
  const V top[] = {{255, 176, 121}, {255, 149, 110}, {255, 129, 89},
                   {246, 99, 70},   {231, 74, 62},   {216, 54, 53},
                   {192, 41, 50},   {162, 33, 51},   {141, 28, 50},
                   {111, 16, 49},   {83, 9, 34},     {70, 7, 28}};
  const V bot[] = {{168, 48, 5}, {172, 42, 5}, {167, 30, 4}, {149, 15, 8},
                   {137, 7, 12}, {112, 3, 15}, {86, 0, 15},  {67, 0, 15},
                   {54, 0, 14},  {39, 0, 12},  {26, 0, 11},  {24, 0, 13}};
  for (int n = 0; n < 12; n++) {
    float depth = 2.75f - .135f * n, project = 2.4f / depth;
    float baseY = Y + zoom * (.358f + n * .17f);
    float phi = phase + 1.66f * n + t * (.31f + .033f * n);
    float freq = (4.75f + hash1(n + 10) * 2.19f) / project;
    float amp = .066f + .037f * hash1(n + 1);
    float spread = zoom * (.279f + .09f * hash1(n + 4));
    V lo = palette(bot[n], bot[n] * V{.42f, .27f, .34f},
                   V{8, 33, 106} * (1 - .08f * n));
    V hi = palette(top[n], top[n] * V{.46f, .29f, .28f},
                   mix(V{179, 224, 255}, V{11, 41, 157}, n * .098f));
    V rim = palette({255, 162, 133}, {227, 82, 61}, {168, 232, 255});
    for (int i = 0; i < M; i++) {
      float x = (i + .5f) / M - .5f;
      float a = (x / zoom + project * X) * freq + phi,
            b = .71f * phi + 1.56f * a + .75f * n;
      float y = baseY + zoom * (amp * sin(a) + .021f * cos(b) +
                                .052f * sin(.56f * a + 2 * n));
      float slope = freq * (amp * cos(a) - .0355f * sin(b) +
                            .0291f * cos(.56f * a + 2 * n));
      float surface = spread * (.86f + .23f * sin(.6f * b + 1.7f * n));
      float illum = .93f + (.14f * cos(a + .43f) + .12f * sin(1.45f * b)) +
                    .095f * (sunX - x) * slope;
      float glow = G((x - sunX) * 1.95f) * G((y - sunY) * 2);
      V low = lo * (.81f + .18f * illum + .11f * sin(b));
      V high = hi * (illum - .045f) + peach * ((.118f - .103f * night) * glow);
      V edge = rim * (.12f + .19f * night + .057f * cos(b));
      float blur = 1.05f / M + .005f * G(n * .45f) + .003f * max(0, n - 7);
      int j0 = max(0, int((y - blur) * M)),
          j1 = min(K, int((y + max(surface * 1.5f, .55f * zoom)) * M) + 1);
      for (int j = j0; j < j1; j++) {
        float q = (j + .5f) / M - y, l = sat(q / surface);
        float nz = sqrtf(max(0.f, l * (2 - l))), ny = 1 - l;
        float diff = sat(ny * .95f + .072f - .065f * nz + .085f * slope * nz);
        V c = mix(low, high, diff * diff * (2 - diff));
        c += rim * ((.076f + .022f * slope) * G((q / surface - .18f) * 3.8f) *
                    G((x - sunX) * 1.6f));
        c += edge * (bump(q / (.007f * zoom + blur)) + .33f * G(q * 21));
        sky.at(i, j) = mix(sky.at(i, j), c, S(-blur, blur, q));
      }
    }
  }
  for (int j = 0; j < N; j++)
    for (int i = 0; i < W; i++) {
      float k = float(M) / W;
      float xx = (i + .5f) * k - .5f, yy = (j + .5f) * k - .5f;
      float coc =
          1.3f + 3.61f * G((t - 5.12f) * 3) + 1.8f * G((t - 3.9f) * 1.2f);
      if (W > 500) {
        out.at(i, j) = (sky.get(xx - coc, yy) + sky.get(xx + coc, yy) +
                        sky.get(xx, yy - coc) + sky.get(xx, yy + coc) +
                        sky.get(xx, yy) * 2) /
                       6.f;
      } else
        out.at(i, j) = sky.get(xx, yy);
    }
}
void Film::bubbles(float u) {
  for (int m = 0; m < 8; m++) {
    float x = .5f + (m % 2 ? 1 : -1) * (.24f + .22f * hash1(m + 5)) +
              .079f * sin(m + u * 1.83f);
    float y = fmodf(2 + hash1(32 + m) * 2.05f - .1f * u, 2.05f) - .09f;
    float r = .010f + hash1(m + 6) * .024f;
    int L = ceil(W * r) + 1;
    Img tile(2 * L + 1, 2 * L + 1);
    for (int j = -L; j <= L; j++)
      for (int i = -L; i <= L; i++) {
        float a = i * px / r, b = j * px / r, k = a * a + b * b;
        if (k > 1)
          continue;
        float z = sqrtf(1 - k);
        V c = out.get((x - a * r * 2 * z) * W, (y - b * r * 2 * z) * W) *
              (.88f + .18f * b);
        c += wh *
             (.16f * G(z * 4) + .7f * G((a + .35f) * 7) * G((b + .69f) * 10) +
              .34f * G((z - .57f) * 7) * sat(.4f * a + b));
        tile.at(i + L, j + L) = c;
      }
    for (int j = -L; j <= L; j++)
      for (int i = -L; i <= L; i++) {
        int a = x * W + i, b = y * W + j;
        V c = tile.at(i + L, j + L);
        if (a >= 0 && a < W && b >= 0 && b < N && c.x > 0)
          out.at(a, b) = mix(out.at(a, b), c, .69f);
      }
  }
}
