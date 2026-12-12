(() => {
  const SWATCHES = ["#2563eb", "#0ea5e9", "#10b981", "#f59e0b", "#ef4444", "#8b5cf6", "#ec4899", "#475569"];
  const LUCIDE_ICONS = [
    "zap", "terminal", "code-2", "globe", "camera", "monitor", "copy", "clipboard-paste",
    "undo-2", "arrow-left-right", "activity", "skip-back", "play", "skip-forward", "volume-x",
    "volume-2", "lock", "bot", "sparkles", "github", "rocket", "command", "square-terminal",
    "wand-2", "save", "trash-2", "wifi", "folder", "calculator", "file-text", "settings", "layers"
  ];
  const ACTION_PRESETS = {
    hotkey: ["WIN+SHIFT+S", "WIN+D", "ALT+TAB", "CTRL+SHIFT+ESC", "CTRL+SHIFT+P", "CTRL+`", "CTRL+C", "CTRL+V"],
    media: ["playpause", "next", "prev", "mute", "volup", "voldown"],
    system: ["lock", "explorer", "settings", "taskmgr"],
    app: ["powershell.exe", "code", "calc.exe", "notepad.exe"],
    url: ["https://claude.ai", "https://gemini.google.com", "https://github.com"],
    script: ["ipconfig /flushdns", "Get-Process | Sort CPU -Desc | Select -First 5 Name,CPU"]
  };

  const state = {
    pin: localStorage.getItem("tabdeck_pin") || "",
    deck: null,
    activePageId: null,
    lanUrls: [],
    usage: null,
    editorPageIdx: 0,
    editorBtnIdx: 0,
    audioMuted: false,
    volDebounce: null,
    deferredInstallPrompt: null
  };

  const $ = (id) => document.getElementById(id);

  function refreshIcons(root) {
    if (window.lucide && typeof window.lucide.createIcons === "function") {
      window.lucide.createIcons(root ? { root } : undefined);
    }
  }

  function createLucideEl(name, fallback = "zap") {
    const clean = String(name || fallback).trim().toLowerCase();
    const iconEl = document.createElement("i");
    iconEl.setAttribute("data-lucide", /^[a-z0-9-]+$/.test(clean) ? clean : fallback);
    return iconEl;
  }

  function iconMarkup(name, fallback = "zap") {
    const clean = String(name || fallback).trim().toLowerCase();
    const safe = /^[a-z0-9-]+$/.test(clean) ? clean : fallback;
    return `<i data-lucide="${safe}"></i>`;
  }

  // Toast helper
  let toastTimer = null;
  function showToast(msg, isOk = true) {
    const el = $("toast");
    el.textContent = msg;
    el.className = `toast ${isOk ? "ok" : "err"}`;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => el.classList.add("hidden"), 2800);
  }

  async function apiFetch(url, options = {}) {
    const headers = { ...(options.headers || {}) };
    if (state.pin) headers["X-TabDeck-Pin"] = state.pin;
    if (options.body && !headers["Content-Type"]) {
      headers["Content-Type"] = "application/json";
    }
    const res = await fetch(url, { ...options, headers });
    if (res.status === 401) {
      $("pin-modal").classList.remove("hidden");
      throw new Error("PIN necessário");
    }
    if (!res.ok) {
      const txt = await res.text();
      throw new Error(txt || `Erro HTTP ${res.status}`);
    }
    return res.json();
  }

  function fmtTokens(n) {
    if (!n) return "0";
    if (n >= 1_000_000) return (n / 1_000_000).toFixed(2) + "M";
    if (n >= 1_000) return (n / 1_000).toFixed(1) + "k";
    return String(n);
  }

  function fmtCost(usd) {
    return `~$${(usd || 0).toFixed(2)} est.`;
  }

  function fmtRelTime(iso) {
    const diffSec = Math.max(0, Math.floor((Date.now() - new Date(iso).getTime()) / 1000));
    if (diffSec < 60) return "agora";
    if (diffSec < 3600) return `${Math.floor(diffSec / 60)}m atrás`;
    if (diffSec < 86400) return `${Math.floor(diffSec / 3600)}h atrás`;
    return `${Math.floor(diffSec / 86400)}d atrás`;
  }

  function switchView(view) {
    document.querySelectorAll(".nav-btn").forEach((b) => b.classList.toggle("active", b.dataset.view === view));
    document.querySelectorAll(".view").forEach((v) => v.classList.toggle("active", v.id === `view-${view}`));
    if (view === "editor") renderEditor();
  }

  // Navigation
  document.querySelectorAll(".nav-btn").forEach((btn) => {
    btn.addEventListener("click", () => switchView(btn.dataset.view));
  });

  // Fullscreen for Galaxy Tab A7 browser
  async function toggleFullscreen() {
    try {
      if (!document.fullscreenElement) {
        await document.documentElement.requestFullscreen();
      } else {
        await document.exitFullscreen();
      }
    } catch {
      showToast("Use 'Adicionar à tela inicial' no menu do navegador para tela cheia.", true);
    }
  }

  $("btn-fullscreen")?.addEventListener("click", toggleFullscreen);
  $("btn-fullscreen-top")?.addEventListener("click", toggleFullscreen);

  // PWA Service Worker & Install Prompt
  function updatePwaUi() {
    const isStandalone = window.matchMedia("(display-mode: standalone)").matches || window.navigator.standalone === true;
    const installBtns = [$("btn-install-pwa"), $("btn-install-pwa-top"), $("btn-install-pwa-conn")].filter(Boolean);
    const statusEl = $("pwa-status-text");
    const httpTipEl = $("pwa-http-tip");

    if (isStandalone) {
      installBtns.forEach((b) => b.classList.add("hidden"));
      $("btn-fullscreen")?.classList.add("hidden");
      $("btn-fullscreen-top")?.classList.add("hidden");
      if (statusEl) statusEl.textContent = "TabDeck já está instalado como PWA em tela cheia.";
      if (httpTipEl) httpTipEl.classList.add("hidden");
      return;
    }

    // Keep sidebar & top install buttons visible so user always has 1-tap access
    [$("btn-install-pwa"), $("btn-install-pwa-top")].filter(Boolean).forEach((b) => b.classList.remove("hidden"));

    if (!window.isSecureContext) {
      $("btn-install-pwa-conn")?.classList.add("hidden");
      if (statusEl) statusEl.textContent = "Acesso via HTTP na LAN detectado. Veja a dica abaixo para ativar a instalação PWA no Chrome Android ou use Adicionar à tela inicial no Samsung Internet.";
      if (httpTipEl) httpTipEl.classList.remove("hidden");
      return;
    }

    if (httpTipEl) httpTipEl.classList.add("hidden");
    if (state.deferredInstallPrompt) {
      $("btn-install-pwa-conn")?.classList.remove("hidden");
      if (statusEl) statusEl.textContent = "Pronto para baixar e instalar como aplicativo no dispositivo.";
    } else {
      $("btn-install-pwa-conn")?.classList.add("hidden");
      if (statusEl) statusEl.textContent = "Service Worker ativo. Use o botão Instalar do navegador (barra de endereço ou menu).";
    }
  }

  async function triggerPwaInstall() {
    if (!state.deferredInstallPrompt) {
      switchView("connect");
      showToast("Siga os passos na aba Conexão para instalar no Chrome ou Samsung Internet.", true);
      return;
    }
    state.deferredInstallPrompt.prompt();
    const choice = await state.deferredInstallPrompt.userChoice;
    if (choice && choice.outcome === "accepted") {
      showToast("TabDeck instalado na tela inicial!");
    }
    state.deferredInstallPrompt = null;
    updatePwaUi();
  }

  $("btn-install-pwa")?.addEventListener("click", triggerPwaInstall);
  $("btn-install-pwa-top")?.addEventListener("click", triggerPwaInstall);
  $("btn-install-pwa-conn")?.addEventListener("click", triggerPwaInstall);

  window.addEventListener("beforeinstallprompt", (e) => {
    e.preventDefault();
    state.deferredInstallPrompt = e;
    updatePwaUi();
  });

  window.addEventListener("appinstalled", () => {
    state.deferredInstallPrompt = null;
    updatePwaUi();
    showToast("TabDeck instalado com sucesso!");
  });

  if ("serviceWorker" in navigator && window.isSecureContext) {
    navigator.serviceWorker.register("/sw.js").catch(() => {});
  }
  updatePwaUi();

  // Audio controls
  function applyAudioState(audio) {
    if (!audio) return;
    state.audioMuted = !!audio.isMuted;
    $("vol-slider").value = audio.volume;
    $("vol-value").textContent = audio.isMuted ? "Mudo" : `${audio.volume}%`;
    const muteBtn = $("btn-mute");
    muteBtn.innerHTML = iconMarkup(audio.isMuted ? "volume-x" : "volume-2");
    muteBtn.classList.toggle("muted", !!audio.isMuted);
    refreshIcons(muteBtn);
  }

  $("vol-slider").addEventListener("input", (e) => {
    const level = Number(e.target.value);
    $("vol-value").textContent = `${level}%`;
    clearTimeout(state.volDebounce);
    state.volDebounce = setTimeout(async () => {
      try {
        if (hub && hub.ws && hub.ws.readyState === WebSocket.OPEN) {
          const updated = await hub.invoke("SetVolume", level);
          applyAudioState(updated);
        } else {
          const updated = await apiFetch("/api/audio/volume", {
            method: "POST",
            body: JSON.stringify({ level })
          });
          applyAudioState(updated);
        }
      } catch (err) {
        showToast(err.message, false);
      }
    }, 55);
  });

  $("btn-mute").addEventListener("click", async () => {
    try {
      const updated = await apiFetch("/api/audio/mute", { method: "POST", body: JSON.stringify({}) });
      applyAudioState(updated);
    } catch (err) {
      showToast(err.message, false);
    }
  });

  document.querySelectorAll(".media-btn").forEach((btn) => {
    btn.addEventListener("click", async () => {
      if (navigator.vibrate) navigator.vibrate(15);
      try {
        const updated = await apiFetch(`/api/media/${btn.dataset.media}`, { method: "POST" });
        applyAudioState(updated);
      } catch (err) {
        showToast(err.message, false);
      }
    });
  });

  // Telemetry rendering
  function applyTelemetry(t) {
    if (!t) return;
    $("pc-name").textContent = t.machineName || "Windows PC";
    $("pc-uptime").textContent = `Up ${t.uptime || "--"}`;
    $("cpu-val").textContent = `${t.cpuPercent.toFixed(0)}%`;
    $("cpu-bar").style.width = `${t.cpuPercent}%`;
    $("ram-val").textContent = `${t.memoryUsedGb.toFixed(1)} / ${t.memoryTotalGb.toFixed(0)} GB`;
    $("ram-bar").style.width = `${t.memoryPercent}%`;
    $("disk-val").textContent = `${t.diskPercent.toFixed(0)}%`;
    $("disk-bar").style.width = `${t.diskPercent}%`;
    $("active-window").textContent = t.activeWindowTitle || "—";
    applyAudioState(t.audio);
    if (Array.isArray(t.lanUrls) && t.lanUrls.length) {
      state.lanUrls = t.lanUrls;
      renderConnectUrls();
    }
  }

  // Deck rendering
  function renderDeck() {
    if (!state.deck || !state.deck.pages.length) return;
    if (!state.activePageId || !state.deck.pages.some((p) => p.id === state.activePageId)) {
      state.activePageId = state.deck.pages[0].id;
    }

    const tabsEl = $("page-tabs");
    tabsEl.innerHTML = "";
    state.deck.pages.forEach((p) => {
      const tab = document.createElement("button");
      tab.className = `page-tab ${p.id === state.activePageId ? "active" : ""}`;
      tab.appendChild(createLucideEl(p.icon, "layers"));
      const txt = document.createElement("span");
      txt.textContent = p.name;
      tab.appendChild(txt);
      tab.addEventListener("click", () => {
        state.activePageId = p.id;
        renderDeck();
      });
      tabsEl.appendChild(tab);
    });
    refreshIcons(tabsEl);

    const page = state.deck.pages.find((p) => p.id === state.activePageId);
    const grid = $("deck-grid");
    grid.innerHTML = "";
    const cols = window.innerWidth <= 680 ? Math.min(page.columns || 5, 3) : (page.columns || 5);
    grid.style.gridTemplateColumns = `repeat(${cols}, minmax(0, 1fr))`;
    grid.style.gridAutoRows = `minmax(78px, 1fr)`;

    page.buttons.forEach((btn) => {
      const tile = document.createElement("button");
      tile.className = "deck-tile";
      tile.style.setProperty("--tile-color", btn.color || "#3b82f6");
      if ((btn.colSpan || 1) > 1) tile.style.gridColumn = `span ${btn.colSpan}`;
      if ((btn.rowSpan || 1) > 1) tile.style.gridRow = `span ${btn.rowSpan}`;

      const iconEl = document.createElement("div");
      iconEl.className = "tile-icon";
      iconEl.appendChild(createLucideEl(btn.icon, "zap"));

      const lblEl = document.createElement("div");
      lblEl.className = "tile-label";
      lblEl.textContent = btn.label;

      tile.append(iconEl, lblEl);

      if (btn.subtitle) {
        const subEl = document.createElement("div");
        subEl.className = "tile-sub";
        subEl.textContent = btn.subtitle;
        tile.appendChild(subEl);
      }

      tile.addEventListener("click", async () => {
        if (navigator.vibrate) navigator.vibrate(18);
        try {
          const res = (hub && hub.ws && hub.ws.readyState === WebSocket.OPEN)
            ? await hub.invoke("ExecuteButton", btn.id)
            : await apiFetch(`/api/actions/execute/${encodeURIComponent(btn.id)}`, { method: "POST" });

          tile.classList.add(res.success ? "flash-ok" : "flash-err");
          setTimeout(() => tile.classList.remove("flash-ok", "flash-err"), 450);

          if (res.navigateToPageId) {
            state.activePageId = res.navigateToPageId;
            renderDeck();
          } else if (res.message) {
            showToast(res.message, res.success);
          }
        } catch (err) {
          tile.classList.add("flash-err");
          setTimeout(() => tile.classList.remove("flash-err"), 450);
          showToast(err.message, false);
        }
      });

      grid.appendChild(tile);
    });
    refreshIcons(grid);
  }

  // AI Usage rendering
  function renderProviderCard(prefix, summary) {
    $(`${prefix}-today-tok`).textContent = fmtTokens(summary.today.totalTokens);
    $(`${prefix}-today-msg`).textContent = `${summary.today.messages} msgs`;
    $(`${prefix}-week-tok`).textContent = fmtTokens(summary.last7Days.totalTokens);
    $(`${prefix}-week-msg`).textContent = `${summary.last7Days.messages} msgs`;
    $(`${prefix}-all-tok`).textContent = fmtTokens(summary.allTime.totalTokens);
    $(`${prefix}-all-sess`).textContent = `${summary.allTime.sessions} sessões`;
    $(`${prefix}-cost`).textContent = fmtCost(summary.allTime.estimatedCostUsd);

    const pills = $(`${prefix}-breakdown`);
    pills.innerHTML = `
      <span class="tok-pill">Input: <strong>${fmtTokens(summary.allTime.inputTokens)}</strong></span>
      <span class="tok-pill">Output: <strong>${fmtTokens(summary.allTime.outputTokens)}</strong></span>
      <span class="tok-pill">Cache Read: <strong>${fmtTokens(summary.allTime.cacheReadTokens)}</strong></span>
      ${summary.allTime.cacheCreationTokens ? `<span class="tok-pill">Cache Write: <strong>${fmtTokens(summary.allTime.cacheCreationTokens)}</strong></span>` : ""}
      ${summary.allTime.thinkingTokens ? `<span class="tok-pill">Thinking: <strong>${fmtTokens(summary.allTime.thinkingTokens)}</strong></span>` : ""}
    `;

    const modelsEl = $(`${prefix}-models`);
    modelsEl.innerHTML = "";
    (summary.byModel || []).slice(0, 4).forEach((m) => {
      const row = document.createElement("div");
      row.className = "model-row";
      row.innerHTML = `<span>${escapeHtml(m.model)}</span><span>${fmtTokens(m.totalTokens)} • ${m.messages} msgs</span>`;
      modelsEl.appendChild(row);
    });
    if (!summary.byModel || summary.byModel.length === 0) {
      modelsEl.innerHTML = `<div class="muted-xs">Nenhum log encontrado em ${escapeHtml(summary.dataSourcePath || "pasta local")}</div>`;
    }
  }

  function renderUsage(u) {
    if (!u) return;
    state.usage = u;
    $("pill-claude-today").textContent = fmtTokens(u.claude.today.totalTokens);
    $("pill-gemini-today").textContent = fmtTokens(u.gemini.today.totalTokens);
    $("usage-updated").textContent = `Atualizado às ${new Date(u.generatedAt).toLocaleTimeString("pt-BR")} • Leitura local (.claude / .gemini)`;

    renderProviderCard("claude", u.claude);
    renderProviderCard("gemini", u.gemini);

    const chartEl = $("daily-chart");
    chartEl.innerHTML = "";
    const maxTok = Math.max(
      1,
      ...(u.dailyHistory || []).map((d) => Math.max(d.claudeTokens, d.geminiTokens))
    );

    (u.dailyHistory || []).forEach((d) => {
      const col = document.createElement("div");
      col.className = "chart-col";
      col.title = `${d.label}: Claude ${fmtTokens(d.claudeTokens)} | Gemini ${fmtTokens(d.geminiTokens)}`;

      const bars = document.createElement("div");
      bars.className = "chart-bars";

      const cBar = document.createElement("div");
      cBar.className = "bar claude";
      cBar.style.height = `${Math.max(2, (d.claudeTokens / maxTok) * 100)}%`;

      const gBar = document.createElement("div");
      gBar.className = "bar gemini";
      gBar.style.height = `${Math.max(2, (d.geminiTokens / maxTok) * 100)}%`;

      bars.append(cBar, gBar);
      const lbl = document.createElement("div");
      lbl.className = "chart-lbl";
      lbl.textContent = d.label;

      col.append(bars, lbl);
      chartEl.appendChild(col);
    });

    const sessEl = $("recent-sessions");
    sessEl.innerHTML = "";
    (u.recentSessions || []).forEach((s) => {
      const item = document.createElement("div");
      item.className = "session-item";
      const iconName = s.provider === "Claude" ? "bot" : "sparkles";
      const providerCls = s.provider === "Claude" ? "claude" : "gemini";
      item.innerHTML = `
        <div>
          <div class="session-title icon-label"><span class="provider-badge ${providerCls}">${iconMarkup(iconName)}</span> ${escapeHtml(s.title)}</div>
          <div class="session-meta">${escapeHtml(s.project)} • ${escapeHtml(s.model)} • ${fmtRelTime(s.lastActivity)}</div>
        </div>
        <div class="session-toks">
          <div>${fmtTokens(s.totalTokens)}</div>
          <div class="muted-xs">${s.messages} msgs</div>
        </div>
      `;
      sessEl.appendChild(item);
    });
    if (!u.recentSessions || u.recentSessions.length === 0) {
      sessEl.innerHTML = `<div class="muted-sm">Nenhuma sessão local encontrada ainda.</div>`;
    }
    refreshIcons(sessEl);
  }

  function escapeHtml(str) {
    return String(str || "").replace(/[&<>"']/g, (m) => ({
      "&": "&amp;", "<": "&lt;", ">": "&gt;", "\"": "&quot;", "'": "&#39;"
    }[m]));
  }

  $("btn-refresh-usage").addEventListener("click", async () => {
    try {
      const data = await apiFetch("/api/usage?refresh=true");
      renderUsage(data);
      showToast("Métricas do Claude e Gemini atualizadas.");
    } catch (err) {
      showToast(err.message, false);
    }
  });

  // Connect view
  function renderConnectUrls() {
    const list = $("lan-url-list");
    list.innerHTML = "";
    (state.lanUrls || []).forEach((url) => {
      const row = document.createElement("div");
      row.className = "lan-url-box";
      row.innerHTML = `<span>${escapeHtml(url)}</span>`;
      const copyBtn = document.createElement("button");
      copyBtn.className = "ghost-btn";
      copyBtn.innerHTML = `${iconMarkup("copy")} Copiar`;
      copyBtn.addEventListener("click", async () => {
        try {
          await navigator.clipboard.writeText(url);
          showToast(`Copiado: ${url}`);
        } catch {
          showToast(url);
        }
      });
      row.appendChild(copyBtn);
      list.appendChild(row);
    });
    refreshIcons(list);
  }

  $("btn-copy-fw").addEventListener("click", async () => {
    try {
      await navigator.clipboard.writeText($("fw-cmd").textContent);
      showToast("Comando do Firewall copiado!");
    } catch {
      showToast("Selecione e copie o comando manualmente.");
    }
  });

  // Visual Editor
  function initEditorPickers() {
    const swatchesEl = $("color-swatches");
    SWATCHES.forEach((hex) => {
      const s = document.createElement("button");
      s.type = "button";
      s.className = "swatch";
      s.style.background = hex;
      s.addEventListener("click", () => {
        $("ed-btn-color").value = hex;
        syncCurrentButtonFromForm();
      });
      swatchesEl.appendChild(s);
    });

    const iconQuickEl = $("icon-quick");
    LUCIDE_ICONS.forEach((iconName) => {
      const b = document.createElement("button");
      b.type = "button";
      b.className = "chip-btn";
      b.title = iconName;
      b.dataset.iconName = iconName;
      b.appendChild(createLucideEl(iconName));
      b.addEventListener("click", () => {
        $("ed-btn-icon").value = iconName;
        syncCurrentButtonFromForm();
        highlightSelectedIconChip(iconName);
      });
      iconQuickEl.appendChild(b);
    });
    refreshIcons(iconQuickEl);
  }

  function highlightSelectedIconChip(iconName) {
    document.querySelectorAll("#icon-quick .chip-btn").forEach((c) => {
      c.classList.toggle("active", c.dataset.iconName === iconName);
    });
  }

  function renderActionPresets(actionType) {
    const wrap = $("action-presets");
    wrap.innerHTML = "";
    const presets = ACTION_PRESETS[actionType] || [];
    presets.forEach((val) => {
      const c = document.createElement("button");
      c.type = "button";
      c.className = "chip-btn";
      c.textContent = val;
      c.addEventListener("click", () => {
        $("ed-btn-target").value = val;
        syncCurrentButtonFromForm();
      });
      wrap.appendChild(c);
    });
  }

  function renderEditor() {
    if (!state.deck || !state.deck.pages.length) return;
    if (state.editorPageIdx >= state.deck.pages.length) state.editorPageIdx = 0;

    const pageList = $("editor-page-list");
    pageList.innerHTML = "";
    state.deck.pages.forEach((p, idx) => {
      const b = document.createElement("button");
      b.type = "button";
      b.className = `list-item-btn ${idx === state.editorPageIdx ? "active" : ""}`;
      b.innerHTML = `<span class="icon-label">${iconMarkup(p.icon, "layers")} ${escapeHtml(p.name)}</span><span class="muted-xs">${p.buttons.length} botões</span>`;
      b.addEventListener("click", () => {
        state.editorPageIdx = idx;
        state.editorBtnIdx = 0;
        renderEditor();
      });
      pageList.appendChild(b);
    });
    refreshIcons(pageList);

    const page = state.deck.pages[state.editorPageIdx];
    $("ed-page-name").value = page.name;
    $("ed-page-icon").value = page.icon || "layers";
    $("ed-page-cols").value = page.columns || 5;
    $("ed-page-rows").value = page.rows || 3;

    const btnList = $("editor-button-list");
    btnList.innerHTML = "";
    if (state.editorBtnIdx >= page.buttons.length) state.editorBtnIdx = Math.max(0, page.buttons.length - 1);

    page.buttons.forEach((btn, idx) => {
      const b = document.createElement("button");
      b.type = "button";
      b.className = `list-item-btn ${idx === state.editorBtnIdx ? "active" : ""}`;
      b.innerHTML = `<span class="icon-label">${iconMarkup(btn.icon, "zap")} ${escapeHtml(btn.label)}</span><span class="muted-xs">${escapeHtml(btn.action.type)}</span>`;
      b.addEventListener("click", () => {
        state.editorBtnIdx = idx;
        renderEditor();
      });
      btnList.appendChild(b);
    });
    refreshIcons(btnList);

    const currentBtn = page.buttons[state.editorBtnIdx];
    const form = $("editor-button-form");
    if (!currentBtn) {
      $("ed-form-title").textContent = "Nenhum botão nesta página";
      form.classList.add("hidden");
      return;
    }

    form.classList.remove("hidden");
    $("ed-form-title").textContent = `Editando: ${currentBtn.label}`;
    $("ed-btn-label").value = currentBtn.label || "";
    $("ed-btn-sub").value = currentBtn.subtitle || "";
    $("ed-btn-icon").value = currentBtn.icon || "zap";
    highlightSelectedIconChip($("ed-btn-icon").value);
    $("ed-btn-color").value = currentBtn.color || "#2563eb";
    $("ed-btn-colspan").value = currentBtn.colSpan || 1;
    $("ed-btn-rowspan").value = currentBtn.rowSpan || 1;
    $("ed-btn-type").value = currentBtn.action?.type || "hotkey";
    $("ed-btn-target").value = currentBtn.action?.target || "";
    $("ed-btn-args").value = currentBtn.action?.arguments || "";
    $("ed-btn-cwd").value = currentBtn.action?.workingDirectory || "";
    $("ed-btn-hidden").checked = currentBtn.action?.runHidden ?? true;
    renderActionPresets($("ed-btn-type").value);
  }

  function syncCurrentButtonFromForm() {
    const page = state.deck?.pages[state.editorPageIdx];
    const btn = page?.buttons[state.editorBtnIdx];
    if (!btn) return;
    btn.label = $("ed-btn-label").value;
    btn.subtitle = $("ed-btn-sub").value || null;
    btn.icon = $("ed-btn-icon").value || "zap";
    btn.color = $("ed-btn-color").value || "#2563eb";
    btn.colSpan = Math.max(1, Number($("ed-btn-colspan").value) || 1);
    btn.rowSpan = Math.max(1, Number($("ed-btn-rowspan").value) || 1);
    btn.action = {
      type: $("ed-btn-type").value,
      target: $("ed-btn-target").value,
      arguments: $("ed-btn-args").value || null,
      workingDirectory: $("ed-btn-cwd").value || null,
      runHidden: $("ed-btn-hidden").checked
    };
    $("ed-form-title").textContent = `Editando: ${btn.label}`;
  }

  ["ed-page-name", "ed-page-icon", "ed-page-cols", "ed-page-rows"].forEach((id) => {
    $(id).addEventListener("input", () => {
      const page = state.deck?.pages[state.editorPageIdx];
      if (!page) return;
      page.name = $("ed-page-name").value || "Página";
      page.icon = $("ed-page-icon").value || "layers";
      page.columns = Math.min(8, Math.max(2, Number($("ed-page-cols").value) || 5));
      page.rows = Math.min(6, Math.max(1, Number($("ed-page-rows").value) || 3));
    });
  });

  ["ed-btn-label", "ed-btn-sub", "ed-btn-icon", "ed-btn-color", "ed-btn-colspan", "ed-btn-rowspan",
    "ed-btn-type", "ed-btn-target", "ed-btn-args", "ed-btn-cwd", "ed-btn-hidden"].forEach((id) => {
    $(id).addEventListener("input", () => {
      if (id === "ed-btn-type") renderActionPresets($("ed-btn-type").value);
      if (id === "ed-btn-icon") highlightSelectedIconChip($("ed-btn-icon").value.trim());
      syncCurrentButtonFromForm();
    });
  });

  $("btn-add-page").addEventListener("click", () => {
    if (!state.deck) return;
    state.deck.pages.push({
      id: "pg-" + Math.random().toString(36).slice(2, 7),
      name: `Página ${state.deck.pages.length + 1}`,
      icon: "layers",
      columns: 5,
      rows: 3,
      buttons: []
    });
    state.editorPageIdx = state.deck.pages.length - 1;
    state.editorBtnIdx = 0;
    renderEditor();
  });

  $("btn-delete-page").addEventListener("click", () => {
    if (!state.deck || state.deck.pages.length <= 1) {
      showToast("É necessário manter pelo menos 1 página.", false);
      return;
    }
    state.deck.pages.splice(state.editorPageIdx, 1);
    state.editorPageIdx = Math.max(0, state.editorPageIdx - 1);
    state.editorBtnIdx = 0;
    renderEditor();
  });

  $("btn-add-button").addEventListener("click", () => {
    const page = state.deck?.pages[state.editorPageIdx];
    if (!page) return;
    page.buttons.push({
      id: "btn-" + Math.random().toString(36).slice(2, 7),
      label: "Novo Botão",
      subtitle: "Atalho",
      icon: "zap",
      color: "#2563eb",
      colSpan: 1,
      rowSpan: 1,
      action: { type: "hotkey", target: "WIN+D", runHidden: true }
    });
    state.editorBtnIdx = page.buttons.length - 1;
    renderEditor();
  });

  $("btn-delete-button").addEventListener("click", () => {
    const page = state.deck?.pages[state.editorPageIdx];
    if (!page || !page.buttons.length) return;
    page.buttons.splice(state.editorBtnIdx, 1);
    state.editorBtnIdx = Math.max(0, state.editorBtnIdx - 1);
    renderEditor();
  });

  function moveButton(delta) {
    const page = state.deck?.pages[state.editorPageIdx];
    if (!page) return;
    const next = state.editorBtnIdx + delta;
    if (next < 0 || next >= page.buttons.length) return;
    const [item] = page.buttons.splice(state.editorBtnIdx, 1);
    page.buttons.splice(next, 0, item);
    state.editorBtnIdx = next;
    renderEditor();
  }

  $("btn-move-left").addEventListener("click", () => moveButton(-1));
  $("btn-move-right").addEventListener("click", () => moveButton(1));

  $("btn-test-action").addEventListener("click", async () => {
    syncCurrentButtonFromForm();
    const btn = state.deck?.pages[state.editorPageIdx]?.buttons[state.editorBtnIdx];
    if (!btn) return;
    try {
      const res = await apiFetch("/api/actions/run", {
        method: "POST",
        body: JSON.stringify(btn.action)
      });
      showToast(res.message || "Ação testada.", res.success);
    } catch (err) {
      showToast(err.message, false);
    }
  });

  $("btn-save-deck").addEventListener("click", async () => {
    syncCurrentButtonFromForm();
    try {
      state.deck = await apiFetch("/api/deck", {
        method: "PUT",
        body: JSON.stringify(state.deck)
      });
      renderDeck();
      renderEditor();
      showToast("Deck salvo com sucesso!");
    } catch (err) {
      showToast(err.message, false);
    }
  });

  // PIN modal
  $("pin-submit").addEventListener("click", async () => {
    state.pin = $("pin-input").value.trim();
    localStorage.setItem("tabdeck_pin", state.pin);
    $("pin-modal").classList.add("hidden");
    await bootstrap();
    hub.start();
  });

  // SignalR setup
  const hub = new window.SignalRLite("/hubs/deck", () => state.pin);
  hub.onStateChange = (online) => {
    const badge = $("conn-badge");
    badge.textContent = online ? "Online" : "Offline";
    badge.className = `conn-badge ${online ? "online" : "offline"}`;
  };
  hub.on("TelemetryUpdated", applyTelemetry);
  hub.on("AudioUpdated", applyAudioState);
  hub.on("UsageUpdated", renderUsage);
  hub.on("DeckUpdated", (newDeck) => {
    state.deck = newDeck;
    renderDeck();
  });

  async function bootstrap() {
    const auth = await fetch("/api/auth/status").then((r) => r.json());
    if (auth.pinRequired && !state.pin) {
      $("pin-modal").classList.remove("hidden");
      return false;
    }

    const [deckRes, sysRes, usageRes] = await Promise.all([
      apiFetch("/api/deck"),
      apiFetch("/api/system"),
      apiFetch("/api/usage")
    ]);

    state.deck = deckRes.config;
    state.lanUrls = deckRes.lanUrls || [];
    renderDeck();
    renderConnectUrls();
    applyTelemetry(sysRes);
    renderUsage(usageRes);
    return true;
  }

  refreshIcons();
  initEditorPickers();
  let resizeTimer = null;
  window.addEventListener("resize", () => {
    clearTimeout(resizeTimer);
    resizeTimer = setTimeout(() => renderDeck(), 120);
  });
  bootstrap()
    .then((ok) => {
      if (ok) hub.start();
    })
    .catch((err) => showToast(err.message, false));
})();
