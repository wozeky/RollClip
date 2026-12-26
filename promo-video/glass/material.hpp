// Studio strip lights and two broad softboxes, sampled with the reflected view
// ray.
inline V studio(V n, V eye, float spin) {
  V r = eye - n * (2 * dot(eye, n));
  float u = r.x + .33f * r.y + .28f * r.z + spin, v = r.y - .17f * r.x;
  float soft = .8f * G((v + .56f) * 5) + .64f * G((u - .78f) * 6) +
               .4f * G((v - .81f) * 5);
  float strip = 1.34f * G((u + .62f) * 31) + 1.02f * G((v - .53f) * 38) +
                1.5f * G((v + .84f) * 36);
  return V{12, 8, 28} + V{251, 236, 255} * soft + wh * strip +
         V{167, 226, 255} * (.43f * G((u + .27f) * 13));
}
inline V refractAt(const Img &src, float i, float j, float dx, float dy) {
  float x = i + dx, y = j + dy;
  V c = src.get(x, y);
  if (abs(dx) + abs(dy) > 3) {
    c.x = src.get(x + dx * .042f, y + dy * .042f).x;
    c.z = src.get(x - dx * .042f, y - dy * .042f).z;
  }
  return c;
}
void Film::plate(string name, Panel p, float rad, float bev, float alpha,
                 float glass, float anim, float defocus) {
  if (alpha < .003f || p.w < .003f)
    return;
  auto &tx = db.at(name);
  bool logo = name == "icon", key = name == "dock", text = rad <= 0;
  bool mixer = name == "mixer";
  bool play = name == "race", ed = name == "editor", lib = name == "library",
       ctrl = name == "trim";
  float w = p.w, h = w * (play ? .535f : tx.ratio());
  p.h = h;
  if (name == "tile")
    h = w;
  float f = p.f;
  rad = min(rad, min(w, h) * .5f);
  bev = min(bev, rad * .62f);
  int l = W, r = 0, up = N, dn = 0;
  for (float a : {-.5f, .5f})
    for (float b : {-.5f, .5f}) {
      V q = p.proj(w * a, h * b);
      int i = (q.x + .5f) * W, j = q.y * W;
      l = min(l, i - 3);
      up = min(up, j - 3);
      r = max(r, i + 4);
      dn = max(dn, j + 4);
    }
  l = max(0, l);
  up = max(0, up);
  r = min(r, W);
  dn = min(dn, N);
  if (r <= l || dn <= up)
    return;
  if (!text) {
    int m = ceil(W * (.025f + 4.5f * bev));
    int x1 = max(0, l - m), x2 = min(W, r + m);
    for (int j = max(0, up - m); j < min(N, dn + m); j++)
      memcpy(&base.at(x1, j), &out.at(x1, j), (x2 - x1) * sizeof(V));
  }
  for (int j = up; j < dn; j++) {
    float y = (j + .5f) * px - p.y;
    for (int i = l; i < r; i++) {
      float x = (i + .5f) * px - .5f - p.x;
      float k = f / (p.n.x * x + p.n.y * y + f * p.n.z);
      float X = k * (p.b.y * x - p.b.x * y), Y = k * (p.a.x * y - p.a.y * x);
      float u = X / w + .5f, v = Y / h + .5f;
      if (u < 0 || v < 0 || u > 1 || v > 1)
        continue;
      auto &dst = out.at(i, j);
      float a = 1, xx = u * (tx.w - 1), yy = v * (tx.h - 1);
      if (text) {
        V paint = tx.get(xx, yy, &a);
        float shadow;
        tx.get(xx - 1, yy - 7, &shadow);
        dst = mix(dst, ink, shadow * .43f * alpha);
        dst = mix(dst, name == "cap" ? paint : V{255, 252, 247}, a * alpha);
        continue;
      }
      float d = rd(X, Y, w * .5f, h * .5f, rad);
      if (d < 0)
        continue;
      float edge = sat(1 - d / bev), aa = sat(d * W + .17f);
      V normal = p.n, env{};
      float offsX = -p.n.x * .02f, offsY = -p.n.y * .02f;
      if (edge > 0) {
        float m = max(0.f, abs(X) - .5f * w + rad),
              n = max(0.f, abs(Y) - .5f * h + rad);
        V tangent = unit(p.a * copysignf(m, X) + p.b * copysignf(n, Y));
        float s = sqrtf(max(0.f, 1 - edge * edge));
        normal = p.n * s - tangent * edge;
        env = studio(normal, unit({x, y, f}), sin(t * 2) * .22f);
        float shift = bev * (edge * (2.88f - 5.7f * s));
        offsX += tangent.x * shift;
        offsY += tangent.y * shift;
      }
      V bg = refractAt(base, i, j, offsX * W, offsY * W);
      float sw =
          u - .33f * v + 1.25f * p.n.x + .46f * p.n.y + .29f * sin(t * 3.1f);
      V sheen = wh * (.088f * G((sw - .28f) * 5) + .04f * G((sw + .1f) * 17) +
                      .063f * sq(1 - v));
      V col;
      if (logo || name == "tile") {
        col = bg * V{.64f, .66f, .81f} + sheen + V{12, 8, 26};
        col += wh * (.115f * G((sw - .63f) * 5.5f) +
                     .18f * G((d / bev - 1.01f) * 3));
        if (logo) {
          float size = .797f * (.83f + .17f * anim);
          V icon = tx.get((.5f + (u - .5f) / size) * (tx.w - 1),
                          (.5f + (v - .5f) / size) * (tx.h - 1), &a);
          col = mix(col, icon + sheen * .77f + wh * (.18f * G((sw - .32f) * 9)),
                    a * ss(2.f * anim - u));
        }
      } else {
        V sample = play ? race.get(u * (race.w - 1), v * (race.h - 1))
                        : tx.get(xx, yy);
        if (ed && rd(xx - 430, yy - 249, 413, 204, 17) > 0)
          sample = race.get((xx - 17) * race.w / 826, (yy - 45) * race.h / 409);
        if (lib && yy > 191 && yy < 428) {
          for (int q = 0; q < 2; q++) {
            float dx = xx - 35 - q * 462;
            if (dx >= 0 && dx < 449 &&
                rd(dx - 224.5f, yy - 340, 224, 148, 15) > 0 &&
                !(dx > 385 && yy > 396 &&
                  rd(dx - 417, yy - 408, 23, 10, 9) > 0)) {
              sample = race.get((q ? 1 - dx / 450 : dx / 450) * race.w,
                                (yy - 192) * race.h / 236);
              if (q)
                swap(sample.x, sample.z);
            }
          }
        }
        if (lib && yy > 456 && yy < 477 &&
            ((xx > 48 && xx < 171) || (xx > 510 && xx < 638)))
          sample = tx.get(xx, 479);
        if (ctrl || ed) {
          float z = yy - (ed ? 464 : 0), e = xx - (ed ? 16 : 0);
          if (z > 10 && z < 48 && e >= 18 && e < 635) {
            float q = e - 18 - 615 * anim;
            if (q < 0)
              sample += V{18, 62, 78};
            if (abs(q) < 2)
              sample = wh;
          }
        }
        if (mixer && xx > 276 && xx < 776) {
          // The game channel pulses while the muted mic stays at the floor.
          int bar = int((xx - 276) / 20);
          float h = 30 + 16 * sin(16 * t + bar * .54f) +
                    12 * cos(8 * t - bar * 1.17f);
          float dx = xx - (286 + 20 * bar);
          if (rd(dx, yy - 94, 6, h, 6) > 0)
            sample = mix(V{101, 245, 246}, V{201, 131, 255}, bar / 24.f);
          if (rd(dx, yy - 260, 6, 6, 6) > 0)
            sample = V{152, 144, 187};
        }
        if (key) {
          float dist = hypotf((xx - 123.5f) * .99f, yy - 49);
          if (dist < 40)
            sample = mix(sample, sample * V{.29f, 1.15f, .94f}, anim);
        }
        float grey = max(sample.x, max(sample.y, sample.z));
        float opacity = glass * (1 - S(28, 112, grey));
        if (!play && !(ed && yy < 453 && yy > 46) &&
            !(lib && yy < 426 && yy > 192)) {
          sample += wh * (.18f * S(45, 144, grey) * (1 - S(190, 245, grey)));
          if (key && hypotf(xx - 123.5f, yy - 49) < 40)
            opacity = 0;
        }
        if (play || (ed && yy < 453 && yy > 46) ||
            (lib && yy < 426 && yy > 192))
          opacity = 0;
        col = mix(sample, bg, opacity) + sheen * (play ? .3f : .84f);
      }
      if (edge > 0) {
        float F = .14f + .61f * edge * edge;
        col = mix(col, bg, .87f * ss(edge * 4));
        col =
            mix(col, env, F) + V{160, 184, 244} * (.28f * G((edge - .23f) * 6));
        col +=
            wh * (.68f * G((edge - .88f) * 10) + .28f * G((edge - .09f) * 9));
      }
      dst = mix(dst, col, alpha * aa);
    }
  }
  if (defocus > 0) {
    int R = round(defocus * W);
    if (R <= 0)
      return;
    for (int j = up; j < dn; j++)
      for (int i = l; i < r; i++) {
        V c{};
        for (int q = -R; q <= R; q++)
          c += out.at(clamp(i + q, 0, W - 1), j);
        base.at(i, j) = c / (2 * R + 1);
      }
    for (int j = up; j < dn; j++)
      for (int i = l; i < r; i++) {
        V c{};
        for (int q = -R; q <= R; q++)
          c += base.at(i, clamp(j + q, up, dn - 1));
        out.at(i, j) = c / (2 * R + 1);
      }
  }
}
// Ray cast a rounded extrusion using the glyph's Euclidean distance field.
void Film::chrome(string name, Panel p, float thick, float alpha) {
  if (p.w < .01f || alpha <= 0)
    return;
  auto &T = db.at(name);
  auto &D = T.sdf;
  float scale = T.w / p.w, dep = thick * scale, bevel = min(dep * .46f, 29.f),
        f = p.f;
  base.px = out.px;
  for (int j = 0; j < N; j++)
    for (int i = 0; i < W; i++) {
      float x = (i + .5f) * px - .5f - p.x, y = (j + .5f) * px - p.y;
      V ray{x, y, f};
      float den = dot(ray, p.n);
      if (den < .27f)
        continue;
      float u = (p.b.y * x - p.b.x * y) * f / den * scale + D.w * .5f,
            v = (p.a.x * y - p.a.y * x) * f / den * scale + D.h * .5f;
      float du = dot(ray, p.a) / den, dv = dot(ray, p.b) / den;
      u -= du * dep * .5f;
      v -= dv * dep * .5f;
      if (u < -150 || u > D.w + 150 || v < -150 || v > D.h + 150)
        continue;
      float z = 0, d = D.get(u, v), speed = 1 / sqrtf(1 + du * du + dv * dv);
      if (d < -dep / speed - 2)
        continue;
      float step = 0, dx = 0, dz = 0;
      for (int k = 0; k < 22; k++) {
        dx = max(0.f, bevel - d);
        dz = max(0.f, bevel - min(z, dep - z));
        step = sqrtf(dx * dx + dz * dz) - bevel;
        if (step < .25f)
          break;
        float q = step * speed;
        z += q;
        if (z > dep)
          break;
        u += q * du;
        v += q * dv;
        d = D.get(u, v);
      }
      if (z > dep || step > 1.4f)
        continue;
      V normal = p.n;
      if (dx > .001f) {
        float ax = D.get(u + 1, v) - D.get(u - 1, v),
              ay = D.get(u, v + 1) - D.get(u, v - 1);
        normal = unit(unit(p.a * ax + p.b * ay) * dx +
                      p.n * (z > dep / 2 ? -dz : dz));
      }
      V eye = unit(ray);
      float fres = 1 - abs(dot(normal, eye));
      V refl = studio(normal, eye, .33f * sin(t * 2.3f));
      float wall = sat(dx / bevel), length = thick * (1 - wall * .26f);
      V through =
          refractAt(base, i, j, (normal.x * 2.2f - .45f * x) * W * length,
                    (normal.y * 2.2f - .5f * y) * W * length);
      float line =
          G((D.get(u + du * (dep - z), v + dv * (dep - z)) - 4) * .32f);
      float stripe = G((x - .35f * y + p.n.x + .3f * sin(t * 2)) * 7);
      V face = through * V{.87f, .84f, .92f} + V{7, 4, 8} +
               wh * (.13f * stripe + .48f * line);
      if (name == "seconds") {
        face = mix(V{232, 255, 255}, V{79, 225, 237},
                   sat(2.6f * y + .4f + .4f * x));
        face += wh * (.32f * stripe + .05f * normal.x);
      }
      float highlight = G((normal.x + .56f * normal.y - .69f) * 3.1f);
      V side = refl * (.72f + fres * .47f) + through * .18f +
               wh * (.34f * G((wall - .8f) * 9) + .38f * highlight + .06f);
      side = side * (.81f + .23f * cos(z * .126f + 5.f * t));
      if (name == "one") {
        float L = max(side.x, max(side.y, side.z));
        if (L > 193)
          side = side * ((193 + 69 * (1 - 1 / (1 + .014f * (L - 193)))) / L);
      }
      if (name == "seconds")
        side = side * V{.32f, .57f, .68f};
      V col = mix(face, side, sat(.03f + wall * 1.35f + sq(fres) * .8f));
      col += wh * (.53f * G((d - 1.5f) * .19f) + .23f * G((d - bevel) * .35f));
      out.at(i, j) = mix(out.at(i, j), col, alpha * sat(1.57f - step));
    }
}
