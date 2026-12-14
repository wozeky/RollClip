// Original arcade driving sequence. Painter's algorithm in track coordinates.
struct Track {
  int w, h;
  float k, t;
  Img img;
  Track(int W, float T) : w(W), h(W / 2), k(W / 960.f), t(T), img(w, h) {}
  void poly(vector<V> v, V color) {
    int a = h, b = 0;
    for (auto &p : v) {
      p = p * k;
      a = min(a, (int)p.y);
      b = max(b, (int)p.y);
    }
    for (int j = max(0, a); j <= min(h - 1, b); j++) {
      float l = w, r = 0;
      for (int i = 0; i < (int)v.size(); i++) {
        auto p = v[i], q = v[(i + 1) % v.size()];
        if ((p.y <= j) == (q.y <= j))
          continue;
        float x = p.x + (q.x - p.x) * (j - p.y) / (q.y - p.y);
        l = min(l, x);
        r = max(r, x);
      }
      for (int i = max(0, (int)ceilf(l)); i <= min(w - 1, (int)r); i++)
        img.at(i, j) = color;
    }
  }
  void rect(float x, float y, float w, float h, V c) {
    poly({{x, y}, {x + w, y}, {x + w, y + h}, {x, y + h}}, c);
  }
  void glow(float x, float y, float w, float h, V c) {
    for (int j = max(0, int(k * (y - 2 * h)));
         j < min(this->h, int(k * (y + 2 * h))); j++)
      for (int i = max(0, int(k * (x - 2 * w)));
           i < min(this->w, int(k * (x + 2 * w))); i++)
        img.at(i, j) += c * (G((i / k - x) / w) * G((j / k - y) / h));
  }
  float center(float z) {
    return .00099f * z * z * (sin(2.7f * t + .012f * z) + .65f);
  }
  V project(float x, float y, float z) {
    return {480 + 560 * (x + center(z)) / z, 190 + 560 * (2.15f - y) / z};
  }
  void car(float x, float z, float yaw, float sc, V c) {
    auto proj = [&](float a, float b, float d) {
      return project(x + sc * (a * cos(yaw) + d * sin(yaw)), b * sc,
                     z + sc * (d * cos(yaw) - a * sin(yaw)));
    };
    auto face = [&](vector<V> p, V color) {
      for (auto &v : p)
        v = proj(v.x, v.y, v.z);
      poly(p, color);
    };
    V coal{16, 9, 32}, glass{55, 33, 63};
    face({{-1.3, 0, -.34}, {1.3, 0, -.34}, {1.4, 0, 3}, {-1.4, 0, 3}}, coal);
    for (int s : {-1, 1}) {
      float a = s * .78f, b = s * .996f;
      face({{a, 0, 0}, {b, 0, 0}, {b, .54, 0}, {a, .54, 0}}, coal);
      face({{a, .78, 1.6},
            {s * 1.09f, .83, 1.6},
            {s * 1.09f, .94, 1.6},
            {a, .94, 1.6}},
           coal);
    }
    face({{-.98, .43, 0}, {.98, .43, 0}, {.93, .84, 2.8}, {-.93, .84, 2.8}},
         c * .64f);
    face({{-.91, .77, .51},
          {-.6, 1.23, 1.58},
          {.6, 1.23, 1.58},
          {.91, .77, .51}},
         c);
    face({{-.82, .8, .6}, {-.55, 1.19, 1.55}, {.55, 1.19, 1.55}, {.82, .8, .6}},
         glass);
    face({{-.77, .84, .7},
          {-.54, 1.15, 1.47},
          {.54, 1.15, 1.47},
          {.72, .91, .87}},
         V{94, 53, 79});
    face({{-.63, 1.21, 1.55},
          {.63, 1.21, 1.55},
          {.56, 1.23, 2.27},
          {-.56, 1.23, 2.27}},
         peach);
    face({{-1.04, .68, 0}, {1.04, .68, 0}, {.9, .81, .64}, {-.9, .81, .64}},
         mix(c, peach, .49f));
    face({{-.94, .15, 0}, {.94, .15, 0}, {1.04, .68, 0}, {-1.04, .68, 0}},
         c * .84f);
    face({{-.94, .12, -.01},
          {.94, .12, -.01},
          {.68, .34, -.01},
          {-.68, .34, -.01}},
         coal);
    face({{-1.03, .45, 0}, {1.03, .45, 0}, {1.01, .645, 0}, {-1.01, .645, 0}},
         coal);
    for (float a : {-1.f, 1.f}) {
      face({{a * .94f, .505, 0},
            {a * .32f, .505, 0},
            {a * .24f, .599, 0},
            {a * .95f, .599, 0}},
           V{255, 36, 40});
      face({{a * .94f, .557, 0},
            {a * .34f, .557, 0},
            {a * .32f, .58, 0},
            {a * .95f, .58, 0}},
           wh);
      V v = proj(.72f * a, .54, 0);
      glow(v.x, v.y, 210 * sc / z, 40 * sc / z, {144, 11, 5});
      face({{a * .48f, .63, 0},
            {a * .52f, .63, 0},
            {a * .52f, .85, 0},
            {a * .48f, .85, 0}},
           coal);
    }
    face({{-1.06, .814, .1},
          {1.06, .814, .1},
          {1.06, .871, .1},
          {-1.06, .871, .1}},
         coal);
    face({{-.18, .29, -.01},
          {.18, .29, -.01},
          {.18, .41, -.01},
          {-.18, .41, -.01}},
         peach * .8f);
  }
  Img draw() {
    for (int j = 0; j < h; j++) {
      V c = mix(V{96, 65, 156}, V{255, 139, 112}, ss(j / (190 * k)));
      for (int i = 0; i < w; i++) {
        float d = sq(i / k - 648 + 24 * sin(t * 2)) + sq(j / k - 132);
        img.at(i, j) =
            d < 4100 ? V{255, 250, 163} : c + V{93, 60, 22} * G(d / 21000);
      }
    }
    for (int m = 0; m < 3; m++)
      for (int i = 0; i < 97; i++) {
        auto a = [&](float x) {
          return V{x, 150.f + 20 * m -
                          41 * abs(sin(x * .012f + m * 42 + t * .5f)) -
                          22 * hash1(i + 7 * m)};
        };
        V p = a(i * 10);
        V q = a((i + 1) * 10);
        q.y += 7;
        poly({p, q, {q.x, 202}, {p.x, 202}},
             mix(V{190, 86, 112}, V{61, 41, 90}, m * .44f));
      }
    rect(0, 190, 960, 290, {48, 25, 58});
    float advance = 47 * t;
    for (int i = 295; i >= 3; i--) {
      float z = i + 1 - fmod(advance, 1.f);
      int id = i + (int)advance;
      auto strip = [&](float a, float b, V col) {
        poly({project(a, 0, z + 1), project(b, 0, z + 1), project(b, 0, z),
              project(a, 0, z)},
             col);
      };
      float fog = S(10, 180, z);
      strip(-6, 6, mix(V{49, 40, 66}, V{210, 106, 116}, fog));
      strip(-.72, .46, V{61, 47, 72} + V{123, 66, 50} * fog);
      for (float s : {-1.f, 1.f}) {
        strip(5.7f * s, 6.22f * s, (id % 6 < 3 ? V{247, 60, 56} : peach));
        strip(5.47f * s, 5.57f * s, peach);
        if (id % 9 < 4)
          strip(1.87f * s, 2 * s, wh * .9f);
        V a = project(s * 6.6f, 0, z), b = project(s * 6.6f, 0, z + 1);
        poly({a, b, project(s * 6.6f, .85f, z + 1), project(s * 6.6f, .85f, z)},
             V{28, 21, 45} + V{90, 40, 60} * fog);
        if (id % 5 == 0) {
          V v = project(6.59f * s, .93, z);
          rect(v.x - 38 / z, v.y, 76 / z, 190 / z, {255, 198, 112});
        }
        if (id % 10 == 0) {
          float X = s * (9 + hash1(id) * 8), Y = 5 + 6 * hash1(id + 1);
          for (int q = 0; q < 3; q++) {
            float y = Y * (.08f + .24f * q);
            poly({project(X - 2.5f + .49f * q, y, z),
                  project(X + 2.5f - .49f * q, y, z),
                  project(X, y + Y * .47f, z)},
                 V{30, 17, 51} + V{90, 40, 54} * fog);
          }
        }
        if (id % 58 == 2) {
          auto beam = [&](float a, float b, float c, float d, V col) {
            poly({project(a, b, z), project(c, b, z), project(c, d, z),
                  project(a, d, z)},
                 col);
          };
          beam(6.3f * s, 0, 6.8f * s, 6, ink);
          beam(6.33f * s, .2, 6.43f * s, 6, peach);
          beam(-6.8, 5, 6.8, 6, ink);
          beam(-6.7, 5, 6.7, 5.1, V{255, 94, 30});
          for (int h = -5; h < 6; h++)
            beam(h - .21, 5.47, h + .21, 5.65, wh);
        }
      }
    }
    car(-3.25f, 12 + 6 * sin(t * 1.9f), .03f, 1, {31, 195, 222});
    car(2.4f, 23 + 13 * cos(t * 2.3f), -.05f, 1, peach);
    car(.51f * sin(2.6f * t), 5.45f + .16f * cos(t * 4), .115f * cos(2.6f * t),
        1, {255, 107, 16});
    return move(img);
  }
};
