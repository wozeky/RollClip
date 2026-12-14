#include <bits/stdc++.h>
#include <omp.h>
using namespace std;
using B = unsigned char;
const float H = 1920.f / 1080, PI = 3.14159265f;
inline float sq(float x) { return x * x; }
inline float sat(float x) { return min(1.f, max(0.f, x)); }
inline float ss(float x) {
  x = sat(x);
  return x * x * (3 - 2 * x);
}
inline float S(float a, float b, float x) { return ss((x - a) / (b - a)); }
inline float E(float x) {
  x = 1 - sat(x);
  return 1 - x * x * x * x;
}
inline float G(float x) {
  float a = sat(1 - x * x * .21f);
  return sq(sq(a));
}
inline float bump(float x) { return 1 / (1 + x * x); }
inline float ease(float a, float b, float t) { return E((t - a) / (b - a)); }
inline float pop(float x) { return E(x) + .057f * G((x - .57f) * 5); }
struct V {
  float x = 0, y = 0, z = 0;
  V operator+(V b) const { return {x + b.x, y + b.y, z + b.z}; }
  V operator-(V b) const { return {x - b.x, y - b.y, z - b.z}; }
  V operator*(float s) const { return {x * s, y * s, z * s}; }
  V operator*(V b) const { return {x * b.x, y * b.y, z * b.z}; }
  V operator/(float s) const { return *this * (1 / s); }
  V &operator+=(V b) { return *this = *this + b; }
};
const V wh{255, 255, 255}, peach{255, 214, 178}, ink{8, 4, 12};
inline float dot(V a, V b) { return a.x * b.x + a.y * b.y + a.z * b.z; }
inline V unit(V a) { return a / sqrtf(dot(a, a) + 1e-10f); }
template <class A> inline A mix(A a, A b, float t) { return a + (b - a) * t; }
template <class T> struct Map {
  int w = 0, h = 0;
  vector<T> px;
  Map() {}
  Map(int a, int b) : w(a), h(b), px(a * b) {}
  void load(string n) {
    ifstream f("cache/" + n, ios::binary);
    f.read((char *)&w, 4);
    f.read((char *)&h, 4);
    if (!f || w <= 0 || h <= 0 || w > 8192 || h > 8192)
      throw runtime_error("Run prepare.py: " + n);
    px.resize(w * h);
    f.read((char *)px.data(), px.size() * sizeof(T));
    if (!f)
      throw runtime_error("Truncated: " + n);
  }
  T &at(int i, int j) { return px[j * w + i]; }
  inline T get(float x, float y) const {
    x = clamp(x, 0.f, w - 1.001f);
    y = clamp(y, 0.f, h - 1.001f);
    int i = x, j = y;
    auto p = &px[j * w + i];
    return mix(mix(p[0], p[1], x - i), mix(p[w], p[w + 1], x - i), y - j);
  }
};
struct RGBA {
  B r, g, b, a;
};
struct Tex : Map<RGBA> {
  Map<float> sdf;
  inline V get(float x, float y, float *a = nullptr) const {
    x = clamp(x, 0.f, w - 1.001f);
    y = clamp(y, 0.f, h - 1.001f);
    int i = x, j = y;
    auto p = &px[j * w + i];
    x -= i;
    y -= j;
    auto col = [](RGBA c) { return V{float(c.r), float(c.g), float(c.b)}; };
    if (a)
      *a = mix(mix(float(p[0].a), float(p[1].a), x),
               mix(float(p[w].a), float(p[w + 1].a), x), y) /
           255;
    return mix(mix(col(*p), col(p[1]), x), mix(col(p[w]), col(p[w + 1]), x), y);
  }
  float ratio() const { return h / float(w); }
};
map<string, Tex> db;
using Img = Map<V>;
struct Rot {
  V a, b, n;
  Rot(float yaw, float pitch, float roll) {
    float s = sin(yaw), c = cos(yaw), u = sin(pitch), v = cos(pitch),
          p = sin(roll), q = cos(roll);
    a = {c * q, c * p, -s};
    b = {s * u * q - v * p, s * u * p + v * q, c * u};
    n = {s * v * q + u * p, s * v * p - u * q, c * v};
  }
};
struct Panel : Rot {
  float x, y, w, h, f;
  Panel(float X, float Y, float W, float A = 0, float B = 0, float C = 0,
        float F = 1.55f)
      : Rot(A, B, C), x(X), y(Y), w(W), h(0), f(F) {}
  // camera looks down z, lens shift around object pivot
  V proj(float X, float Y, float Z = 0) const {
    V v = a * X + b * Y + n * Z;
    float k = f / (f + v.z);
    return {x + v.x * k, y + v.y * k, v.z};
  }
};
float hash1(int a) {
  unsigned u = a * 2654435761u;
  u ^= u >> 16;
  u *= 2246822519u;
  return (u >> 8) / 16777216.f;
}
inline float rd(float u, float v, float w, float h, float r) {
  float a = abs(u) - w + r, b = abs(v) - h + r;
  return r - (min(max(a, b), 0.f) + sqrtf(sq(max(a, 0.f)) + sq(max(b, 0.f))));
}
#include "track.hpp"
struct Film {
  int W, N;
  float t, px;
  Img out, base, race;
  float cool = 0, dark = 0;
  Film(int w, float T)
      : W(w), N(round(w * H)), t(T), px(1.f / w), out(w, N), base(w, N) {}
  void world(float X, float Y, float sunX, float sunY, float zoom, float phase,
             float night = 0, float blue = 0);
  void plate(string name, Panel P, float rad = .05f, float bev = .013f,
             float alpha = 1, float glass = .4f, float anim = 0,
             float defocus = 0);
  void type(string name, Panel p, float a = 1) { plate(name, p, 0, 0, a, 0); }
  void chrome(string name, Panel p, float thick = .07f, float alpha = 1);
  void bubbles(float u);
  void sequence();
  void shot(B *buf);
};
#include "landscape.hpp"
#include "material.hpp"
#include "sequence.hpp"
void Film::shot(B *buf) {
  sequence();
  unsigned seed = 1009 + int(t * 60);
  for (int j = 0; j < N; j++)
    for (int i = 0; i < W; i++) {
      auto color = out.at(i, j);
      float g = (hash1(seed++) - .5f) * 5.1f;
      auto convert = [&](float a) { return B(clamp(a + g + .5f, 0.f, 255.f)); };
      *buf++ = convert(color.x);
      *buf++ = convert(color.y);
      *buf++ = convert(color.z);
    }
}
int main(int argc, char **argv) {
  for (auto &q : filesystem::directory_iterator("cache")) {
    string s = q.path().filename();
    if (s.find('.') == string::npos)
      db[s].load(s);
  }
  for (auto n : {"one", "seconds"})
    db[n].sdf.load(string(n) + ".sdf");
  db["tile"];
  db["race"];
  if (argc != 6)
    return 2;
  int W = atoi(argv[1]), lo = atoi(argv[2]), hi = atoi(argv[3]),
      step = atoi(argv[4]);
  if (W < 90 || W > 1080 || W % 9 || lo < 0 || hi > 1320 || step <= 0 ||
      hi <= lo || atoi(argv[5]) < 1 || atoi(argv[5]) > 8)
    return 2;
  long bytes = W * long(round(W * H)) * 3;
  int samples = atoi(argv[5]);
  int batch = min(9, omp_get_max_threads());
  vector<B> pixels(bytes * batch);
  double start = omp_get_wtime();
  for (int n = lo; n < hi; n += step * batch) {
    int end = min(batch, (hi - n + step - 1) / step);
#pragma omp parallel for schedule(dynamic) num_threads(batch)
    for (int b = 0; b < end; b++) {
      B *dst = pixels.data() + bytes * b;
      int frame = n + b * step;
      if (samples == 1) {
        Film(W, frame / 60.f).shot(dst);
        continue;
      }
      // Forward shutter, bounded so it cannot bleed over an editorial cut.
      vector<unsigned short> accum(bytes, 0);
      int count = samples;
      if ((frame >= 246 && frame < 410) || (frame >= 1116 && frame < 1214) ||
          frame < 166)
        count++;
      for (int s = 0; s < count; s++) {
        float dt = .59f * ((s + .5f) / count);
        Film(W, (frame + dt) / 60.f).shot(dst);
        for (long j = 0; j < bytes; j++)
          accum[j] += dst[j];
      }
      float divisor = 1.f / count;
      for (long j = 0; j < bytes; j++)
        dst[j] = B(accum[j] * divisor + .5f);
    }
    fwrite(pixels.data(), bytes, end, stdout);
    if ((n - lo) % (step * batch * 5) == 0)
      fprintf(stderr, "%d/%d  %.2fs\n", n, hi, omp_get_wtime() - start);
  }
}
