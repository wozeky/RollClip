// Glass cut. 30 Hz editorial marks, evaluated at the full shutter sampling
// rate.
void Film::sequence() {
  const float frame = t * 30;
  const float sway = sin(t * 3.58f), drift = cos(t * 2.73f);
  auto game = [&](float u) { race = Track(clamp(W, 720, 1350), u).draw(); };
  auto dock = [&](float size, float key = 0.f, float y = 1.436f) {
    float x = sin(t * 3.07f);
    bool saveShot = frame >= 205 && frame < 265;
    plate(saveShot ? "dock" : "tools",
          {.044f * x, y + .019f * drift, size, .47f * x, .096f * drift,
           -.071f * x},
          saveShot ? .145f : .048f, .010f, 1, saveShot ? .235f : .48f, key);
  };
  auto signature = [&](float u, bool finish, float alpha = 1.f) {
    float fly = E(3.86f * u), yaw = .25f * sway + (1 - fly) * 1.2f;
    float size = (finish ? .522f : .613f) * (.19f + .81f * pop(u * 3.73f));
    float centre = .582f + .021f * drift;
    // The back plate, polished icon and glints arrive on separate ticks.
    float k = finish ? 1 : ease(2.916f, 3.21f, t);
    plate("icon",
          {-.165f * (1 - fly) + .018f * sway, centre + .115f * (1 - fly), size,
           yaw, -.25f + .33f * fly, -.37f * (1 - fly) + .068f * sway},
          .262f * size, .067f * size, alpha, 0, k);
    float b = pop((u - (finish ? .075f : .305f)) * 5);
    float c = pop((u - (finish ? .209f : .625f)) * 5);
    type(finish ? "release" : "brand",
         {0, 1.064f + .075f * (1 - b), (finish ? .748f : .592f) * b,
          .155f * drift, 0, -.017f * drift},
         alpha);
    type(finish ? "tag" : "line",
         {0, 1.245f + .051f * (1 - c), (finish ? .842f : .695f) * c,
          .06f * drift},
         alpha);
  };
  // Continue the incoming launcher across the loop seam at frame 660.
  if (frame < 24 || frame >= 653) {
    float u = (frame >= 653 ? frame - 660 : frame) / 24;
    float p = E(.63f * (u + .29f));
    float enter = S(-.29f, -.01f, u);
    world(mix(.015f, -.12f + .29f * u, enter), mix(.1f, -.245f, enter),
          mix(-.331f, .33f - .27f * u, enter), mix(.349f, .07f, enter),
          mix(1.055f, 1.8f, enter), mix(.99f, 2.01f, enter));
    if (frame >= 653)
      signature(1, true, 1 - S(0, .48f, enter));
    plate("launcher",
          {.19f - .11f * p + .09f * u,
           .87f + .77f * (1 - p) + 1.9f * (1 - enter), 1.94f - 1.02f * p,
           -.52f + .29f * u, .095f, .151f - .065f * u},
          .092f, .014f, 1, .54f);
  } else if (frame < 44) {
    float u = (frame - 24) / 20, p = E(.84f * u);
    world(.37f * u, -.54f, .387f, .021f, 1.77f, 1.19f);
    bubbles(t);
    chrome("seconds",
           {.42f * (1 - p), .717f + .042f * sway, 1.95f - 1.22f * p,
            .59f - .87f * u, -.12f, .092f - .16f * u},
           .078f);
    plate("length",
          {-.22f * (1 - p), 1.14f, .898f + .89f * (1 - p), .59f - .87f * u,
           -.2f, .092f - .16f * u},
          .081f, .011f, 1, .43f);
    dock(.91f);
  } else if (frame < 64) {
    float u = (frame - 44) / 20;
    world(.42f * u, .045f, -.35f, .28f, 1.32f, 3.1f);
    for (int i = 0; i < 3; i++) {
      float p = E(u * .92f + .19f - .09f * i);
      float side = i == 1 ? 1 : -1;
      plate(array<string, 3>{"replay", "hotkeytile", "mixer"}[i],
            {side * ((i < 2 ? .238f : 0.f) + .55f * (1 - p)),
             (i < 2 ? .525f : .888f) + .038f * drift,
             (i < 2 ? .444f : .925f) + .24f * (1 - p), .45f - .59f * u,
             .086f * side, -.134f + .12f * u},
            .055f, .009f, 1, .39f);
    }
    plate("trim", {.15f - .15f * u, 1.18f, .92f, .63f - .44f * u, .091f, -.04f},
          .044f, .009f, 1, .32f, u);
    dock(.85f);
  } else if (frame < 83) {
    float u = (frame - 64) / 19;
    world(.71f * u, -.13f, -.33f, .14f, 1.23f, -.48f);
    game(.26f + t);
    plate("editor",
          {.066f + .47f * u, .74f - .43f * u, 1.66f + .88f * u,
           -.15f + .74f * u, .185f, -.081f},
          .126f, .028f, 1, .36f, u);
  } else if (frame < 124) {
    float u = (frame - 83) / 41;
    world(.22f - .515f * u, -.083f + .15f * u, .53f - .29f * u, .46f - .08f * u,
          1.075f, 2.2f);
    bubbles(t);
    signature(u, false);
  } else if (frame < 165) {
    float u = (frame - 124) / 41, night = S(.072f, .224f, u),
          push = E((u - .46f) * 3.12f);
    world(.083f + .39f * u, -.12f * push, -.29f - .35f * u, .358f - .16f * push,
          1.18f + .45f * push, 3.6f, night);
    chrome("one",
           {.011f + .49f * push, .922f + .052f * push, .86f + 1.192f * push,
            -.62f + 1.17f * u, .19f - .31f * u, -.098f + .166f * u, 2.72f},
           .103f + .095f * push);
  } else if (frame < 185) {
    float u = (frame - 165) / 20;
    world(.4f - .53f * u, .14f, .39f, .36f, 1.08f, .48f, 1);
    float p = E(.83f * u);
    plate("hero",
          {.123f - .208f * p, .739f, 1.957f - 1.069f * p, .631f - .96f * u,
           .072f, .133f - .186f * u},
          .098f, .021f, 1, .32f);
    dock(.81f);
  } else if (frame < 205) {
    float u = (frame - 185) / 20;
    world(.2f * u, -.53f, .31f, .13f, 1.95f, 2.34f, 1 - S(.54f, .75f, u));
    float s = 1.41f + .58f * u + 3.6f * u * u * u;
    chrome("one",
           {-.276f * s, .86f, s, -.48f + .86f * u, .18f * sway, -.18f + .3f * u,
            4.87f},
           .127f + .128f * u);
  } else if (frame < 265) {
    float u = (frame - 205) / 60, fly = E(3.22f * u);
    float push = G((t - 7.785f) * 14), lit = ease(7.77f, 7.97f, t),
          saved = ease(8.1f, 8.34f, t);
    world(-.202f + .387f * u, .334f + .08f * drift, .4f - .17f * u,
          .779f + .081f * drift, 1.05f, .273f);
    bubbles(t);
    game(t - 6.4f);
    plate("race",
          {-.13f * (1 - fly), .428f + .033f * drift,
           1.83f - .936f * fly + .093f * saved, .68f - .99f * u, -.08f,
           .109f - .194f * u},
          .064f, .015f, 1, 0);
    if (t < 8.28f) {
      float h = pop((t - 6.93f) * 2.6f);
      type("cap",
           {-.03f * (1 - fly) + .49f * saved, .964f + .056f * push,
            .55f * h * (1 - .19f * push), -.4f + .74f * u, .068f,
            -.72f + .57f * u},
           1 - saved);
    }
    type("saved", {-.39f * (1 - saved), .937f, .731f * saved, .16f * sway, 0,
                   .032f * sway});
    type("last", {0, 1.122f, .368f * pop((t - 8.242f) * 4), .126f * sway});
    dock(.693f - .119f * push, lit, 1.432f);
  } else if (frame < 298) {
    float u = (frame - 265) / 33;
    float focus = .31f + 1.51f * S(.01f, 1.07f, u);
    world(-.19f + .23f * u, .02f, .517f - .16f * u, .694f, 1.17f, 1.631f);
    type("librarytitle", {0, .241f, .57f * pop(4 * u), .19f * sway});
    // Paint the nearest cover last to preserve occlusion on the turn.
    int centre = round(focus);
    for (int offset : {1, 2, 0}) {
      int i = (centre + offset) % 3;
      float x = i - focus;
      float w = .57f - .115f * min(1.f, abs(x));
      plate(array<string, 3>{"card0", "card1", "card2"}[i],
            {.457f * x, .822f + .057f * abs(x), w, -.63f * x, .054f,
             .037f * x + .038f * drift},
            .041f, .007f, 1, .02f);
    }
    dock(.85f);
  } else if (frame < 326) {
    float u = (frame - 265) / 61, p = ease(9.93f, 10.32f, t),
          pick = ease(10.46f, 10.944f, t);
    world(-.19f + .42f * u, .02f, .517f - .16f * u, .694f, 1.17f, 1.631f);
    game(2.36f);
    // Orbit around the card selected in the library.
    float y = .842f + .021f * sway;
    plate("library",
          {-.414f * (1 - p) + .576f * pick, y,
           1.99f - 1.083f * p + 1.289f * pick, -.64f + .88f * p - .49f * pick,
           -.06f, .112f - .197f * u},
          .062f, .013f, 1, .225f);
    type("librarytitle",
         {0, .209f, .57f * S(.81f, 1.f, p) * (1 - pick), .19f * sway});
    dock(.85f);
  } else if (frame < 366) {
    float u = (frame - 326) / 40, blue = S(11.48f, 11.545f, t);
    world(-.27f + .43f * u, .014f, -.45f + .26f * u, .44f, 1.11f, 2.04f, 0,
          blue);
    game(1.11f + u * 1.25f);
    float turn = -.512f + 1.03f * u;
    plate("editor",
          {0, .623f + .032f * sway, 1.29f - .383f * E(2 * u), turn,
           .082f * drift, -.081f + .16f * u},
          .058f, .013f, 1, .291f, u);
    type("cut",
         {0, 1.128f, .593f * pop((t - 10.969f) * 3.7f), turn, 0, .024f * sway});
    plate("trim", {0, 1.417f, .866f + .067f * drift, turn, .121f, .048f * sway},
          .033f, .008f, 1, .31f, u);
  } else if (frame < 446) {
    float u = (frame - 366) / 80, ang = .39f * cos(4.66f * t);
    world(.133f - .43f * u, .22f + .141f * sway, -.642f + .47f * u, .43f,
          1.031f, .1f, 1);
    bubbles(t);
    if (frame < 406) {
      float a = (frame - 366) / 40;
      plate("qualitytile",
            {0, .455f, .421f * pop(a * 3.1f), ang, .12f, -.051f * sway}, .042f,
            .008f, 1, .237f);
      type("fps",
           {-.496f * (1 - E(a * 2.35f)), .915f + .045f * drift,
            .893f - .127f * E(a * 3) + .102f * a, ang, 0, -.053f * sway});
    } else {
      float a = (frame - 406) / 40;
      type("hardware", {.47f * (1 - E(4 * a)), .651f, .774f * pop(4 * a), ang,
                        0, .032f * drift});
      type("coding", {-.47f * (1 - E(4 * a - .53f)), .862f,
                      .703f * pop(4 * a - .53f), ang, 0, .032f * drift});
      type("nvidia",
           {0, 1.094f, .577f * pop(4 * a - 1.26f), ang, 0, .032f * drift});
    }
    dock(.84f);
  } else if (frame < 487) {
    float u = (frame - 446) / 41;
    world(.06f + .4f * u, .055f, .35f - .236f * u, .426f, 1.23f, 1.1f);
    float twist = .59f - .943f * u;
    float p = E(2.4f * u);
    plate("mixer",
          {.35f * (1 - p), .485f + .035f * drift, 1.54f - .69f * p, twist,
           .065f, .083f - .144f * u},
          .062f, .011f, 1, .37f);
    type("game", {0, .873f, .63f * pop(u * 4), twist, 0, -.037f * sway});
    type("sound",
         {0, 1.059f, .812f * pop(u * 4 - .47f), twist, 0, -.037f * sway});
    dock(.82f);
  } else if (frame < 607) {
    float u = (frame - 487) / 120;
    float dark = S(17.165f, 17.235f, t) * (1 - S(17.51f, 17.58f, t));
    float ice = S(17.51f, 17.58f, t) * (1 - S(18.19f, 18.25f, t));
    world(-.44f + .591f * u, .138f, -.25f + .52f * u, .386f, 1.093f, 3.17f,
          dark, ice);
    game(t - 15.69f);
    if (frame < 547) {
      int cut = frame < 507 ? 0 : frame < 527 ? 1 : 2;
      float p = (frame - 487 - cut * 20) / 20;
      float turn = (cut == 1 ? -1 : 1) * (.54f - .87f * p);
      float w = cut == 1 ? .851f + .044f * drift : 1.174f - .303f * E(p);
      plate(array<string, 3>{"hero", "editor", "trim"}[cut],
            {0, cut == 1 ? .606f : .733f, w, turn, .07f, .073f * sway}, .043f,
            .01f, 1, .265f, p);
      type(array<string, 3>{"capture", "trimtitle", "sharetitle"}[cut],
           {0, 1.132f, (cut == 1 ? .38f : .47f) * pop(3 * p), turn});
      if (cut == 2)
        plate("controls", {0, .441f, .77f, turn, .1f, .052f * sway}, .043f,
              .009f, 1, .24f);
    } else {
      float join = S(19.581f, 20.226f, t);
      for (int i = 0; i < 4; i++) {
        float p = ease(18.71f + .065f * i, 19.61f, t), side = i % 2 ? 1 : -1;
        float x =
            mix(i == 3 ? 0.f : side * 1.078f, side * .236f, p) * (1 - join);
        float y = mix(i == 3  ? .721f
                      : i < 2 ? -.43f
                              : 2.1f,
                      i < 2 ? .551f : .995f, p);
        float w = mix(mix(i == 3 ? 1.12f : .76f, .439f, p), .858f, join);
        plate(array<string, 4>{"settings", "library", "editor", "home"}[i],
              {x, mix(y, .77f, join), w,
               side * (.48f - .35f * p) * (1 - join) + .14f * drift,
               .09f * sway, .076f * drift},
              .073f * w, .015f * w, 1, .23f, u,
              i == 3 ? 0 : .005f * (1 - p + join));
      }
    }
    dock(.824f - .117f * u);
  } else {
    float u = (frame - 607) / 46;
    world(-.26f + .275f * u, .1f, -.421f + .09f * u, .349f, 1.055f, .99f);
    bubbles(t);
    signature(u, true);
  }
}
