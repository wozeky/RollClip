(() => {
  const prefersReducedMotion = window.matchMedia("(prefers-reduced-motion: reduce)").matches;

  /* Mobile navigation toggle */
  const menuBtn = document.querySelector(".menu-toggle");
  const mobileMenu = document.getElementById("mobile-menu");
  if (menuBtn && mobileMenu) {
    menuBtn.addEventListener("click", () => {
      const open = menuBtn.getAttribute("aria-expanded") === "true";
      menuBtn.setAttribute("aria-expanded", String(!open));
      mobileMenu.hidden = open;
    });
    mobileMenu.querySelectorAll("a").forEach((link) => {
      link.addEventListener("click", () => {
        menuBtn.setAttribute("aria-expanded", "false");
        mobileMenu.hidden = true;
      });
    });
  }

  /* Interactive RollClip App Window State */
  const state = {
    armed: true,
    durationSec: 60,
    game: "Valorant",
    quality: "High · 1080p60",
    isolateAudio: true,
    micTrack: true,
    copyClipboard: true,
    lang: "en",
    selectedClipId: "c1",
    filter: "all",
    search: "",
    clips: [
      { id: "c1", title: "Ascent 1v3 clutch", game: "Valorant", duration: 60, sizeMb: 88.4, fav: true, time: "20:21" },
      { id: "c2", title: "Mirage mid deagle", game: "Counter-Strike 2", duration: 30, sizeMb: 44.2, fav: false, time: "19:54" },
      { id: "c3", title: "Malenia phase two dodge", game: "Elden Ring", duration: 60, sizeMb: 91.0, fav: true, time: "18:40" }
    ]
  };

  const i18n = {
    en: {
      ready: "Ready to save clip",
      idle: "Capture paused",
      record: "RECORD",
      saveClip: "SAVE CLIP",
      share: "SHARE",
      clipLength: "Clip length",
      copyMp4: "Copy MP4",
      armed: "Armed · NVENC",
      paused: "Capture off",
      kickerIsolated: "ROLLCLIP · F8 · GAME AUDIO ISOLATED",
      kickerSystem: "ROLLCLIP · F8 · FULL SYSTEM AUDIO",
      setAudioTitle: "Isolate game audio (WASAPI)",
      setAudioDesc: "Records only the selected game process tree",
      setMicTitle: "Separate microphone track",
      setMicDesc: "Writes mic audio to track 2 for editor mute or mix",
      setQualityTitle: "Capture quality",
      setQualityDesc: "NVENC, AMF, or QSV hardware H.264"
    },
    tr: {
      ready: "Klip kaydetmeye hazır",
      idle: "Yakalama duraklatıldı",
      record: "KAYIT",
      saveClip: "KLİP KAYDET",
      share: "PAYLAŞ",
      clipLength: "Klip süresi",
      copyMp4: "MP4 Kopyala",
      armed: "Hazır · NVENC",
      paused: "Yakalama kapalı",
      kickerIsolated: "ROLLCLIP · F8 · YALNIZCA OYUN SESİ",
      kickerSystem: "ROLLCLIP · F8 · TÜM SİSTEM SESİ",
      setAudioTitle: "Yalnızca oyun sesini yakala (WASAPI)",
      setAudioDesc: "Sadece seçili oyun işlem ağacını kaydeder",
      setMicTitle: "Ayrı mikrofon kanalı",
      setMicDesc: "Düzenleyicide susturmak için 2. AAC kanalına yazar",
      setQualityTitle: "Kayıt kalitesi",
      setQualityDesc: "NVENC, AMF veya QSV donanım H.264"
    }
  };

  const appWindow = document.getElementById("app-window");
  const appRecDot = document.getElementById("app-rec-dot");
  const statusPill = document.getElementById("capture-status-pill");
  const statusText = document.getElementById("capture-status-text");
  const homeKicker = document.getElementById("home-kicker");
  const homeGreeting = document.getElementById("home-greeting");
  const armToggle = document.getElementById("btn-arm-toggle");
  const saveClipBtn = document.getElementById("btn-save-clip");
  const quickShareBtn = document.getElementById("btn-quick-share");
  const gameSelect = document.getElementById("game-select");
  const durationValue = document.getElementById("duration-value");
  const telemetrySpecs = document.getElementById("telemetry-specs");
  const clipCountBadge = document.getElementById("clip-count-badge");
  const clipListEl = document.getElementById("clip-list");
  const selectedClipLabel = document.getElementById("selected-clip-label");
  const toastEl = document.getElementById("app-toast");
  const bufferTicksEl = document.getElementById("buffer-ticks");

  let toastTimer = null;
  function showToast(message) {
    if (!toastEl) return;
    toastEl.textContent = message;
    toastEl.hidden = false;
    window.clearTimeout(toastTimer);
    toastTimer = window.setTimeout(() => {
      toastEl.hidden = true;
    }, 2600);
  }

  /* Build rolling buffer tick meter */
  const TOTAL_TICKS = 22;
  let filledTicks = 15;
  if (bufferTicksEl) {
    for (let i = 0; i < TOTAL_TICKS; i += 1) {
      const tick = document.createElement("span");
      if (i < filledTicks) tick.classList.add("is-filled");
      bufferTicksEl.appendChild(tick);
    }
  }

  if (!prefersReducedMotion && bufferTicksEl) {
    window.setInterval(() => {
      if (!state.armed) return;
      filledTicks = filledTicks >= TOTAL_TICKS ? 12 : filledTicks + 1;
      Array.from(bufferTicksEl.children).forEach((el, idx) => {
        el.classList.toggle("is-filled", idx < filledTicks);
      });
    }, 650);
  }

  function renderHomeLabels() {
    const t = i18n[state.lang];
    if (homeGreeting) homeGreeting.textContent = state.armed ? t.ready : t.idle;
    if (homeKicker) homeKicker.textContent = state.isolateAudio ? t.kickerIsolated : t.kickerSystem;
    if (statusText) statusText.textContent = state.armed ? t.armed : t.paused;
    if (statusPill) statusPill.classList.toggle("is-armed", state.armed);
    if (appRecDot) appRecDot.classList.toggle("is-idle", !state.armed);
    if (armToggle) {
      armToggle.classList.toggle("is-on", state.armed);
      armToggle.setAttribute("aria-pressed", String(state.armed));
    }
    const mapText = [
      ["arm-label", t.record],
      ["save-btn-label", t.saveClip],
      ["share-label", t.share],
      ["duration-title", t.clipLength],
      ["clip-copy-label", t.copyMp4],
      ["set-audio-title", t.setAudioTitle],
      ["set-audio-desc", t.setAudioDesc],
      ["set-mic-title", t.setMicTitle],
      ["set-mic-desc", t.setMicDesc],
      ["set-quality-title", t.setQualityTitle],
      ["set-quality-desc", t.setQualityDesc]
    ];
    mapText.forEach(([id, value]) => {
      const el = document.getElementById(id);
      if (el) el.textContent = value;
    });
    if (durationValue) durationValue.textContent = String(state.durationSec);
    if (telemetrySpecs) telemetrySpecs.textContent = `${state.quality} · 19 MB TARGET`;
  }

  function renderLibrary() {
    if (!clipListEl) return;
    if (clipCountBadge) clipCountBadge.textContent = String(state.clips.length);

    const query = state.search.trim().toLowerCase();
    const visible = state.clips.filter((clip) => {
      if (state.filter === "fav" && !clip.fav) return false;
      if (state.filter !== "all" && state.filter !== "fav" && clip.game !== state.filter) return false;
      if (query && !`${clip.title} ${clip.game}`.toLowerCase().includes(query)) return false;
      return true;
    });

    clipListEl.innerHTML = "";
    visible.forEach((clip) => {
      const row = document.createElement("div");
      row.className = `clip-row${clip.id === state.selectedClipId ? " is-selected" : ""}`;
      row.tabIndex = 0;
      row.setAttribute("role", "button");
      row.addEventListener("click", () => {
        state.selectedClipId = clip.id;
        renderLibrary();
      });
      row.addEventListener("keydown", (event) => {
        if (event.key === "Enter" || event.key === " ") {
          event.preventDefault();
          state.selectedClipId = clip.id;
          renderLibrary();
        }
      });

      const badge = document.createElement("div");
      badge.className = "clip-thumb-badge";
      badge.textContent = `${clip.duration}s`;

      const meta = document.createElement("div");
      meta.className = "clip-meta";
      const strong = document.createElement("strong");
      strong.textContent = clip.title;
      const sub = document.createElement("span");
      sub.textContent = `${clip.game} · Local · ${clip.time}`;
      meta.append(strong, sub);

      const size = document.createElement("span");
      size.className = "clip-size";
      size.textContent = `${clip.sizeMb.toFixed(1)} MB`;

      const favBtn = document.createElement("button");
      favBtn.type = "button";
      favBtn.className = `fav-btn${clip.fav ? " is-fav" : ""}`;
      favBtn.setAttribute("aria-label", clip.fav ? "Remove favorite" : "Mark favorite");
      favBtn.textContent = clip.fav ? "★" : "☆";
      favBtn.addEventListener("click", (event) => {
        event.stopPropagation();
        clip.fav = !clip.fav;
        renderLibrary();
      });

      row.append(badge, meta, size, favBtn);
      clipListEl.appendChild(row);
    });

    const activeClip = state.clips.find((c) => c.id === state.selectedClipId) || state.clips[0];
    if (activeClip && selectedClipLabel) {
      selectedClipLabel.textContent = `${activeClip.title} · ${activeClip.duration}s`;
    }
  }

  function triggerSaveClip() {
    if (!state.armed) {
      showToast("Arm recording before saving a replay");
      return;
    }
    if (saveClipBtn) {
      saveClipBtn.classList.add("is-triggered");
      window.setTimeout(() => saveClipBtn.classList.remove("is-triggered"), 220);
    }
    const now = new Date();
    const hh = String(now.getHours()).padStart(2, "0");
    const mm = String(now.getMinutes()).padStart(2, "0");
    const mbRate = state.quality.startsWith("High") ? 1.48 : state.quality.startsWith("Balanced") ? 1.0 : 0.52;
    const newClip = {
      id: `c-${Date.now()}`,
      title: `${state.game} replay #${state.clips.length + 1}`,
      game: state.game,
      duration: state.durationSec,
      sizeMb: Number((state.durationSec * mbRate).toFixed(1)),
      fav: false,
      time: `${hh}:${mm}`
    };
    state.clips = [newClip, ...state.clips];
    state.selectedClipId = newClip.id;
    renderLibrary();
    const suffix = state.copyClipboard ? " · Copied MP4" : " · Saved to Library";
    showToast(`Saved ${state.durationSec}s · ${state.game}${suffix}`);
  }

  /* Surface preset buttons */
  document.querySelectorAll(".preset-btn").forEach((btn) => {
    btn.addEventListener("click", () => {
      const preset = btn.dataset.preset;
      if (!preset || !appWindow) return;
      appWindow.dataset.glass = preset;
      document.querySelectorAll(".preset-btn").forEach((b) => {
        const active = b === btn;
        b.classList.toggle("is-active", active);
        b.setAttribute("aria-pressed", String(active));
      });
    });
  });

  /* App view tabs */
  document.querySelectorAll(".app-tab").forEach((tab) => {
    tab.addEventListener("click", () => {
      const target = tab.dataset.appTab;
      document.querySelectorAll(".app-tab").forEach((t) => {
        const active = t === tab;
        t.classList.toggle("is-active", active);
        t.setAttribute("aria-selected", String(active));
      });
      ["home", "library", "settings"].forEach((paneId) => {
        const pane = document.getElementById(`pane-${paneId}`);
        if (pane) pane.hidden = paneId !== target;
      });
    });
  });

  if (armToggle) {
    armToggle.addEventListener("click", () => {
      state.armed = !state.armed;
      renderHomeLabels();
      showToast(state.armed ? `Armed ${state.game} (${state.durationSec}s buffer)` : "Capture paused");
    });
  }

  if (saveClipBtn) saveClipBtn.addEventListener("click", triggerSaveClip);
  if (quickShareBtn) {
    quickShareBtn.addEventListener("click", () => {
      const clip = state.clips.find((c) => c.id === state.selectedClipId) || state.clips[0];
      showToast(`Copied ${clip.title}.mp4 to clipboard`);
    });
  }

  if (gameSelect) {
    gameSelect.addEventListener("change", () => {
      state.game = gameSelect.value;
      showToast(`Target switched to ${state.game}`);
    });
  }

  const refreshGamesBtn = document.getElementById("btn-refresh-games");
  if (refreshGamesBtn) {
    refreshGamesBtn.addEventListener("click", () => {
      showToast("Refreshed active Windows 11 game handles");
    });
  }

  document.querySelectorAll(".dur-step").forEach((btn) => {
    btn.addEventListener("click", () => {
      state.durationSec = Number(btn.dataset.sec || 60);
      document.querySelectorAll(".dur-step").forEach((b) => {
        const active = b === btn;
        b.classList.toggle("is-active", active);
        b.setAttribute("aria-checked", String(active));
      });
      renderHomeLabels();
    });
  });

  const clipToggle = document.getElementById("toggle-clipboard");
  if (clipToggle) {
    clipToggle.addEventListener("change", () => {
      state.copyClipboard = clipToggle.checked;
    });
  }

  const libSearch = document.getElementById("lib-search");
  if (libSearch) {
    libSearch.addEventListener("input", () => {
      state.search = libSearch.value;
      renderLibrary();
    });
  }

  document.querySelectorAll(".filter-chip").forEach((chip) => {
    chip.addEventListener("click", () => {
      state.filter = chip.dataset.filter || "all";
      document.querySelectorAll(".filter-chip").forEach((c) => c.classList.toggle("is-active", c === chip));
      renderLibrary();
    });
  });

  const copySelectedBtn = document.getElementById("btn-copy-selected");
  if (copySelectedBtn) {
    copySelectedBtn.addEventListener("click", () => {
      const clip = state.clips.find((c) => c.id === state.selectedClipId) || state.clips[0];
      showToast(`Copied ${clip.title}.mp4 (Ctrl+V ready)`);
    });
  }

  const openEditorBtn = document.getElementById("btn-open-editor");
  if (openEditorBtn) {
    openEditorBtn.addEventListener("click", () => {
      const clip = state.clips.find((c) => c.id === state.selectedClipId) || state.clips[0];
      const nameEl = document.getElementById("editor-clip-name");
      if (nameEl && clip) {
        nameEl.textContent = `${clip.title.replace(/\s+/g, "_")}.mp4`;
      }
      document.getElementById("editor")?.scrollIntoView({ behavior: prefersReducedMotion ? "auto" : "smooth" });
    });
  }

  /* Settings controls */
  const setIsolate = document.getElementById("set-isolate-audio");
  if (setIsolate) {
    setIsolate.addEventListener("change", () => {
      state.isolateAudio = setIsolate.checked;
      renderHomeLabels();
    });
  }

  const setQuality = document.getElementById("set-quality-select");
  if (setQuality) {
    setQuality.addEventListener("change", () => {
      state.quality = setQuality.value;
      renderHomeLabels();
    });
  }

  document.querySelectorAll(".lang-btn").forEach((btn) => {
    btn.addEventListener("click", () => {
      state.lang = btn.dataset.lang || "en";
      document.querySelectorAll(".lang-btn").forEach((b) => b.classList.toggle("is-active", b === btn));
      renderHomeLabels();
    });
  });

  /* Keyboard F8 trigger when not typing in an input */
  window.addEventListener("keydown", (event) => {
    const tag = document.activeElement?.tagName;
    if (tag === "INPUT" || tag === "SELECT" || tag === "TEXTAREA") return;
    if (event.key === "F8") {
      event.preventDefault();
      triggerSaveClip();
    }
  });

  renderHomeLabels();
  renderLibrary();

  /* Interactive Clip Editor Workbench */
  const editor = {
    total: 60,
    start: 8,
    end: 24.5,
    current: 14.2,
    speed: 1,
    playing: false,
    format: "mp4-19",
    includeMic: true,
    bookmarks: [12.5, 20.0]
  };

  const timecodeEl = document.getElementById("editor-timecode");
  const hudIn = document.getElementById("hud-in");
  const hudOut = document.getElementById("hud-out");
  const hudDur = document.getElementById("hud-dur");
  const hudSpeed = document.getElementById("hud-speed");
  const trimStart = document.getElementById("trim-start");
  const trimEnd = document.getElementById("trim-end");
  const selectionEl = document.getElementById("timeline-selection");
  const playheadEl = document.getElementById("timeline-playhead");
  const bookmarksEl = document.getElementById("timeline-bookmarks");
  const timelineBar = document.getElementById("timeline-bar");
  const waveformEl = document.getElementById("editor-waveform");
  const exportEstimateEl = document.getElementById("export-estimate");
  const exportStatusEl = document.getElementById("ed-export-status");
  const playBtn = document.getElementById("ed-play");

  const WAVE_COUNT = 34;
  if (waveformEl) {
    for (let i = 0; i < WAVE_COUNT; i += 1) {
      const bar = document.createElement("span");
      const h = 10 + Math.round((Math.sin(i * 0.72) * 0.5 + 0.5) * 24);
      bar.style.height = `${h}px`;
      waveformEl.appendChild(bar);
    }
  }

  function formatTimecode(sec) {
    const mins = Math.floor(sec / 60);
    const rem = sec % 60;
    return `${String(mins).padStart(2, "0")}:${rem.toFixed(2).padStart(5, "0")}`;
  }

  function renderEditor() {
    const dur = Math.max(0.5, editor.end - editor.start);
    if (timecodeEl) timecodeEl.textContent = formatTimecode(editor.current);
    if (hudIn) hudIn.textContent = `${editor.start.toFixed(2)}s`;
    if (hudOut) hudOut.textContent = `${editor.end.toFixed(2)}s`;
    if (hudDur) hudDur.textContent = `${dur.toFixed(2)}s`;
    if (hudSpeed) hudSpeed.textContent = `${editor.speed.toFixed(2)}×`;

    if (selectionEl) {
      selectionEl.style.left = `${(editor.start / editor.total) * 100}%`;
      selectionEl.style.width = `${((editor.end - editor.start) / editor.total) * 100}%`;
    }
    if (playheadEl) {
      playheadEl.style.left = `${(editor.current / editor.total) * 100}%`;
    }
    if (bookmarksEl) {
      bookmarksEl.innerHTML = "";
      editor.bookmarks.forEach((mark) => {
        const pin = document.createElement("span");
        pin.className = "bm-pin";
        pin.style.left = `${(mark / editor.total) * 100}%`;
        bookmarksEl.appendChild(pin);
      });
    }
    if (waveformEl) {
      Array.from(waveformEl.children).forEach((bar, idx) => {
        const t = (idx / WAVE_COUNT) * editor.total;
        bar.classList.toggle("is-in-range", t >= editor.start && t <= editor.end);
      });
    }
    if (exportEstimateEl) {
      const micOverhead = editor.includeMic ? 1.05 : 1.0;
      if (editor.format === "mp4-19") {
        const mb = Math.min(18.6, dur * 0.72 * micOverhead);
        exportEstimateEl.textContent = `${mb.toFixed(1)} MB · MP4`;
      } else if (editor.format === "mp4-orig") {
        const mb = dur * 1.48 * micOverhead;
        exportEstimateEl.textContent = `${mb.toFixed(1)} MB · Stream copy`;
      } else if (editor.format === "gif") {
        const clamped = Math.min(15, dur);
        exportEstimateEl.textContent = `${(clamped * 0.48).toFixed(1)} MB · 12 fps GIF`;
      } else {
        exportEstimateEl.textContent = "1.8 MB · 1920×1080 PNG";
      }
    }
  }

  if (trimStart && trimEnd) {
    trimStart.addEventListener("input", () => {
      editor.start = Math.min(Number(trimStart.value), editor.end - 1);
      trimStart.value = String(editor.start);
      if (editor.current < editor.start) editor.current = editor.start;
      renderEditor();
    });
    trimEnd.addEventListener("input", () => {
      editor.end = Math.max(Number(trimEnd.value), editor.start + 1);
      trimEnd.value = String(editor.end);
      if (editor.current > editor.end) editor.current = editor.end;
      renderEditor();
    });
  }

  if (timelineBar) {
    timelineBar.addEventListener("click", (event) => {
      const rect = timelineBar.getBoundingClientRect();
      const ratio = Math.max(0, Math.min(1, (event.clientX - rect.left) / rect.width));
      editor.current = Number((ratio * editor.total).toFixed(2));
      renderEditor();
    });
  }

  let playInterval = null;
  if (playBtn) {
    playBtn.addEventListener("click", () => {
      editor.playing = !editor.playing;
      playBtn.textContent = editor.playing ? "Pause" : "Play";
      playBtn.setAttribute("aria-pressed", String(editor.playing));
      if (editor.playing) {
        if (editor.current < editor.start || editor.current >= editor.end) {
          editor.current = editor.start;
        }
        playInterval = window.setInterval(() => {
          editor.current += 0.05 * editor.speed;
          if (editor.current >= editor.end) editor.current = editor.start;
          renderEditor();
        }, 50);
      } else {
        window.clearInterval(playInterval);
      }
    });
  }

  document.getElementById("ed-step-back")?.addEventListener("click", () => {
    editor.current = Math.max(0, Number((editor.current - 1 / 60).toFixed(3)));
    renderEditor();
  });

  document.getElementById("ed-step-fwd")?.addEventListener("click", () => {
    editor.current = Math.min(editor.total, Number((editor.current + 1 / 60).toFixed(3)));
    renderEditor();
  });

  document.getElementById("ed-bookmark")?.addEventListener("click", () => {
    editor.bookmarks = [...editor.bookmarks, editor.current];
    renderEditor();
    if (exportStatusEl) exportStatusEl.textContent = `Bookmark added at ${formatTimecode(editor.current)}`;
  });

  document.querySelectorAll(".speed-btn").forEach((btn) => {
    btn.addEventListener("click", () => {
      editor.speed = Number(btn.dataset.speed || 1);
      document.querySelectorAll(".speed-btn").forEach((b) => b.classList.toggle("is-active", b === btn));
      renderEditor();
    });
  });

  document.querySelectorAll(".export-mode").forEach((btn) => {
    btn.addEventListener("click", () => {
      editor.format = btn.dataset.format || "mp4-19";
      document.querySelectorAll(".export-mode").forEach((b) => {
        const active = b === btn;
        b.classList.toggle("is-active", active);
        b.setAttribute("aria-checked", String(active));
      });
      renderEditor();
    });
  });

  const includeMicToggle = document.getElementById("ed-include-mic");
  if (includeMicToggle) {
    includeMicToggle.addEventListener("change", () => {
      editor.includeMic = includeMicToggle.checked;
      renderEditor();
    });
  }

  document.getElementById("ed-export-btn")?.addEventListener("click", () => {
    if (!exportStatusEl) return;
    const labels = {
      "mp4-19": "Saved Share\\clip_19mb.mp4 and copied file to clipboard.",
      "mp4-orig": "Muxed original-quality MP4 without re-encoding and copied to clipboard.",
      "gif": "Exported 12 fps looping GIF (max 640×640) and copied to clipboard.",
      "png": `Saved ${formatTimecode(editor.current)} PNG frame at 1080p and copied to clipboard.`
    };
    exportStatusEl.textContent = labels[editor.format];
  });

  renderEditor();

  /* Audio routing simulator */
  const audioNote = document.getElementById("audio-router-note");
  document.querySelectorAll(".mode-btn").forEach((btn) => {
    btn.addEventListener("click", () => {
      const mode = btn.dataset.audioMode;
      document.querySelectorAll(".mode-btn").forEach((b) => b.classList.toggle("is-active", b === btn));
      const isolate = mode === "isolated";
      document.querySelectorAll(".audio-channel").forEach((row) => {
        const ch = row.dataset.channel;
        const badge = row.querySelector(".ch-badge");
        if (ch === "discord" || ch === "music") {
          row.classList.toggle("is-blocked", isolate);
          row.classList.toggle("is-captured", !isolate);
          if (badge) badge.textContent = isolate ? "EXCLUDED" : "TRACK 1";
        }
      });
      if (audioNote) {
        audioNote.textContent = isolate
          ? "Process loopback captures only the game window and its child processes. RollClip never silently falls back to full desktop audio."
          : "Full system mode mixes desktop output onto Track 1 while keeping your microphone on Track 2.";
      }
    });
  });

  /* Quality profile metrics */
  const profiles = {
    high: ["1080p · 60 fps", "12 Mbps H.264", "~90 MB"],
    balanced: ["1080p · 30 fps", "8 Mbps H.264", "~60 MB"],
    light: ["720p · 30 fps", "4 Mbps H.264", "~30 MB"]
  };
  const metricsEl = document.getElementById("profile-metrics");
  document.querySelectorAll(".prof-btn").forEach((btn) => {
    btn.addEventListener("click", () => {
      const prof = profiles[btn.dataset.prof || "high"];
      document.querySelectorAll(".prof-btn").forEach((b) => b.classList.toggle("is-active", b === btn));
      if (metricsEl && prof) {
        const strongs = metricsEl.querySelectorAll("strong");
        prof.forEach((val, idx) => {
          if (strongs[idx]) strongs[idx].textContent = val;
        });
      }
    });
  });

  /* Native Windows 11 Screenshot Switcher */
  const screenMeta = {
    home: { src: "screenshots/home.png", alt: "RollClip Windows 11 home screen showing F8 instant replay hub and clip length selector" },
    library: { src: "screenshots/library.png", alt: "RollClip clip library with search, game and date filters, favorites, and action dock" },
    editor: { src: "screenshots/editor.png", alt: "RollClip clip editor with trim controls, bookmarks, and target size export" },
    settings: { src: "screenshots/settings.png", alt: "RollClip settings view showing quality presets, capture method, and language selector" },
    archive: { src: "screenshots/archive.png", alt: "RollClip audio gain sliders, Drive backup mirror, and storage quota settings" }
  };

  const activeScreenImg = document.getElementById("active-screenshot");
  function selectScreen(id) {
    const info = screenMeta[id];
    if (!info || !activeScreenImg) return;
    activeScreenImg.src = info.src;
    activeScreenImg.alt = info.alt;
    document.querySelectorAll(".screen-tab").forEach((t) => {
      const active = t.dataset.screen === id;
      t.classList.toggle("is-active", active);
      t.setAttribute("aria-selected", String(active));
    });
    document.querySelectorAll(".thumb-btn").forEach((t) => {
      t.classList.toggle("is-active", t.dataset.screen === id);
    });
  }

  document.querySelectorAll(".screen-tab, .thumb-btn").forEach((el) => {
    el.addEventListener("click", () => selectScreen(el.dataset.screen));
  });

  /* Copy PowerShell SHA-256 command */
  const copyHashBtn = document.getElementById("btn-copy-hash");
  const hashCmdEl = document.getElementById("hash-cmd");
  if (copyHashBtn && hashCmdEl) {
    copyHashBtn.addEventListener("click", async () => {
      try {
        await navigator.clipboard.writeText(hashCmdEl.textContent || "");
        copyHashBtn.textContent = "Copied";
        window.setTimeout(() => {
          copyHashBtn.textContent = "Copy";
        }, 1600);
      } catch {
        copyHashBtn.textContent = "Select text";
      }
    });
  }
})();
