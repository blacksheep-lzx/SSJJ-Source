(() => {
  "use strict";

  const LOW_FREQ_KEYS = [
    "avatarAppearances",
    "avatarParts",
    "propertyWings",
    "envoyAppearances",
    "mounts",
    "equippedPersonalise",
    "userSettings",
    "pvpTactical",
    "rpgTactical",
  ];

  const DEFAULT_DIFFICULTY_PRESETS = {
    easy: { reactionMin: 500, reactionMax: 750, turnRate: 155, aimError: 2.4 },
    normal: { reactionMin: 350, reactionMax: 550, turnRate: 220, aimError: 1.35 },
    hard: { reactionMin: 250, reactionMax: 420, turnRate: 335, aimError: 0.8 },
  };

  const state = {
    catalogs: {
      weapons: [],
      weaponQualities: [],
      weaponYears: [],
      careers: { team1: [], team2: [], team1Items: [], team2Items: [], all: [], names: {} },
      difficultyPresets: DEFAULT_DIFFICULTY_PRESETS,
      modes: [],
      weaponSource: "",
    },
    weaponsByName: new Map(),
    profileCatalog: null,
    profileWeaponByStorageId: new Map(),
    profileSkinByStorageId: new Map(),
    profileRoleByTid: new Map(),
    inventoryMeta: null,
    inventoryResolvedBySid: new Map(),
    invOwnedPage: 1,
    invPickerCat: "all",
    invPickerPage: 1,
    invPickerResults: null,
    invPickerDebounce: null,

    templatesDoc: { schemaVersion: 1, templates: [], rosters: [] },
    stylesDoc: { schemaVersion: 1, styles: [], builtinStyles: [], styleParams: [] },
    overridesDoc: {},
    backupsDoc: { files: [], backups: [] },

    profilesIndex: { activeAccountId: "", accounts: [] },
    selectedAccountId: "",
    selectedAccountLabel: "",
    currentProfile: null,
    activeBagTab: 0,

    selectedTplIdx: 0,
    dirtyTemplates: false,
    dirtyOverrides: false,
    dirtyProfile: false,
    modalContext: null,
    modalTypeFilter: "all",
    pendingSkinWeaponStorageId: null,
  };

  const MODE_COUNT_ROWS = [
    { key: "default", label: "default (通用兜底)", isFfa: false, desc: "当具体模式未启用单独规则时生效" },
    { key: "tdm", label: "tdm (团队竞技 / 团队AI)", isFfa: false, desc: "race_type = 3 / 2003" },
    { key: "explode", label: "explode (爆破模式)", isFfa: false, desc: "race_type = 2" },
    { key: "ffa", label: "ffa (个人竞技 / 死斗 / 武器大师)", isFfa: true, desc: "总 Bot 数（无友军）" },
    { key: "gun_king", label: "gun_king (枪王之王)", isFfa: true, desc: "race_type = 9（总 Bot 数）" },
    { key: "bighead", label: "bighead (大头英雄)", isFfa: false, desc: "race_type = 2019" },
    { key: "blade", label: "blade (刀锋战士 / 4.41 / 5.52)", isFfa: false, desc: "含近战子模式" },
    { key: "biohazard", label: "biohazard (生化模式)", isFfa: false, desc: "race_type = 6" },
  ];

  const BAG_WEAPON_SLOTS = [
    { key: "master", label: "主武器 (master)", catKey: "primary" },
    { key: "secondary", label: "副武器 (secondary)", catKey: "secondary" },
    { key: "closed", label: "近战武器 (closed)", catKey: "melee" },
    { key: "bom1", label: "投掷1 - 高爆手雷 (bom1)", catKey: "bom1" },
    { key: "bom2", label: "投掷2 - 闪光弹 (bom2)", catKey: "bom2" },
    { key: "bom3", label: "投掷3 - 烟雾/特殊 (bom3)", catKey: "bom3" },
  ];

  const $ = (id) => document.getElementById(id);

  function showToast(msg, isError = false) {
    const el = $("toast");
    el.textContent = msg;
    el.className = isError ? "toast error" : "toast";
    clearTimeout(showToast._timer);
    showToast._timer = setTimeout(() => el.classList.add("hidden"), 3400);
  }

  function updateDirtyBadge() {
    const anyDirty = state.dirtyTemplates || state.dirtyOverrides || state.dirtyProfile;
    $("dirtyBadge").classList.toggle("hidden", !anyDirty);
  }

  async function apiGet(url) {
    const res = await fetch(url);
    const data = await res.json();
    if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);
    return data;
  }

  async function apiSend(method, url, body) {
    const opts = { method, headers: {} };
    if (body !== undefined) {
      opts.headers["Content-Type"] = "application/json";
      opts.body = JSON.stringify(body);
    }
    const res = await fetch(url, opts);
    const data = await res.json();
    if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);
    return data;
  }

  function allMergedStyles() {
    const map = new Map();
    for (const s of state.stylesDoc.builtinStyles || []) {
      map.set(s.id, { ...s, _builtin: true });
    }
    for (const s of state.stylesDoc.styles || []) {
      map.set(s.id, { ...s, _builtin: false });
    }
    return Array.from(map.values());
  }

  function getWeaponInfo(name) {
    if (!name) return null;
    return state.weaponsByName.get(name.toLowerCase()) || null;
  }

  function formatWeaponLabel(name) {
    if (name === "*") return "* （全池随机通配符）";
    const info = getWeaponInfo(name);
    if (!info) return name;
    return info.displayName && info.displayName !== info.name
      ? `${info.displayName} [${info.name}] (${info.typeLabel})`
      : `${info.name} (${info.typeLabel})`;
  }

  function getCareerDisplayName(careerId) {
    const map = (state.catalogs.careers && state.catalogs.careers.names) || {};
    return map[careerId] || careerId;
  }

  function resolveEffectiveDifficultyMode() {
    const mode = $("fDiffMode").value || "inherit";
    if (mode !== "inherit") return mode;
    const globalDiff = (state.overridesDoc && state.overridesDoc.bot_difficulty) || "normal";
    return ["easy", "normal", "hard"].includes(globalDiff) ? globalDiff : "normal";
  }

  function updateDifficultyPlaceholders() {
    const presets = state.catalogs.difficultyPresets || DEFAULT_DIFFICULTY_PRESETS;
    const effMode = resolveEffectiveDifficultyMode();
    const base = presets[effMode] || presets.normal;
    $("fDiffReactMin").placeholder = `默认 ${base.reactionMin}`;
    $("fDiffReactMax").placeholder = `默认 ${base.reactionMax}`;
    $("fDiffTurnRate").placeholder = `默认 ${base.turnRate}`;
    $("fDiffAimError").placeholder = `默认 ${base.aimError}`;
    const modeTag = $("fDiffMode").value === "inherit" ? `inherit → ${effMode}` : effMode;
    $("diffBenchmarkHint").textContent = `当前参考基准 [${modeTag}]：反应 ${base.reactionMin}~${base.reactionMax}ms · 转身 ${base.turnRate}°/s · 偏差 ${base.aimError}°`;
  }

  function switchTab(tabName) {
    document.querySelectorAll(".tab-btn").forEach((b) => {
      b.classList.toggle("active", b.dataset.tab === tabName);
    });
    document.querySelectorAll(".tab-panel").forEach((p) => {
      p.classList.toggle("active", p.id === `tab-${tabName}`);
    });
    if (tabName === "backups") refreshBackups();
    if (tabName === "accounts" && !state.profileCatalog) initProfileTab();
  }

  // ---------------- TAB 1: BOT TEMPLATES ----------------

  function renderTemplateList() {
    const listEl = $("tplList");
    listEl.innerHTML = "";
    const query = ($("tplSearch").value || "").trim().toLowerCase();
    const affFilter = $("tplAffinityFilter").value;
    const enFilter = $("tplEnabledFilter").value;

    const items = state.templatesDoc.templates || [];
    items.forEach((tpl, idx) => {
      if (affFilter !== "all" && (tpl.teamAffinity || "any") !== affFilter) return;
      if (enFilter === "enabled" && !tpl.enabled) return;
      if (enFilter === "disabled" && tpl.enabled) return;
      if (query) {
        const hay = `${tpl.id} ${tpl.name} ${(tpl.tags || []).join(" ")} ${tpl.styleId}`.toLowerCase();
        if (!hay.includes(query)) return;
      }

      const div = document.createElement("div");
      div.className = "tpl-item" + (idx === state.selectedTplIdx ? " active" : "") + (tpl.enabled ? "" : " disabled");
      const top = document.createElement("div");
      top.className = "tpl-item-top";
      const leftSpan = document.createElement("span");
      leftSpan.textContent = tpl.name || tpl.id;
      const rightSpan = document.createElement("span");
      rightSpan.className = "badge " + (tpl.enabled ? "badge-ok" : "badge-muted");
      rightSpan.textContent = tpl.teamAffinity || "any";
      top.append(leftSpan, rightSpan);

      const sub = document.createElement("div");
      sub.className = "tpl-item-sub";
      sub.textContent = `${tpl.id} · 风格:${tpl.styleId} · 权重:${tpl.weight}`;
      div.append(top, sub);

      div.addEventListener("click", () => {
        state.selectedTplIdx = idx;
        renderTemplateList();
        renderTemplateForm();
      });
      listEl.appendChild(div);
    });
  }

  function renderTemplateForm() {
    const templates = state.templatesDoc.templates || [];
    const tpl = templates[state.selectedTplIdx];
    $("tplEmptyState").classList.toggle("hidden", !!tpl);
    $("tplFormWrap").classList.toggle("hidden", !tpl);
    if (!tpl) return;

    $("fTplId").value = tpl.id || "";
    $("fTplName").value = tpl.name || "";
    $("fTplEnabled").checked = tpl.enabled !== false;
    $("fTplAffinity").value = tpl.teamAffinity || "any";
    $("fTplWeight").value = tpl.weight ?? 1.0;
    $("fTplTags").value = (tpl.tags || []).join(", ");
    $("fTplArmor").value = tpl.armor ?? 100;
    $("fTplDefuser").checked = !!tpl.hasDefuser;
    $("fTplRerollOnRespawn").checked = !!tpl.rerollOnRespawn;
    const pct = Math.round((tpl.rerollChance ?? 0) * 100);
    $("fTplRerollChance").value = pct;
    $("fTplRerollChanceLabel").textContent = `${pct}%`;

    const diff = tpl.difficultyOverride || {};
    $("fDiffMode").value = diff.mode || "inherit";
    $("fDiffReactMin").value = diff.reactionMin ?? "";
    $("fDiffReactMax").value = diff.reactionMax ?? "";
    $("fDiffTurnRate").value = diff.turnRate ?? "";
    $("fDiffAimError").value = diff.aimError ?? "";
    updateDifficultyPlaceholders();

    renderCareerChips(tpl);
    renderLoadouts(tpl);
    renderStyleSelect(tpl);
    renderChatDraft(tpl);
  }

  function ensureTemplateFactionCareers(tpl) {
    if (!Array.isArray(tpl.careersTeam1)) tpl.careersTeam1 = [];
    if (!Array.isArray(tpl.careersTeam2)) tpl.careersTeam2 = [];
    const legacy = Array.isArray(tpl.careers) ? tpl.careers : [];
    if (legacy.length > 0 && tpl.careersTeam1.length === 0 && tpl.careersTeam2.length === 0) {
      const t1Set = new Set((state.catalogs.careers.team1 || []).map((c) => c.toLowerCase()));
      const t2Set = new Set((state.catalogs.careers.team2 || []).map((c) => c.toLowerCase()));
      const aff = tpl.teamAffinity || "any";
      legacy.forEach((raw) => {
        const c = String(raw || "").trim();
        if (!c) return;
        const low = c.toLowerCase();
        const in1 = t1Set.has(low);
        const in2 = t2Set.has(low);
        if (in1 && !in2) {
          if (!tpl.careersTeam1.includes(c)) tpl.careersTeam1.push(c);
        } else if (in2 && !in1) {
          if (!tpl.careersTeam2.includes(c)) tpl.careersTeam2.push(c);
        } else {
          if (aff !== "team2" && !tpl.careersTeam1.includes(c)) tpl.careersTeam1.push(c);
          if (aff !== "team1" && !tpl.careersTeam2.includes(c)) tpl.careersTeam2.push(c);
        }
      });
    }
  }

  function renderFactionCareerColumn(containerId, countId, searchId, baseItems, selectedArr, onToggle) {
    const container = $(containerId);
    container.innerHTML = "";
    const selectedSet = new Set(selectedArr);
    $(countId).textContent = String(selectedArr.length);
    const q = ($(searchId).value || "").trim().toLowerCase();

    const byCodeLow = new Map();
    const list = [];
    (baseItems || []).forEach((it) => {
      const low = it.code.toLowerCase();
      if (!byCodeLow.has(low)) {
        byCodeLow.set(low, it);
        list.push(it);
      }
    });
    selectedArr.forEach((c) => {
      const low = c.toLowerCase();
      if (!byCodeLow.has(low)) {
        const extra = { code: c, name: getCareerDisplayName(c) };
        byCodeLow.set(low, extra);
        list.push(extra);
      }
    });

    list.forEach((it) => {
      if (q && !`${it.name} ${it.code}`.toLowerCase().includes(q)) return;
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = "chip" + (selectedSet.has(it.code) ? " selected" : "");
      btn.textContent = it.name || it.code;
      btn.title = it.code;
      btn.addEventListener("click", () => onToggle(it.code));
      container.appendChild(btn);
    });
  }

  function renderCareerChips(tpl) {
    ensureTemplateFactionCareers(tpl);
    const t1Items = state.catalogs.careers.team1Items || (state.catalogs.careers.team1 || []).map((c) => ({ code: c, name: getCareerDisplayName(c) }));
    const t2Items = state.catalogs.careers.team2Items || (state.catalogs.careers.team2 || []).map((c) => ({ code: c, name: getCareerDisplayName(c) }));

    renderFactionCareerColumn("fTplCareersTeam1Chips", "fCareerCountT", "fCareerSearchT", t1Items, tpl.careersTeam1, (code) => {
      const idx = tpl.careersTeam1.indexOf(code);
      if (idx >= 0) tpl.careersTeam1.splice(idx, 1);
      else tpl.careersTeam1.push(code);
      tpl.careers = [];
      markTemplatesDirty();
      renderCareerChips(tpl);
    });

    renderFactionCareerColumn("fTplCareersTeam2Chips", "fCareerCountCT", "fCareerSearchCT", t2Items, tpl.careersTeam2, (code) => {
      const idx = tpl.careersTeam2.indexOf(code);
      if (idx >= 0) tpl.careersTeam2.splice(idx, 1);
      else tpl.careersTeam2.push(code);
      tpl.careers = [];
      markTemplatesDirty();
      renderCareerChips(tpl);
    });
  }

  function renderLoadouts(tpl) {
    const wrap = $("loadoutsContainer");
    wrap.innerHTML = "";
    const loadouts = tpl.loadouts || [];
    loadouts.forEach((lo, lidx) => {
      const box = document.createElement("div");
      box.className = "loadout-box";

      const head = document.createElement("div");
      head.className = "row-between";

      const left = document.createElement("div");
      left.className = "inline-controls";
      const nameIn = document.createElement("input");
      nameIn.type = "text";
      nameIn.value = lo.name || "";
      nameIn.placeholder = "配装名称";
      nameIn.addEventListener("input", () => {
        lo.name = nameIn.value;
        markTemplatesDirty();
      });
      const weightLabel = document.createElement("span");
      weightLabel.className = "muted";
      weightLabel.textContent = "权重:";
      const weightIn = document.createElement("input");
      weightIn.type = "number";
      weightIn.min = "0.1";
      weightIn.step = "0.1";
      weightIn.style.width = "76px";
      weightIn.value = lo.weight ?? 1.0;
      weightIn.addEventListener("input", () => {
        lo.weight = Math.max(0.1, parseFloat(weightIn.value) || 1.0);
        markTemplatesDirty();
      });
      left.append(nameIn, weightLabel, weightIn);

      const delBtn = document.createElement("button");
      delBtn.className = "btn btn-danger btn-sm";
      delBtn.textContent = "删除此套";
      delBtn.addEventListener("click", () => {
        tpl.loadouts.splice(lidx, 1);
        markTemplatesDirty();
        renderLoadouts(tpl);
      });

      head.append(left, delBtn);
      box.appendChild(head);

      [
        { slot: "primary", title: "主武器候选" },
        { slot: "secondary", title: "副武器候选" },
        { slot: "melee", title: "近战候选" },
      ].forEach(({ slot, title }) => {
        const sblock = document.createElement("div");
        sblock.className = "slot-block";
        const sHead = document.createElement("div");
        sHead.className = "row-between";
        const sTitle = document.createElement("span");
        sTitle.className = "muted";
        sTitle.textContent = title;
        const addBtn = document.createElement("button");
        addBtn.className = "btn btn-sm";
        addBtn.textContent = `+ 添加${title.replace("候选", "")}`;
        addBtn.addEventListener("click", () => openBotWeaponModal(lidx, slot));
        sHead.append(sTitle, addBtn);
        sblock.appendChild(sHead);

        const list = lo[slot] || [];
        list.forEach((ch, cidx) => {
          const row = document.createElement("div");
          row.className = "choice-row";

          const tag = document.createElement("div");
          tag.className = "choice-tag";
          tag.textContent = formatWeaponLabel(ch.weapon);

          const skinSel = document.createElement("select");
          const emptyOpt = document.createElement("option");
          emptyOpt.value = "";
          emptyOpt.textContent = "默认原版皮肤";
          skinSel.appendChild(emptyOpt);

          const wInfo = getWeaponInfo(ch.weapon);
          const availSkins = wInfo ? wInfo.skins : [];
          if (ch.skin && !availSkins.includes(ch.skin)) {
            const customOpt = document.createElement("option");
            customOpt.value = ch.skin;
            customOpt.textContent = ch.skin;
            skinSel.appendChild(customOpt);
          }
          availSkins.forEach((sk) => {
            const opt = document.createElement("option");
            opt.value = sk;
            opt.textContent = sk;
            skinSel.appendChild(opt);
          });
          skinSel.value = ch.skin || "";
          skinSel.disabled = ch.weapon === "*";
          skinSel.addEventListener("change", () => {
            ch.skin = skinSel.value;
            markTemplatesDirty();
          });

          const rmBtn = document.createElement("button");
          rmBtn.className = "btn btn-danger btn-sm";
          rmBtn.textContent = "×";
          rmBtn.addEventListener("click", () => {
            lo[slot].splice(cidx, 1);
            markTemplatesDirty();
            renderLoadouts(tpl);
          });

          row.append(tag, skinSel, rmBtn);
          sblock.appendChild(row);
        });
        box.appendChild(sblock);
      });

      wrap.appendChild(box);
    });
  }

  function renderStyleSelect(tpl) {
    const sel = $("fTplStyleId");
    sel.innerHTML = "";
    const styles = allMergedStyles();
    styles.forEach((st) => {
      const opt = document.createElement("option");
      opt.value = st.id;
      opt.textContent = `${st.name || st.id} [${st.id}]${st._builtin ? " · 内置" : " · 自定义"}`;
      sel.appendChild(opt);
    });
    if (!styles.some((s) => s.id === tpl.styleId)) {
      const opt = document.createElement("option");
      opt.value = tpl.styleId;
      opt.textContent = `${tpl.styleId} (未知回退)`;
      sel.appendChild(opt);
    }
    sel.value = tpl.styleId || "balanced";

    const cur = styles.find((s) => s.id === sel.value) || styles[0];
    $("styleSummaryText").textContent = cur ? (cur.description || "") : "";
    if (cur) renderStyleSliders(cur);
  }

  function renderStyleSliders(styleObj) {
    $("fStyleId").value = styleObj.id || "";
    $("fStyleName").value = styleObj.name || styleObj.id || "";
    $("fStyleDesc").value = styleObj.description || "";
    const grid = $("styleSlidersGrid");
    grid.innerHTML = "";
    (state.stylesDoc.styleParams || []).forEach((spec) => {
      const val = Number(styleObj[spec.key] ?? spec.min);
      const item = document.createElement("div");
      item.className = "slider-item";
      const head = document.createElement("div");
      head.className = "slider-head";
      const lbl = document.createElement("span");
      lbl.textContent = spec.label;
      const valEl = document.createElement("span");
      valEl.className = "mono";
      valEl.textContent = String(val);
      head.append(lbl, valEl);

      const range = document.createElement("input");
      range.type = "range";
      range.min = spec.min;
      range.max = spec.max;
      range.step = spec.step;
      range.value = val;
      range.addEventListener("input", () => {
        valEl.textContent = range.value;
      });
      range.dataset.styleKey = spec.key;

      item.append(head, range);
      grid.appendChild(item);
    });
  }

  function collectStyleFromEditor(overrideId) {
    const out = {
      id: (overrideId || $("fStyleId").value || "").trim(),
      name: ($("fStyleName").value || "").trim(),
      description: ($("fStyleDesc").value || "").trim(),
    };
    $("styleSlidersGrid").querySelectorAll("input[type='range']").forEach((r) => {
      out[r.dataset.styleKey] = parseFloat(r.value);
    });
    return out;
  }

  function renderChatDraft(tpl) {
    const chat = tpl.chat || { enabled: false, cooldownSec: 20, triggerChance: 0.25, lines: {} };
    const lines = chat.lines || {};
    $("fChatEnabled").checked = !!chat.enabled;
    $("fChatCooldown").value = chat.cooldownSec ?? 20;
    $("fChatChance").value = chat.triggerChance ?? 0.25;
    $("fChatMatchStart").value = (lines.matchStart || []).join("\n");
    $("fChatFirstKill").value = (lines.firstKill || []).join("\n");
    $("fChatMultiKill").value = (lines.multiKill || []).join("\n");
    $("fChatKilledByMelee").value = (lines.killedByMelee || []).join("\n");
    $("fChatVictory").value = (lines.victory || []).join("\n");
  }

  function markTemplatesDirty() {
    state.dirtyTemplates = true;
    updateDirtyBadge();
  }

  function bindTemplateFieldEvents() {
    const cur = () => (state.templatesDoc.templates || [])[state.selectedTplIdx];
    const bindInput = (id, fn) => {
      $(id).addEventListener("input", () => {
        const tpl = cur();
        if (!tpl) return;
        fn(tpl);
        markTemplatesDirty();
      });
    };
    bindInput("fTplId", (t) => { t.id = $("fTplId").value.trim(); renderTemplateList(); });
    bindInput("fTplName", (t) => { t.name = $("fTplName").value; renderTemplateList(); });
    $("fTplEnabled").addEventListener("change", () => {
      const t = cur(); if (!t) return;
      t.enabled = $("fTplEnabled").checked;
      markTemplatesDirty();
      renderTemplateList();
    });
    $("fTplAffinity").addEventListener("change", () => {
      const t = cur(); if (!t) return;
      t.teamAffinity = $("fTplAffinity").value;
      markTemplatesDirty();
      renderTemplateList();
    });
    bindInput("fTplWeight", (t) => { t.weight = Math.max(0.1, parseFloat($("fTplWeight").value) || 1.0); renderTemplateList(); });
    bindInput("fTplTags", (t) => {
      t.tags = $("fTplTags").value.split(",").map((x) => x.trim()).filter(Boolean);
    });
    bindInput("fTplArmor", (t) => { t.armor = Math.max(0, Math.min(100, parseInt($("fTplArmor").value || "100", 10))); });
    $("fTplDefuser").addEventListener("change", () => {
      const t = cur(); if (!t) return;
      t.hasDefuser = $("fTplDefuser").checked;
      markTemplatesDirty();
    });
    $("fTplRerollOnRespawn").addEventListener("change", () => {
      const t = cur(); if (!t) return;
      t.rerollOnRespawn = $("fTplRerollOnRespawn").checked;
      markTemplatesDirty();
    });
    $("fTplRerollChance").addEventListener("input", () => {
      const t = cur(); if (!t) return;
      const pct = parseInt($("fTplRerollChance").value, 10) || 0;
      $("fTplRerollChanceLabel").textContent = `${pct}%`;
      t.rerollChance = pct / 100;
      markTemplatesDirty();
    });

    const syncDiff = () => {
      updateDifficultyPlaceholders();
      const t = cur(); if (!t) return;
      t.difficultyOverride = {
        mode: $("fDiffMode").value,
        reactionMin: $("fDiffReactMin").value ? parseInt($("fDiffReactMin").value, 10) : null,
        reactionMax: $("fDiffReactMax").value ? parseInt($("fDiffReactMax").value, 10) : null,
        turnRate: $("fDiffTurnRate").value ? parseFloat($("fDiffTurnRate").value) : null,
        aimError: $("fDiffAimError").value ? parseFloat($("fDiffAimError").value) : null,
      };
      markTemplatesDirty();
    };
    ["fDiffMode", "fDiffReactMin", "fDiffReactMax", "fDiffTurnRate", "fDiffAimError"].forEach((id) => {
      $(id).addEventListener("input", syncDiff);
    });

    ["fCareerSearchT", "fCareerSearchCT"].forEach((id) => {
      $(id).addEventListener("input", () => {
        const t = cur(); if (t) renderCareerChips(t);
      });
    });

    $("btnClearCareersT").addEventListener("click", () => {
      const t = cur(); if (!t) return;
      ensureTemplateFactionCareers(t);
      t.careersTeam1 = [];
      t.careers = [];
      markTemplatesDirty();
      renderCareerChips(t);
    });

    $("btnClearCareersCT").addEventListener("click", () => {
      const t = cur(); if (!t) return;
      ensureTemplateFactionCareers(t);
      t.careersTeam2 = [];
      t.careers = [];
      markTemplatesDirty();
      renderCareerChips(t);
    });

    $("btnAddCustomCareer").addEventListener("click", () => {
      const t = cur(); if (!t) return;
      const val = $("fCustomCareerInput").value.trim();
      if (!val) return;
      ensureTemplateFactionCareers(t);
      const target = $("fCustomCareerTeam").value === "ct" ? t.careersTeam2 : t.careersTeam1;
      if (!target.includes(val)) target.push(val);
      t.careers = [];
      $("fCustomCareerInput").value = "";
      markTemplatesDirty();
      renderCareerChips(t);
    });

    $("btnAddLoadout").addEventListener("click", () => {
      const t = cur(); if (!t) return;
      if (!t.loadouts) t.loadouts = [];
      t.loadouts.push({
        name: `配装 ${t.loadouts.length + 1}`,
        weight: 1.0,
        primary: [{ weapon: "m4a1", skin: "" }],
        secondary: [{ weapon: "deagle", skin: "" }],
        melee: [{ weapon: "dagger", skin: "" }],
        throwables: [],
      });
      markTemplatesDirty();
      renderLoadouts(t);
    });

    $("fTplStyleId").addEventListener("change", () => {
      const t = cur(); if (!t) return;
      t.styleId = $("fTplStyleId").value;
      markTemplatesDirty();
      renderStyleSelect(t);
      renderTemplateList();
    });

    $("btnToggleStyleSliders").addEventListener("click", () => {
      $("styleEditorPanel").classList.toggle("hidden");
    });

    $("btnSaveCustomStyle").addEventListener("click", async () => {
      try {
        const entry = collectStyleFromEditor();
        if (!entry.id) throw new Error("风格 ID 不能为空");
        const list = [...(state.stylesDoc.styles || [])];
        const idx = list.findIndex((s) => s.id === entry.id);
        if (idx >= 0) list[idx] = entry;
        else list.push(entry);
        await apiSend("PUT", "/api/styles", { schemaVersion: 1, styles: list });
        state.stylesDoc.styles = list;
        const t = cur();
        if (t) {
          t.styleId = entry.id;
          markTemplatesDirty();
          renderStyleSelect(t);
          renderTemplateList();
        }
        showToast(`自定义风格 [${entry.id}] 已保存到 bot_styles.json`);
      } catch (err) {
        showToast(`保存风格失败: ${err.message}`, true);
      }
    });

    $("btnCloneStyleAsCustom").addEventListener("click", () => {
      const baseId = ($("fStyleId").value || "custom").replace(/_copy\d*$/, "");
      const newId = `${baseId}_custom_${Date.now().toString().slice(-4)}`;
      $("fStyleId").value = newId;
      $("fStyleName").value = `${$("fStyleName").value || baseId} (自定义)`;
      $("styleEditorPanel").classList.remove("hidden");
      showToast("已填充新风格 ID，微调滑条后点击“保存/更新到自定义风格库”即可生效");
    });

    $("btnToggleChat").addEventListener("click", () => {
      $("chatDraftPanel").classList.toggle("hidden");
    });

    const syncChat = () => {
      const t = cur(); if (!t) return;
      const splitLines = (v) => v.split("\n").map((x) => x.trim()).filter(Boolean);
      t.chat = {
        enabled: $("fChatEnabled").checked,
        cooldownSec: Math.max(1, parseFloat($("fChatCooldown").value) || 20),
        triggerChance: Math.max(0, Math.min(1, parseFloat($("fChatChance").value) || 0.25)),
        lines: {
          matchStart: splitLines($("fChatMatchStart").value),
          firstKill: splitLines($("fChatFirstKill").value),
          multiKill: splitLines($("fChatMultiKill").value),
          killedByMelee: splitLines($("fChatKilledByMelee").value),
          victory: splitLines($("fChatVictory").value),
        },
      };
      markTemplatesDirty();
    };
    ["fChatEnabled", "fChatCooldown", "fChatChance", "fChatMatchStart", "fChatFirstKill", "fChatMultiKill", "fChatKilledByMelee", "fChatVictory"].forEach((id) => {
      $(id).addEventListener("input", syncChat);
    });
  }

  // ---------------- SHARED PICKER MODAL (BOTS + PROFILE BAGS + SKINS) ----------------

  function configureWeaponMetaBar(show, qualities, years) {
    const bar = $("weaponMetaFilterBar");
    bar.classList.toggle("hidden", !show);
    const qSel = $("weaponQualitySelect");
    const ySel = $("weaponYearSelect");
    qSel.innerHTML = `<option value="all">全部品质</option>`;
    (qualities || []).forEach((qLabel) => {
      const opt = document.createElement("option");
      opt.value = qLabel;
      opt.textContent = qLabel;
      qSel.appendChild(opt);
    });
    ySel.innerHTML = `<option value="all">全部年份</option>`;
    (years || []).forEach((yr) => {
      const opt = document.createElement("option");
      opt.value = yr;
      opt.textContent = yr === "未标注" ? "未标注年份" : `${yr}年`;
      ySel.appendChild(opt);
    });
    qSel.value = "all";
    ySel.value = "all";
  }

  function openBotWeaponModal(loadoutIdx, slotName) {
    state.modalContext = { kind: "botWeapon", loadoutIdx, slotName };
    state.modalTypeFilter = slotName === "secondary" ? "手枪" : (slotName === "melee" ? "近战" : "all");
    $("weaponModalTitle").textContent = `添加武器到 [${slotName === "primary" ? "主武器" : (slotName === "secondary" ? "副武器" : "近战")}]`;
    $("weaponSearchInput").value = "";
    $("btnAddWildcard").classList.remove("hidden");
    $("btnClearSlotChoice").classList.add("hidden");
    configureWeaponMetaBar(true, state.catalogs.weaponQualities, state.catalogs.weaponYears);
    renderModalTypePills(["all", "步枪", "狙击", "机枪", "冲锋", "霰弹", "手枪", "近战", "重武器", "投掷"]);
    renderPickerList();
    $("weaponModal").classList.remove("hidden");
    $("weaponSearchInput").focus();
  }

  function openProfileWeaponModal(bagIndex, slotKey, slotLabel) {
    state.modalContext = { kind: "profileWeapon", bagIndex, slotKey };
    state.modalTypeFilter = "all";
    $("weaponModalTitle").textContent = `背包 ${bagIndex + 1} · 选择 ${slotLabel}`;
    $("weaponSearchInput").value = "";
    $("btnAddWildcard").classList.add("hidden");
    $("btnClearSlotChoice").classList.remove("hidden");
    configureWeaponMetaBar(true, state.profileCatalog?.qualities, state.profileCatalog?.years);
    renderModalTypePills(slotKey === "master" ? ["all", "步枪", "狙击", "冲锋", "机枪", "霰弹"] : []);
    renderPickerList();
    $("weaponModal").classList.remove("hidden");
    $("weaponSearchInput").focus();
  }

  function openProfileRoleModal(bagIndex, roleField) {
    state.modalContext = { kind: "profileRole", bagIndex, roleField };
    state.modalTypeFilter = roleField === "roleTID" ? "风暴" : "雷霆";
    $("weaponModalTitle").textContent = `背包 ${bagIndex + 1} · 选择 ${roleField === "roleTID" ? "风暴联盟 (roleTID)" : "雷霆战警 (roleCTID)"}`;
    $("weaponSearchInput").value = "";
    $("btnAddWildcard").classList.add("hidden");
    $("btnClearSlotChoice").classList.add("hidden");
    configureWeaponMetaBar(false, [], []);
    renderModalTypePills(["all", "风暴", "雷霆"]);
    renderPickerList();
    $("weaponModal").classList.remove("hidden");
    $("weaponSearchInput").focus();
  }

  function openSkinBindWeaponModal() {
    state.modalContext = { kind: "skinBindWeapon" };
    state.modalTypeFilter = "all";
    $("weaponModalTitle").textContent = "第 1 步 / 2：选择要绑定皮肤的武器";
    $("weaponSearchInput").value = "";
    $("btnAddWildcard").classList.add("hidden");
    $("btnClearSlotChoice").classList.add("hidden");
    configureWeaponMetaBar(true, state.profileCatalog?.qualities, state.profileCatalog?.years);
    renderModalTypePills(["all", "步枪", "狙击", "冲锋", "机枪", "霰弹", "手枪", "近战", "高爆手雷"]);
    renderPickerList();
    $("weaponModal").classList.remove("hidden");
    $("weaponSearchInput").focus();
  }

  function openSkinBindSkinModal(weaponStorageId) {
    state.pendingSkinWeaponStorageId = weaponStorageId;
    state.modalContext = { kind: "skinBindSkin", weaponStorageId };
    state.modalTypeFilter = "all";
    const wInfo = state.profileWeaponByStorageId.get(String(weaponStorageId));
    $("weaponModalTitle").textContent = `第 2 步 / 2：为 [${wInfo ? wInfo.name : weaponStorageId}] 选择皮肤`;
    $("weaponSearchInput").value = "";
    $("btnAddWildcard").classList.add("hidden");
    $("btnClearSlotChoice").classList.add("hidden");
    configureWeaponMetaBar(false, [], []);
    renderModalTypePills(["all", "主武器皮肤", "副武器皮肤", "近战皮肤", "投掷皮肤"]);
    renderPickerList();
    $("weaponModal").classList.remove("hidden");
    $("weaponSearchInput").focus();
  }

  function closeWeaponModal() {
    $("weaponModal").classList.add("hidden");
    state.modalContext = null;
  }

  function renderModalTypePills(types) {
    const box = $("weaponTypePills");
    box.innerHTML = "";
    if (!types || types.length === 0) return;
    types.forEach((tp) => {
      const b = document.createElement("button");
      b.type = "button";
      b.className = "pill" + (state.modalTypeFilter === tp ? " active" : "");
      b.textContent = tp === "all" ? "全部类型" : tp;
      b.addEventListener("click", () => {
        state.modalTypeFilter = tp;
        renderModalTypePills(types);
        renderPickerList();
      });
      box.appendChild(b);
    });
  }

  function matchesWeaponMetaFilters(w, qFilter, yFilter) {
    if (qFilter !== "all" && (w.qualityLabel || "其它品质") !== qFilter) return false;
    if (yFilter !== "all") {
      if (yFilter === "未标注") {
        if (w.year) return false;
      } else if ((w.year || "") !== yFilter) {
        return false;
      }
    }
    return true;
  }

  function renderPickerList() {
    const listEl = $("weaponPickerList");
    listEl.innerHTML = "";
    const ctx = state.modalContext;
    if (!ctx) return;

    const q = ($("weaponSearchInput").value || "").trim().toLowerCase();
    const tFilter = state.modalTypeFilter;
    const qFilter = $("weaponQualitySelect").value || "all";
    const yFilter = $("weaponYearSelect").value || "all";
    const MAX_ROWS = 150;
    let totalMatched = 0;
    const filtered = [];

    const pushRow = (item) => {
      totalMatched += 1;
      if (filtered.length < MAX_ROWS) filtered.push(item);
    };

    if (ctx.kind === "botWeapon") {
      for (const w of state.catalogs.weapons || []) {
        if (tFilter !== "all" && w.typeLabel !== tFilter) continue;
        if (!matchesWeaponMetaFilters(w, qFilter, yFilter)) continue;
        if (q && !`${w.name} ${w.displayName} ${w.typeLabel} ${w.qualityLabel || ""} ${w.year || ""}`.toLowerCase().includes(q)) continue;
        pushRow({
          title: w.displayName || w.name,
          code: `[${w.name}]`,
          hoverTitle: w.name,
          badge: w.typeLabel,
          qualityLabel: w.qualityLabel || "",
          year: w.year || "",
          extra: w.skins.length ? `${w.skins.length} 皮肤` : "",
          onPick: () => insertBotWeaponChoice(w.name),
        });
      }
    } else if (ctx.kind === "profileWeapon") {
      const slotSpec = BAG_WEAPON_SLOTS.find((s) => s.key === ctx.slotKey);
      const pool = (state.profileCatalog && state.profileCatalog.weapons[slotSpec.catKey]) || [];
      for (const w of pool) {
        if (tFilter !== "all" && w.typeLabel !== tFilter) continue;
        if (!matchesWeaponMetaFilters(w, qFilter, yFilter)) continue;
        if (q && !`${w.name} ${w.codeName} ${w.tid} ${w.typeLabel}`.toLowerCase().includes(q)) continue;
        pushRow({
          title: w.name,
          code: `[${w.codeName} · tid=${w.tid}]`,
          hoverTitle: `${w.codeName} (storage=${w.storageId})`,
          badge: w.typeLabel,
          qualityLabel: w.qualityLabel || "",
          year: w.year || "",
          extra: "",
          onPick: () => {
            const bag = state.currentProfile.bags[ctx.bagIndex];
            bag[ctx.slotKey] = { storageId: w.storageId, tid: w.tid, codeName: w.codeName };
            markProfileDirty();
            renderProfileBagEditor();
            closeWeaponModal();
          },
        });
      }
    } else if (ctx.kind === "profileRole") {
      const pool = (state.profileCatalog && state.profileCatalog.roles) || [];
      for (const r of pool) {
        if (tFilter === "风暴" && r.group !== 1) continue;
        if (tFilter === "雷霆" && r.group !== 2) continue;
        if (q && !`${r.name} ${r.codeName} ${r.tid}`.toLowerCase().includes(q)) continue;
        const gLabel = r.group === 1 ? "风暴" : (r.group === 2 ? "雷霆" : "通用");
        pushRow({
          title: r.name,
          code: `[${r.codeName} · tid=${r.tid}]`,
          hoverTitle: r.codeName,
          badge: gLabel,
          qualityLabel: "",
          year: "",
          extra: r.subType === 2 ? "翅膀/变体" : "",
          onPick: () => {
            const bag = state.currentProfile.bags[ctx.bagIndex];
            bag[ctx.roleField] = r.tid;
            syncDefaultAvatarFromPreset();
            markProfileDirty();
            renderAvatarPresets();
            renderInventorySection();
            closeWeaponModal();
          },
        });
      }
    } else if (ctx.kind === "skinBindWeapon") {
      const weaponsMap = (state.profileCatalog && state.profileCatalog.weapons) || {};
      const pool = [
        ...(weaponsMap.primary || []),
        ...(weaponsMap.secondary || []),
        ...(weaponsMap.melee || []),
        ...(weaponsMap.bom1 || []),
        ...(weaponsMap.bom2 || []),
        ...(weaponsMap.bom3 || []),
      ];
      for (const w of pool) {
        if (tFilter !== "all" && w.typeLabel !== tFilter) continue;
        if (!matchesWeaponMetaFilters(w, qFilter, yFilter)) continue;
        if (q && !`${w.name} ${w.codeName} ${w.tid} ${w.storageId}`.toLowerCase().includes(q)) continue;
        pushRow({
          title: w.name,
          code: `[${w.codeName} · storage=${w.storageId}]`,
          hoverTitle: w.codeName,
          badge: w.typeLabel,
          qualityLabel: w.qualityLabel || "",
          year: w.year || "",
          extra: "",
          onPick: () => openSkinBindSkinModal(String(w.storageId)),
        });
      }
    } else if (ctx.kind === "skinBindSkin") {
      const pool = (state.profileCatalog && state.profileCatalog.skins) || [];
      for (const sk of pool) {
        if (tFilter !== "all" && sk.slotLabel !== tFilter) continue;
        if (q && !`${sk.name} ${sk.codeName} ${sk.tid} ${sk.storageId}`.toLowerCase().includes(q)) continue;
        pushRow({
          title: sk.name,
          code: `[${sk.codeName} · storage=${sk.storageId}]`,
          hoverTitle: sk.codeName,
          badge: sk.slotLabel,
          qualityLabel: "",
          year: "",
          extra: "",
          onPick: () => {
            if (!state.currentProfile.equippedSkins) state.currentProfile.equippedSkins = {};
            state.currentProfile.equippedSkins[String(ctx.weaponStorageId)] = sk.storageId;
            markProfileDirty();
            renderEquippedSkinsTable();
            closeWeaponModal();
          },
        });
      }
    }

    $("weaponPickerCount").textContent = totalMatched > MAX_ROWS
      ? `匹配 ${totalMatched} 项（当前显示前 ${MAX_ROWS} 项，请用筛选缩小范围）`
      : `共匹配 ${totalMatched} 项`;

    if (filtered.length === 0) {
      const empty = document.createElement("div");
      empty.className = "hint";
      empty.textContent = "未匹配到符合条件的条目，请更换关键词或切换筛选标签。";
      listEl.appendChild(empty);
      return;
    }

    filtered.forEach((item) => {
      const row = document.createElement("div");
      row.className = "weapon-row";
      if (item.hoverTitle) row.title = item.hoverTitle;
      const left = document.createElement("div");
      const title = document.createElement("strong");
      title.textContent = item.title;
      const code = document.createElement("span");
      code.className = "muted mono";
      code.textContent = ` ${item.code}`;
      left.append(title, code);

      const right = document.createElement("div");
      right.className = "inline-controls";
      if (item.extra) {
        const ex = document.createElement("span");
        ex.className = "muted";
        ex.textContent = item.extra;
        right.appendChild(ex);
      }
      if (item.qualityLabel) {
        const qb = document.createElement("span");
        qb.className = "badge badge-quality";
        qb.textContent = item.qualityLabel;
        right.appendChild(qb);
      }
      if (item.year) {
        const yb = document.createElement("span");
        yb.className = "badge badge-year";
        yb.textContent = `${item.year}年`;
        right.appendChild(yb);
      }
      const badge = document.createElement("span");
      badge.className = "badge badge-info";
      badge.textContent = item.badge;
      right.appendChild(badge);

      row.append(left, right);
      row.addEventListener("click", item.onPick);
      listEl.appendChild(row);
    });
  }

  function insertBotWeaponChoice(weaponName) {
    const ctx = state.modalContext;
    const tpl = (state.templatesDoc.templates || [])[state.selectedTplIdx];
    if (!ctx || ctx.kind !== "botWeapon" || !tpl) return;
    const lo = tpl.loadouts[ctx.loadoutIdx];
    if (!lo[ctx.slotName]) lo[ctx.slotName] = [];
    lo[ctx.slotName].push({ weapon: weaponName, skin: "" });
    markTemplatesDirty();
    renderLoadouts(tpl);
    closeWeaponModal();
  }

  // ---------------- TAB 2: MATCH OVERRIDES & ROSTERS ----------------

  function renderMatchTab() {
    const ov = state.overridesDoc;
    $("fOvBotMode").value = ov.bot_mode || "auto";
    $("fOvBotDiff").value = ["easy", "normal", "hard"].includes(ov.bot_difficulty) ? ov.bot_difficulty : "normal";

    renderModeCountsTable();
    renderByRaceTypeRules();
    renderRosterControls();
    renderDebugAndLearning();
    updateDifficultyPlaceholders();
  }

  function renderModeCountsTable() {
    const counts = state.overridesDoc.mode_bot_counts || {};
    const body = $("modeCountsBody");
    body.innerHTML = "";

    MODE_COUNT_ROWS.forEach((spec) => {
      if (!counts[spec.key]) {
        counts[spec.key] = spec.isFfa ? { enabled: false, total_bot_count: 15 } : { enabled: false, ally_bot_count: 3, enemy_bot_count: 4 };
      }
      const rule = counts[spec.key];
      const tr = document.createElement("tr");

      const tdName = document.createElement("td");
      tdName.textContent = spec.label;

      const tdEn = document.createElement("td");
      const chk = document.createElement("input");
      chk.type = "checkbox";
      chk.checked = !!rule.enabled;
      chk.addEventListener("change", () => {
        rule.enabled = chk.checked;
        markOverridesDirty();
      });
      tdEn.appendChild(chk);

      const tdA = document.createElement("td");
      const tdB = document.createElement("td");
      if (spec.isFfa) {
        const tot = document.createElement("input");
        tot.type = "number"; tot.min = "0"; tot.max = "31"; tot.style.width = "84px";
        tot.value = rule.total_bot_count ?? 15;
        tot.addEventListener("input", () => {
          rule.total_bot_count = Math.max(0, Math.min(31, parseInt(tot.value || "0", 10)));
          markOverridesDirty();
        });
        tdA.appendChild(tot);
        tdB.textContent = "— (个人战无友方)";
      } else {
        const ally = document.createElement("input");
        ally.type = "number"; ally.min = "0"; ally.max = "31"; ally.style.width = "84px";
        ally.value = rule.ally_bot_count ?? 3;
        ally.addEventListener("input", () => {
          rule.ally_bot_count = Math.max(0, Math.min(31, parseInt(ally.value || "0", 10)));
          markOverridesDirty();
        });
        const enemy = document.createElement("input");
        enemy.type = "number"; enemy.min = "0"; enemy.max = "31"; enemy.style.width = "84px";
        enemy.value = rule.enemy_bot_count ?? 4;
        enemy.addEventListener("input", () => {
          rule.enemy_bot_count = Math.max(0, Math.min(31, parseInt(enemy.value || "0", 10)));
          markOverridesDirty();
        });
        tdA.appendChild(ally);
        tdB.appendChild(enemy);
      }

      const tdDesc = document.createElement("td");
      tdDesc.className = "muted";
      tdDesc.textContent = spec.desc;

      tr.append(tdName, tdEn, tdA, tdB, tdDesc);
      body.appendChild(tr);
    });
  }

  function renderByRaceTypeRules() {
    const byRt = (state.overridesDoc.mode_bot_counts || {}).by_race_type || {};
    const wrap = $("byRaceTypeList");
    wrap.innerHTML = "";
    Object.keys(byRt).sort((a, b) => Number(a) - Number(b)).forEach((rt) => {
      const rule = byRt[rt];
      const row = document.createElement("div");
      row.className = "inline-controls card sub-card";

      const badge = document.createElement("span");
      badge.className = "badge badge-info";
      badge.textContent = `race_type = ${rt}`;

      const chkLabel = document.createElement("label");
      chkLabel.className = "switch-inline";
      const chk = document.createElement("input");
      chk.type = "checkbox";
      chk.checked = !!rule.enabled;
      chk.addEventListener("change", () => { rule.enabled = chk.checked; markOverridesDirty(); });
      chkLabel.append(chk, " 启用");

      const ally = document.createElement("input");
      ally.type = "number"; ally.min = "0"; ally.max = "31"; ally.style.width = "76px";
      ally.value = rule.ally_bot_count ?? 3;
      ally.addEventListener("input", () => { rule.ally_bot_count = Math.max(0, Math.min(31, parseInt(ally.value || "0", 10))); markOverridesDirty(); });

      const enemy = document.createElement("input");
      enemy.type = "number"; enemy.min = "0"; enemy.max = "31"; enemy.style.width = "76px";
      enemy.value = rule.enemy_bot_count ?? 4;
      enemy.addEventListener("input", () => { rule.enemy_bot_count = Math.max(0, Math.min(31, parseInt(enemy.value || "0", 10))); markOverridesDirty(); });

      const del = document.createElement("button");
      del.className = "btn btn-danger btn-sm";
      del.textContent = "删除";
      del.addEventListener("click", () => {
        delete byRt[rt];
        markOverridesDirty();
        renderByRaceTypeRules();
      });

      row.append(badge, chkLabel, "友方:", ally, "敌方:", enemy, del);
      wrap.appendChild(row);
    });
  }

  function renderRosterControls() {
    const rosterCfg = state.overridesDoc.roster || {};
    $("fRosterMode").value = rosterCfg.selection_mode || "weighted_random";
    $("fGlobalRerollEnabled").value = rosterCfg.global_reroll_on_respawn === null || rosterCfg.global_reroll_on_respawn === undefined
      ? "null"
      : String(rosterCfg.global_reroll_on_respawn);
    $("fGlobalRerollChance").value = rosterCfg.global_reroll_chance ?? "";

    const sel = $("fActiveRosterId");
    sel.innerHTML = "";
    const noneOpt = document.createElement("option");
    noneOpt.value = "";
    noneOpt.textContent = "（未选择预设）";
    sel.appendChild(noneOpt);
    (state.templatesDoc.rosters || []).forEach((r) => {
      const opt = document.createElement("option");
      opt.value = r.id;
      opt.textContent = `${r.name} [${r.id}]`;
      sel.appendChild(opt);
    });
    sel.value = rosterCfg.active_roster_id || "";

    const ed = $("rostersEditor");
    ed.innerHTML = "";
    const allTemplates = state.templatesDoc.templates || [];
    (state.templatesDoc.rosters || []).forEach((r, ridx) => {
      const box = document.createElement("div");
      box.className = "loadout-box";
      const top = document.createElement("div");
      top.className = "grid-3";

      const idIn = document.createElement("input");
      idIn.type = "text"; idIn.value = r.id; idIn.placeholder = "预设 ID";
      idIn.addEventListener("input", () => { r.id = idIn.value.trim(); markTemplatesDirty(); });

      const nameIn = document.createElement("input");
      nameIn.type = "text"; nameIn.value = r.name; nameIn.placeholder = "预设名称";
      nameIn.addEventListener("input", () => { r.name = nameIn.value; markTemplatesDirty(); });

      const descIn = document.createElement("input");
      descIn.type = "text"; descIn.value = r.description || ""; descIn.placeholder = "说明";
      descIn.addEventListener("input", () => { r.description = descIn.value; markTemplatesDirty(); });

      top.append(idIn, nameIn, descIn);
      box.appendChild(top);

      const slotsGrid = document.createElement("div");
      slotsGrid.className = "grid-3 mt-sm";
      [
        { key: "team1TemplateIds", title: "风暴 (team1) 模板顺序" },
        { key: "team2TemplateIds", title: "雷霆 (team2) 模板顺序" },
        { key: "ffaTemplateIds", title: "个人战 (FFA) 模板顺序" },
      ].forEach(({ key, title }) => {
        const col = document.createElement("div");
        const h = document.createElement("div");
        h.className = "muted";
        h.textContent = title;
        col.appendChild(h);

        const listDiv = document.createElement("div");
        listDiv.className = "chip-grid mt-xs";
        (r[key] || []).forEach((tid, tidIdx) => {
          const found = allTemplates.find((t) => t.id === tid);
          const chip = document.createElement("button");
          chip.type = "button";
          chip.className = "chip selected";
          chip.title = "点击移除此位置";
          chip.textContent = `${tidIdx + 1}. ${found ? found.name : tid} ×`;
          chip.addEventListener("click", () => {
            r[key].splice(tidIdx, 1);
            markTemplatesDirty();
            renderRosterControls();
          });
          listDiv.appendChild(chip);
        });
        col.appendChild(listDiv);

        const addWrap = document.createElement("div");
        addWrap.className = "inline-controls mt-xs";
        const addSel = document.createElement("select");
        allTemplates.forEach((t) => {
          const o = document.createElement("option");
          o.value = t.id;
          o.textContent = `${t.name} [${t.id}]`;
          addSel.appendChild(o);
        });
        const addBtn = document.createElement("button");
        addBtn.className = "btn btn-sm";
        addBtn.textContent = "+ 加入";
        addBtn.addEventListener("click", () => {
          if (!addSel.value) return;
          if (!r[key]) r[key] = [];
          r[key].push(addSel.value);
          markTemplatesDirty();
          renderRosterControls();
        });
        addWrap.append(addSel, addBtn);
        col.appendChild(addWrap);
        slotsGrid.appendChild(col);
      });
      box.appendChild(slotsGrid);

      const foot = document.createElement("div");
      foot.className = "btn-row mt-sm";
      const saveRostersBtn = document.createElement("button");
      saveRostersBtn.className = "btn btn-success btn-sm";
      saveRostersBtn.textContent = "保存预设到 bot_templates.json";
      saveRostersBtn.addEventListener("click", saveTemplatesDoc);
      const delRosterBtn = document.createElement("button");
      delRosterBtn.className = "btn btn-danger btn-sm";
      delRosterBtn.textContent = "删除预设";
      delRosterBtn.addEventListener("click", () => {
        state.templatesDoc.rosters.splice(ridx, 1);
        markTemplatesDirty();
        renderRosterControls();
      });
      foot.append(saveRostersBtn, delRosterBtn);
      box.appendChild(foot);

      ed.appendChild(box);
    });
  }

  function renderDebugAndLearning() {
    const dbg = state.overridesDoc.debug || {};
    $("fDebugUnlimitedBag").checked = !!dbg.unlimited_bag;
    $("fDebugCelebrationSec").value = dbg.match_over_celebration_sec ?? 12.0;

    const learn = state.overridesDoc.learning || {};
    $("fLearnEnabled").checked = !!learn.enabled;
    $("fLearnPersist").checked = !!learn.persist_across_matches;
  }

  function markOverridesDirty() {
    state.dirtyOverrides = true;
    updateDirtyBadge();
  }

  function applyMatchPreset(key) {
    const counts = state.overridesDoc.mode_bot_counts;
    if (key === "ffa15") {
      counts.ffa = { enabled: true, total_bot_count: 15 };
      showToast("已设置 personal/FFA 为 15 Bot（1v15），请点击保存生效");
    } else {
      const [a, e] = key.split("v").map((n) => parseInt(n, 10));
      counts.tdm = { enabled: true, ally_bot_count: a, enemy_bot_count: e };
      showToast(`已设置团队竞技为 ${a} 友方 vs ${e} 敌方，请点击保存生效`);
    }
    markOverridesDirty();
    renderModeCountsTable();
  }

  // ---------------- TAB 3: PLAYER ACCOUNTS & PROFILE EDITOR (Step C.2) ----------------

  function markProfileDirty() {
    state.dirtyProfile = true;
    updateDirtyBadge();
  }

  async function initProfileTab() {
    try {
      const [cat, idx, invMeta] = await Promise.all([
        apiGet("/api/profile/catalog"),
        apiGet("/api/profiles"),
        apiGet("/api/inventory/meta"),
      ]);
      state.profileCatalog = cat;
      state.inventoryMeta = invMeta;
      state.profileWeaponByStorageId.clear();
      Object.values(cat.weapons || {}).forEach((arr) => {
        (arr || []).forEach((w) => state.profileWeaponByStorageId.set(String(w.storageId), w));
      });
      state.profileSkinByStorageId.clear();
      (cat.skins || []).forEach((sk) => state.profileSkinByStorageId.set(String(sk.storageId), sk));
      state.profileRoleByTid.clear();
      (cat.roles || []).forEach((r) => {
        const key = Number(r.tid);
        const prev = state.profileRoleByTid.get(key);
        if (!prev || r.subType === 1) state.profileRoleByTid.set(key, r);
      });

      populateInventoryFilterSelects();

      const totalW = Object.values(cat.weapons || {}).reduce((acc, a) => acc + (a ? a.length : 0), 0);
      $("profCatalogStatus").textContent = `大厅目录就绪：武器 ${totalW} / 角色 ${(cat.roles || []).length} / 皮肤 ${(cat.skins || []).length} · 总仓库物品 ${invMeta.total || 0}`;
      state.profilesIndex = idx;
      renderAccountsBar();
      const toSelect = state.selectedAccountId || idx.activeAccountId || (idx.accounts[0] && idx.accounts[0].id);
      if (toSelect) await selectProfileAccount(toSelect);
    } catch (err) {
      $("profCatalogStatus").textContent = `目录加载失败: ${err.message}`;
      showToast(`加载玩家账号目录失败: ${err.message}`, true);
    }
  }

  function populateInventoryFilterSelects() {
    const meta = state.inventoryMeta;
    if (!meta) return;
    const ownedCat = $("invOwnedCatFilter");
    ownedCat.innerHTML = `<option value="all">全部分类</option>`;
    (meta.categories || []).forEach((c) => {
      const opt = document.createElement("option");
      opt.value = c.id;
      opt.textContent = `${c.label} (${c.count})`;
      ownedCat.appendChild(opt);
    });

    const ownedQ = $("invOwnedQualityFilter");
    const pickQ = $("invPickerQuality");
    [ownedQ, pickQ].forEach((sel) => {
      sel.innerHTML = `<option value="all">全部品质</option>`;
      (meta.qualities || []).forEach((qLabel) => {
        const opt = document.createElement("option");
        opt.value = qLabel;
        opt.textContent = qLabel;
        sel.appendChild(opt);
      });
    });

    const subSel = $("invPickerSub");
    subSel.innerHTML = `<option value="all">全部主武器枪种</option>`;
    (meta.primarySubTypes || []).forEach((s) => {
      const opt = document.createElement("option");
      opt.value = s;
      opt.textContent = s;
      subSel.appendChild(opt);
    });

    const yearSel = $("invPickerYear");
    yearSel.innerHTML = `<option value="all">全部年份</option>`;
    (meta.years || []).forEach((yr) => {
      const opt = document.createElement("option");
      opt.value = yr;
      opt.textContent = yr === "未标注" ? "未标注年份" : `${yr}年`;
      yearSel.appendChild(opt);
    });
  }

  function getEquippedStorageIds(prof) {
    const set = new Set();
    if (!prof) return set;
    if (prof.defaultAvatar) set.add(String(20000000 + Number(prof.defaultAvatar)));
    (prof.bags || []).forEach((bag) => {
      if (bag.roleTID) set.add(String(20000000 + Number(bag.roleTID)));
      if (bag.roleCTID) set.add(String(20000000 + Number(bag.roleCTID)));
      BAG_WEAPON_SLOTS.forEach((sl) => {
        const v = bag[sl.key];
        if (v && v.storageId) set.add(String(Math.round(Number(v.storageId))));
      });
    });
    Object.entries(prof.equippedSkins || {}).forEach(([wSid, sSid]) => {
      if (Number(wSid) > 0) set.add(String(wSid));
      if (Number(sSid) > 0) set.add(String(sSid));
    });
    return set;
  }

  async function resolveAccountInventoryIds(prof) {
    if (!prof) return;
    const needed = new Set([
      ...Object.keys(prof.storageAmounts || {}),
      ...Array.from(getEquippedStorageIds(prof)),
    ]);
    const missing = Array.from(needed).filter((sid) => !state.inventoryResolvedBySid.has(String(sid)));
    if (missing.length === 0) return;
    try {
      const res = await apiSend("POST", "/api/inventory/resolve", { storageIds: missing });
      Object.entries(res.items || {}).forEach(([k, item]) => {
        state.inventoryResolvedBySid.set(String(k), item);
      });
    } catch (_) {
      // Non-fatal fallback; unmapped IDs display raw storageId
    }
  }

  async function refreshProfilesIndex() {
    const idx = await apiGet("/api/profiles");
    state.profilesIndex = idx;
    renderAccountsBar();
  }

  function renderAccountsBar() {
    const bar = $("accountsBar");
    bar.innerHTML = "";
    (state.profilesIndex.accounts || []).forEach((acc) => {
      const pill = document.createElement("div");
      pill.className = "account-pill"
        + (acc.id === state.selectedAccountId ? " selected" : "")
        + (acc.isActive ? " active-acc" : "");

      const top = document.createElement("div");
      top.className = "row-between";
      const nameSpan = document.createElement("strong");
      nameSpan.textContent = acc.label || acc.playerName;
      top.appendChild(nameSpan);
      if (acc.isActive) {
        const badge = document.createElement("span");
        badge.className = "badge badge-ok";
        badge.textContent = "活跃";
        top.appendChild(badge);
      }

      const sub = document.createElement("div");
      sub.className = "muted";
      sub.textContent = `${acc.playerName} · Lv.${acc.lv} VIP${acc.vipLv} [${acc.id}]`;

      pill.append(top, sub);
      pill.addEventListener("click", () => selectProfileAccount(acc.id));
      bar.appendChild(pill);
    });
  }

  async function selectProfileAccount(accountId) {
    try {
      const detail = await apiGet(`/api/profiles/${encodeURIComponent(accountId)}`);
      state.selectedAccountId = detail.account.id;
      state.selectedAccountLabel = detail.account.label;
      state.currentProfile = detail.profile;
      state.activeBagTab = Math.max(0, Math.min(4, Number(detail.profile.selectedBagIndex || 0)));
      state.invOwnedPage = 1;
      state.dirtyProfile = false;
      updateDirtyBadge();
      renderAccountsBar();
      await resolveAccountInventoryIds(detail.profile);
      renderProfileEditor(detail.account);
    } catch (err) {
      showToast(`读取账号失败: ${err.message}`, true);
    }
  }

  function renderProfileEditor(accMeta) {
    const prof = state.currentProfile;
    $("profileEditorWrap").classList.toggle("hidden", !prof);
    if (!prof) return;

    $("profAccountMeta").textContent = `${accMeta.id}${accMeta.isActive ? " (当前活跃 · 同步写入 user_profile.json)" : " (离线库存账号)"}`;
    $("btnActivateProfile").disabled = !!accMeta.isActive;
    $("btnDeleteProfile").disabled = !!accMeta.isActive;

    $("pLabel").value = state.selectedAccountLabel || "";
    $("pPlayerName").value = prof.playerName || "";
    $("pTeam").value = String(prof.team === 2 ? 2 : 1);
    $("pLv").value = prof.lv ?? 1;
    $("pVipLv").value = prof.vipLv ?? 0;
    $("pClanId").value = prof.clanId ?? 0;
    $("pClanName").value = prof.clanName || "";
    $("pGold").value = prof.gold ?? 0;
    $("pGp").value = prof.gp ?? 0;
    $("pGift").value = prof.gift ?? 0;
    $("pReputation").value = prof.reputationScore ?? 100;
    $("pSprayId").value = prof.sprayId ?? 100;
    $("pTitle").value = prof.equippedTitle || "";

    const icons = prof.killIcons || ["defaultkill", "headshot", "knifekill", "wallkill"];
    $("pKillIcon0").value = icons[0] || "";
    $("pKillIcon1").value = icons[1] || "";
    $("pKillIcon2").value = icons[2] || "";
    $("pKillIcon3").value = icons[3] || "";

    renderAvatarPresets();
    renderProfileBagTabs();
    renderProfileBagEditor();
    renderInventorySection();
    renderEquippedSkinsTable();
    renderAdvancedProfileJson();
  }

  function getFilteredOwnedInventoryRows() {
    const prof = state.currentProfile;
    if (!prof) return [];
    const amounts = prof.storageAmounts || {};
    const equippedSet = getEquippedStorageIds(prof);
    const q = ($("invOwnedSearch").value || "").trim().toLowerCase();
    const catF = $("invOwnedCatFilter").value || "all";
    const qualF = $("invOwnedQualityFilter").value || "all";

    const rows = [];
    Object.entries(amounts).forEach(([sid, rawQty]) => {
      const qty = Number(rawQty);
      if (prof.customInventoryOnly && qty <= 0) return;
      const meta = state.inventoryResolvedBySid.get(String(sid));
      const item = meta || {
        storageId: Number(sid),
        tid: Number(sid),
        name: `未识别物品 #${sid}`,
        codeName: "",
        category: "other",
        categoryLabel: "未分类",
        subLabel: "-",
        qualityLabel: "",
        year: "",
        t: 0,
      };
      if (catF !== "all" && item.category !== catF) return;
      if (qualF !== "all" && item.qualityLabel !== qualF) return;
      if (q && !`${item.name} ${item.codeName} ${item.tid} ${sid}`.toLowerCase().includes(q)) return;
      rows.push({
        sid: String(sid),
        qty,
        item,
        equipped: equippedSet.has(String(sid)),
      });
    });

    rows.sort((a, b) => {
      const ta = a.item.t || 99;
      const tb = b.item.t || 99;
      if (ta !== tb) return ta - tb;
      return String(a.item.name).localeCompare(String(b.item.name), "zh");
    });
    return rows;
  }

  function renderInventorySection() {
    const prof = state.currentProfile;
    if (!prof) return;
    const customMode = !!prof.customInventoryOnly;
    $("pInvModeCustom").checked = customMode;
    $("pInvModeFull").checked = !customMode;
    const badge = $("pInvModeBadge");
    badge.textContent = customMode ? "当前：自定义干净仓库" : "当前：官方全物品仓库";
    badge.className = "badge " + (customMode ? "badge-ok" : "badge-info");

    const amounts = prof.storageAmounts || {};
    const customCount = Object.values(amounts).filter((v) => Number(v) > 0).length;
    const equippedCount = getEquippedStorageIds(prof).size;
    const catSummary = {};
    Object.entries(amounts).forEach(([sid, rawQty]) => {
      if (customMode && Number(rawQty) <= 0) return;
      const meta = state.inventoryResolvedBySid.get(String(sid));
      const lbl = meta ? meta.categoryLabel : "其它";
      catSummary[lbl] = (catSummary[lbl] || 0) + 1;
    });
    const catText = Object.entries(catSummary).map(([k, v]) => `${k} ${v}`).join(" · ");
    $("pInvCountsText").textContent = customMode
      ? `自定义库存 ${customCount} 种${catText ? ` (${catText})` : ""} · 5背包与已绑定皮肤自动保底 ${equippedCount} 种`
      : `全物品仓库数量覆写 ${Object.keys(amounts).length} 条（填 0 可单独隐藏，设为“自定义干净仓库”则只保留下方物品）`;

    const allFiltered = getFilteredOwnedInventoryRows();
    const pageSize = 80;
    const totalPages = Math.max(1, Math.ceil(allFiltered.length / pageSize));
    state.invOwnedPage = Math.max(1, Math.min(totalPages, state.invOwnedPage || 1));
    const start = (state.invOwnedPage - 1) * pageSize;
    const pageRows = allFiltered.slice(start, start + pageSize);

    const tbody = $("invOwnedTableBody");
    tbody.innerHTML = "";
    if (pageRows.length === 0) {
      const tr = document.createElement("tr");
      const td = document.createElement("td");
      td.colSpan = 5;
      td.className = "muted";
      td.textContent = customCount === 0
        ? "当前自定义库存为空（点击“+ 添加物品到仓库”挑选心仪枪械/角色，或点击“导入当前5背包装备”）。"
        : "没有符合筛选条件的库存物品。";
      tr.appendChild(td);
      tbody.appendChild(tr);
    } else {
      pageRows.forEach(({ sid, qty, item, equipped }) => {
        const tr = document.createElement("tr");

        const tdName = document.createElement("td");
        tdName.title = `${item.codeName || "-"} | storageId=${sid}`;
        const strong = document.createElement("strong");
        strong.textContent = item.name;
        tdName.appendChild(strong);
        if (equipped) {
          const eb = document.createElement("span");
          eb.className = "badge badge-ok";
          eb.style.marginLeft = "6px";
          eb.textContent = "背包装备中";
          tdName.appendChild(eb);
        }

        const tdCat = document.createElement("td");
        tdCat.textContent = item.subLabel && item.subLabel !== item.categoryLabel
          ? `${item.categoryLabel} / ${item.subLabel}`
          : item.categoryLabel;

        const tdMeta = document.createElement("td");
        if (item.qualityLabel) {
          const qb = document.createElement("span");
          qb.className = "badge badge-quality";
          qb.textContent = item.qualityLabel;
          tdMeta.appendChild(qb);
        }
        if (item.year) {
          const yb = document.createElement("span");
          yb.className = "badge badge-year";
          yb.style.marginLeft = "4px";
          yb.textContent = `${item.year}年`;
          tdMeta.appendChild(yb);
        }
        if (!item.qualityLabel && !item.year) tdMeta.textContent = "-";

        const tdQty = document.createElement("td");
        const qtyInp = document.createElement("input");
        qtyInp.type = "number";
        qtyInp.className = "qty-input";
        qtyInp.min = customMode ? "1" : "0";
        qtyInp.max = "999999";
        qtyInp.value = String(qty);
        qtyInp.addEventListener("change", () => {
          const val = Math.max(0, Math.min(999999, parseInt(qtyInp.value, 10) || 0));
          if (!prof.storageAmounts) prof.storageAmounts = {};
          if (customMode && val <= 0) {
            delete prof.storageAmounts[sid];
          } else {
            prof.storageAmounts[sid] = val;
          }
          markProfileDirty();
          renderInventorySection();
        });
        tdQty.appendChild(qtyInp);

        const tdOp = document.createElement("td");
        const delBtn = document.createElement("button");
        delBtn.type = "button";
        delBtn.className = "btn btn-sm btn-danger";
        delBtn.textContent = customMode ? "移除" : "隐藏/删除";
        delBtn.addEventListener("click", () => {
          if (!prof.storageAmounts) return;
          if (customMode) {
            delete prof.storageAmounts[sid];
          } else {
            prof.storageAmounts[sid] = 0;
          }
          markProfileDirty();
          renderInventorySection();
        });
        tdOp.appendChild(delBtn);

        tr.append(tdName, tdCat, tdMeta, tdQty, tdOp);
        tbody.appendChild(tr);
      });
    }

    $("invOwnedSummary").textContent = `显示 ${allFiltered.length} 项`;
    $("invOwnedPageInfo").textContent = `第 ${state.invOwnedPage} / ${totalPages} 页`;
    $("btnInvOwnedPrev").disabled = state.invOwnedPage <= 1;
    $("btnInvOwnedNext").disabled = state.invOwnedPage >= totalPages;
  }

  function openInventoryModal() {
    if (!state.currentProfile) return;
    state.invPickerPage = 1;
    $("invPickerSearch").value = "";
    renderInventoryCatPills();
    updateInvPickerWeaponFiltersVisibility();
    $("inventoryModal").classList.remove("hidden");
    fetchInventoryPickerPage();
    $("invPickerSearch").focus();
  }

  function closeInventoryModal() {
    $("inventoryModal").classList.add("hidden");
  }

  function updateInvPickerWeaponFiltersVisibility() {
    const cat = state.invPickerCat;
    const isPrimary = cat === "primary";
    const meta = (state.inventoryMeta?.categories || []).find((c) => c.id === cat);
    const isWeaponLike = cat === "all" || (meta && meta.isWeapon);
    $("invPickerSub").classList.toggle("hidden", !isPrimary);
    if (!isPrimary) $("invPickerSub").value = "all";
    $("invPickerQuality").classList.toggle("hidden", !isWeaponLike);
    $("invPickerYear").classList.toggle("hidden", !isWeaponLike);
    if (!isWeaponLike) {
      $("invPickerQuality").value = "all";
      $("invPickerYear").value = "all";
    }
  }

  function renderInventoryCatPills() {
    const box = $("invPickerCatPills");
    box.innerHTML = "";
    const meta = state.inventoryMeta;
    const pills = [{ id: "all", label: `全部 (${meta?.total || 0})` }];
    (meta?.categories || []).forEach((c) => {
      pills.push({ id: c.id, label: `${c.label} (${c.count})` });
    });
    pills.forEach((p) => {
      const b = document.createElement("button");
      b.type = "button";
      b.className = "pill" + (state.invPickerCat === p.id ? " active" : "");
      b.textContent = p.label;
      b.addEventListener("click", () => {
        state.invPickerCat = p.id;
        state.invPickerPage = 1;
        renderInventoryCatPills();
        updateInvPickerWeaponFiltersVisibility();
        fetchInventoryPickerPage();
      });
      box.appendChild(b);
    });
  }

  async function fetchInventoryPickerPage() {
    const listEl = $("invPickerList");
    listEl.innerHTML = `<div class="muted">正在检索仓库目录...</div>`;
    try {
      const params = new URLSearchParams({
        cat: state.invPickerCat || "all",
        sub: $("invPickerSub").value || "all",
        quality: $("invPickerQuality").value || "all",
        year: $("invPickerYear").value || "all",
        q: ($("invPickerSearch").value || "").trim(),
        page: String(state.invPickerPage || 1),
        pageSize: "60",
      });
      const res = await apiGet(`/api/inventory/search?${params.toString()}`);
      state.invPickerResults = res;
      (res.items || []).forEach((it) => {
        state.inventoryResolvedBySid.set(String(it.storageId), it);
      });
      renderInventoryPickerList();
    } catch (err) {
      listEl.innerHTML = `<div class="hint">检索失败: ${err.message}</div>`;
    }
  }

  function addItemToInventory(item, qty) {
    const prof = state.currentProfile;
    if (!prof) return;
    if (!prof.storageAmounts) prof.storageAmounts = {};
    const sid = String(item.storageId);
    state.inventoryResolvedBySid.set(sid, item);
    prof.storageAmounts[sid] = Math.max(1, Math.min(999999, Number(qty) || item.defaultAmount || 1));
    markProfileDirty();
    renderInventorySection();
  }

  function removeItemFromInventory(sid) {
    const prof = state.currentProfile;
    if (!prof || !prof.storageAmounts) return;
    if (prof.customInventoryOnly) delete prof.storageAmounts[String(sid)];
    else prof.storageAmounts[String(sid)] = 0;
    markProfileDirty();
    renderInventorySection();
  }

  function renderInventoryPickerList() {
    const listEl = $("invPickerList");
    listEl.innerHTML = "";
    const res = state.invPickerResults;
    if (!res) return;

    const total = res.total || 0;
    const totalPages = Math.max(1, Math.ceil(total / (res.pageSize || 60)));
    $("invPickerCount").textContent = `共找到 ${total} 件物品`;
    $("invPickerPageInfo").textContent = `第 ${res.page} / ${totalPages} 页`;
    $("btnInvPickerPrev").disabled = res.page <= 1;
    $("btnInvPickerNext").disabled = res.page >= totalPages;

    const prof = state.currentProfile;
    const amounts = (prof && prof.storageAmounts) || {};
    const items = res.items || [];
    if (items.length === 0) {
      listEl.innerHTML = `<div class="hint">当前筛选条件下没有物品，请更换分类或关键词。</div>`;
      return;
    }

    items.forEach((item) => {
      const sid = String(item.storageId);
      const ownedQty = amounts[sid];
      const isOwned = ownedQty !== undefined && Number(ownedQty) > 0;

      const row = document.createElement("div");
      row.className = "inv-picker-row" + (isOwned ? " inv-row-owned" : "");
      row.title = `代号: ${item.codeName || "-"} | TID: ${item.tid} | storageId: ${sid}`;

      const left = document.createElement("div");
      const title = document.createElement("strong");
      title.textContent = item.name;
      const code = document.createElement("span");
      code.className = "muted mono";
      code.textContent = ` [${item.codeName || item.tid}]`;
      left.append(title, code);

      const right = document.createElement("div");
      right.className = "inline-controls";
      if (item.qualityLabel) {
        const qb = document.createElement("span");
        qb.className = "badge badge-quality";
        qb.textContent = item.qualityLabel;
        right.appendChild(qb);
      }
      if (item.year) {
        const yb = document.createElement("span");
        yb.className = "badge badge-year";
        yb.textContent = `${item.year}年`;
        right.appendChild(yb);
      }
      const catBadge = document.createElement("span");
      catBadge.className = "badge badge-info";
      catBadge.textContent = item.subLabel && item.subLabel !== item.categoryLabel
        ? `${item.categoryLabel}·${item.subLabel}`
        : item.categoryLabel;
      right.appendChild(catBadge);

      if (isOwned) {
        const ob = document.createElement("span");
        ob.className = "badge badge-ok";
        ob.textContent = `已入库 ×${ownedQty}`;
        right.appendChild(ob);
      }

      const qtyInputVal = () => Math.max(1, Math.min(999999, parseInt($("invPickerQty").value, 10) || item.defaultAmount || 1));

      if (isOwned) {
        const remBtn = document.createElement("button");
        remBtn.type = "button";
        remBtn.className = "btn btn-sm btn-danger";
        remBtn.textContent = "移除";
        remBtn.addEventListener("click", () => {
          removeItemFromInventory(sid);
          renderInventoryPickerList();
        });
        right.appendChild(remBtn);
      } else {
        const addBtn = document.createElement("button");
        addBtn.type = "button";
        addBtn.className = "btn btn-sm btn-primary";
        addBtn.textContent = "+ 添加";
        addBtn.addEventListener("click", () => {
          addItemToInventory(item, qtyInputVal());
          renderInventoryPickerList();
        });
        right.appendChild(addBtn);
      }

      row.append(left, right);
      listEl.appendChild(row);
    });
  }

  function syncDefaultAvatarFromPreset() {
    const prof = state.currentProfile;
    if (!prof || !Array.isArray(prof.bags) || prof.bags.length === 0) return;
    const presetIdx = Math.max(0, Math.min(1, Number(prof.selectedAvatarBagIndex || 0)));
    prof.selectedAvatarBagIndex = presetIdx;
    const bag = prof.bags[presetIdx] || prof.bags[0];
    const targetTid = Number(prof.team === 2 ? bag.roleCTID : bag.roleTID) || 0;
    if (targetTid > 0) {
      prof.defaultAvatar = targetTid;
      const role = state.profileRoleByTid.get(targetTid);
      if (role && role.codeName) prof.defaultCareer = role.codeName;
    }
  }

  function renderAvatarPresets() {
    const prof = state.currentProfile;
    const grid = $("avatarPresetsGrid");
    if (!prof || !grid) return;
    grid.innerHTML = "";
    const activeIdx = Math.max(0, Math.min(1, Number(prof.selectedAvatarBagIndex || 0)));
    $("pAvatarPresetBadge").textContent = `当前出战：配置${activeIdx === 0 ? "一" : "二"}`;

    [0, 1].forEach((idx) => {
      const bag = (prof.bags || [])[idx];
      if (!bag) return;
      const isActive = idx === activeIdx;
      const box = document.createElement("div");
      box.className = "card sub-card stack-sm" + (isActive ? " inv-row-owned" : "");

      const head = document.createElement("div");
      head.className = "row-between";
      const title = document.createElement("strong");
      title.textContent = `配置${idx === 0 ? "一" : "二"}`;
      const rightHead = document.createElement("div");
      rightHead.className = "inline-controls";
      if (isActive) {
        const badge = document.createElement("span");
        badge.className = "badge badge-ok";
        badge.textContent = "★ 当前出战";
        rightHead.appendChild(badge);
      } else {
        const selBtn = document.createElement("button");
        selBtn.type = "button";
        selBtn.className = "btn btn-sm btn-primary";
        selBtn.textContent = "设为当前出战";
        selBtn.addEventListener("click", () => {
          prof.selectedAvatarBagIndex = idx;
          syncDefaultAvatarFromPreset();
          markProfileDirty();
          renderAvatarPresets();
        });
        rightHead.appendChild(selBtn);
      }
      head.append(title, rightHead);
      box.appendChild(head);

      [
        { field: "roleTID", label: "风暴联盟角色 (T)" },
        { field: "roleCTID", label: "雷霆战警角色 (CT)" },
      ].forEach(({ field, label }) => {
        const rawTid = Number(bag[field] || 0);
        const tid = rawTid === 1 ? 150 : (rawTid === 2 ? 151 : rawTid);
        const role = state.profileRoleByTid.get(tid);
        const row = document.createElement("div");
        row.className = "slot-picker-card";
        const left = document.createElement("div");
        const lbl = document.createElement("div");
        lbl.className = "muted";
        lbl.textContent = label;
        const val = document.createElement("div");
        const strong = document.createElement("strong");
        strong.textContent = role ? role.name : `TID ${tid}`;
        const code = document.createElement("span");
        code.className = "muted mono";
        code.textContent = role ? ` [${role.codeName} · tid=${tid}]` : "";
        val.append(strong, code);
        left.append(lbl, val);

        const btn = document.createElement("button");
        btn.type = "button";
        btn.className = "btn btn-sm";
        btn.textContent = "更换角色";
        btn.addEventListener("click", () => openProfileRoleModal(idx, field));
        row.append(left, btn);
        box.appendChild(row);
      });

      grid.appendChild(box);
    });
  }

  function renderProfileBagTabs() {
    const prof = state.currentProfile;
    const selIdx = Number(prof.selectedBagIndex || 0);
    $("pSelectedBagBadge").textContent = `默认出战：${selIdx + 1} 号背包`;

    const row = $("profileBagTabs");
    row.innerHTML = "";
    for (let i = 0; i < 5; i++) {
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = "bag-tab-btn" + (i === state.activeBagTab ? " active" : "");
      btn.textContent = `背包 ${i + 1}${i === selIdx ? " ★默认" : ""}`;
      btn.addEventListener("click", () => {
        state.activeBagTab = i;
        renderProfileBagTabs();
        renderProfileBagEditor();
      });
      row.appendChild(btn);
    }
  }

  function renderProfileBagEditor() {
    const prof = state.currentProfile;
    const bag = (prof.bags || [])[state.activeBagTab];
    const grid = $("profileBagEditor");
    grid.innerHTML = "";
    if (!bag) return;

    BAG_WEAPON_SLOTS.forEach((slotSpec) => {
      const sObj = bag[slotSpec.key];
      const wInfo = sObj ? state.profileWeaponByStorageId.get(String(Math.trunc(Number(sObj.storageId || (10000000 + sObj.tid))))) : null;
      const card = document.createElement("div");
      card.className = "slot-picker-card";

      const left = document.createElement("div");
      const lbl = document.createElement("div");
      lbl.className = "muted";
      lbl.textContent = slotSpec.label;
      const val = document.createElement("div");
      if (sObj) {
        const strong = document.createElement("strong");
        strong.textContent = wInfo ? wInfo.name : sObj.codeName;
        const code = document.createElement("span");
        code.className = "muted mono";
        code.textContent = ` [${sObj.codeName} · tid=${sObj.tid}]`;
        val.append(strong, code);
      } else {
        const em = document.createElement("span");
        em.className = "muted";
        em.textContent = "（空槽位）";
        val.appendChild(em);
      }
      left.append(lbl, val);

      const btn = document.createElement("button");
      btn.className = "btn btn-sm";
      btn.textContent = "选择武器";
      btn.addEventListener("click", () => openProfileWeaponModal(state.activeBagTab, slotSpec.key, slotSpec.label));
      card.append(left, btn);
      grid.appendChild(card);
    });
  }

  function renderEquippedSkinsTable() {
    const prof = state.currentProfile;
    const skinsMap = (prof && prof.equippedSkins) || {};
    const body = $("pEquippedSkinsBody");
    body.innerHTML = "";
    const keys = Object.keys(skinsMap);
    if (keys.length === 0) {
      const tr = document.createElement("tr");
      const td = document.createElement("td");
      td.colSpan = 3;
      td.className = "muted";
      td.textContent = "暂无已绑定的武器皮肤（点击右上角“+ 新增皮肤绑定”添加）。";
      tr.appendChild(td);
      body.appendChild(tr);
      return;
    }

    keys.forEach((wSid) => {
      const skinSid = skinsMap[wSid];
      const wInfo = state.profileWeaponByStorageId.get(String(wSid));
      const sInfo = state.profileSkinByStorageId.get(String(skinSid));
      const tr = document.createElement("tr");

      const tdW = document.createElement("td");
      tdW.textContent = wInfo ? `${wInfo.name} [${wInfo.codeName}] (${wSid})` : `武器 ${wSid}`;

      const tdS = document.createElement("td");
      tdS.textContent = sInfo ? `${sInfo.name} [${sInfo.codeName}] (${skinSid})` : `皮肤 ${skinSid}`;

      const tdOp = document.createElement("td");
      const btn = document.createElement("button");
      btn.className = "btn btn-danger btn-sm";
      btn.textContent = "解绑";
      btn.addEventListener("click", () => {
        delete prof.equippedSkins[wSid];
        markProfileDirty();
        renderEquippedSkinsTable();
      });
      tdOp.appendChild(btn);

      tr.append(tdW, tdS, tdOp);
      body.appendChild(tr);
    });
  }

  function renderAdvancedProfileJson() {
    const prof = state.currentProfile;
    const sub = {};
    LOW_FREQ_KEYS.forEach((k) => {
      if (k in prof) sub[k] = prof[k];
    });
    $("pAdvancedJsonText").value = JSON.stringify(sub, null, 2);
    validateAdvancedJsonInput();
  }

  function validateAdvancedJsonInput() {
    const status = $("pAdvancedJsonStatus");
    try {
      const parsed = JSON.parse($("pAdvancedJsonText").value || "{}");
      if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) {
        throw new Error("必须是 JSON 对象");
      }
      status.className = "badge badge-ok";
      status.textContent = "JSON 校验正常";
      return parsed;
    } catch (err) {
      status.className = "badge badge-err";
      status.textContent = `JSON 语法错误: ${err.message}`;
      return null;
    }
  }

  function bindProfileFieldEvents() {
    const syncBasic = () => {
      const p = state.currentProfile;
      if (!p) return;
      state.selectedAccountLabel = $("pLabel").value.trim() || p.playerName;
      p.playerName = $("pPlayerName").value;
      p.team = parseInt($("pTeam").value, 10) === 2 ? 2 : 1;
      syncDefaultAvatarFromPreset();
      p.lv = Math.max(1, parseInt($("pLv").value || "1", 10));
      p.vipLv = Math.max(0, parseInt($("pVipLv").value || "0", 10));
      p.clanId = Math.max(0, parseInt($("pClanId").value || "0", 10));
      p.clanName = $("pClanName").value;
      p.gold = Math.max(0, parseInt($("pGold").value || "0", 10));
      p.gp = Math.max(0, parseInt($("pGp").value || "0", 10));
      p.gift = Math.max(0, parseInt($("pGift").value || "0", 10));
      p.reputationScore = Math.max(0, Math.min(1000, parseInt($("pReputation").value || "100", 10)));
      p.sprayId = Math.max(1, parseInt($("pSprayId").value || "100", 10));
      p.equippedTitle = $("pTitle").value;
      p.killIcons = [
        $("pKillIcon0").value.trim() || "defaultkill",
        $("pKillIcon1").value.trim() || "headshot",
        $("pKillIcon2").value.trim() || "knifekill",
        $("pKillIcon3").value.trim() || "wallkill",
      ];
      markProfileDirty();
    };
    ["pLabel", "pPlayerName", "pTeam", "pLv", "pVipLv", "pClanId", "pClanName", "pGold", "pGp", "pGift", "pReputation", "pSprayId", "pTitle", "pKillIcon0", "pKillIcon1", "pKillIcon2", "pKillIcon3"].forEach((id) => {
      $(id).addEventListener("input", syncBasic);
    });

    $("btnSetDefaultBag").addEventListener("click", () => {
      if (!state.currentProfile) return;
      state.currentProfile.selectedBagIndex = state.activeBagTab;
      markProfileDirty();
      renderProfileBagTabs();
    });

    $("btnAddSkinBind").addEventListener("click", () => {
      if (!state.currentProfile) return;
      openSkinBindWeaponModal();
    });

    $("btnToggleAdvancedJson").addEventListener("click", () => {
      $("pAdvancedJsonPanel").classList.toggle("hidden");
    });

    $("pAdvancedJsonText").addEventListener("input", () => {
      validateAdvancedJsonInput();
      markProfileDirty();
    });

    $("btnFormatAdvancedJson").addEventListener("click", () => {
      const parsed = validateAdvancedJsonInput();
      if (!parsed) {
        showToast("高级 JSON 区语法有误，无法格式化", true);
        return;
      }
      $("pAdvancedJsonText").value = JSON.stringify(parsed, null, 2);
      showToast("已格式化高级 JSON");
    });

    async function saveCurrentProfile() {
      if (!state.currentProfile || !state.selectedAccountId) return false;
      const adv = validateAdvancedJsonInput();
      if (!adv) {
        showToast("低频高级 JSON 区存在语法错误，已拦截保存！", true);
        return false;
      }
      const payloadProfile = JSON.parse(JSON.stringify(state.currentProfile));
      LOW_FREQ_KEYS.forEach((k) => {
        if (k in adv) payloadProfile[k] = adv[k];
      });
      const res = await apiSend("PUT", `/api/profiles/${encodeURIComponent(state.selectedAccountId)}`, {
        label: state.selectedAccountLabel,
        profile: payloadProfile,
      });
      state.currentProfile = res.profile;
      state.dirtyProfile = false;
      updateDirtyBadge();
      await refreshProfilesIndex();
      return res;
    }

    $("btnSaveProfile").addEventListener("click", async () => {
      try {
        const res = await saveCurrentProfile();
        if (!res) return;
        showToast(`已保存账号档案 [${state.selectedAccountLabel}]${res.isActive ? "（已同步 user_profile.json）" : ""}`);
      } catch (err) {
        showToast(`保存档案失败: ${err.message}`, true);
      }
    });

    const onModeRadio = () => {
      if (!state.currentProfile) return;
      state.currentProfile.customInventoryOnly = $("pInvModeCustom").checked;
      markProfileDirty();
      renderInventorySection();
    };
    $("pInvModeCustom").addEventListener("change", onModeRadio);
    $("pInvModeFull").addEventListener("change", onModeRadio);

    $("btnOpenInvPicker").addEventListener("click", openInventoryModal);
    $("btnCloseInvModal").addEventListener("click", closeInventoryModal);
    $("btnDoneInvModal").addEventListener("click", closeInventoryModal);
    $("inventoryModalBackdrop").addEventListener("click", closeInventoryModal);

    $("btnImportBagsToInv").addEventListener("click", async () => {
      const prof = state.currentProfile;
      if (!prof) return;
      if (!prof.storageAmounts) prof.storageAmounts = {};
      const ids = getEquippedStorageIds(prof);
      let added = 0;
      ids.forEach((sid) => {
        if (!prof.storageAmounts[sid] || Number(prof.storageAmounts[sid]) <= 0) {
          prof.storageAmounts[sid] = 1;
          added += 1;
        }
      });
      await resolveAccountInventoryIds(prof);
      markProfileDirty();
      renderInventorySection();
      showToast(`已确保当前5背包装备与皮肤进入库存（新增 ${added} 项，总保底 ${ids.size} 项）`);
    });

    $("btnRemoveFilteredInv").addEventListener("click", () => {
      const prof = state.currentProfile;
      if (!prof || !prof.storageAmounts) return;
      const rows = getFilteredOwnedInventoryRows();
      if (rows.length === 0) return;
      if (!confirm(`确定从当前库存列表中移除这 ${rows.length} 项物品？`)) return;
      rows.forEach(({ sid }) => {
        if (prof.customInventoryOnly) delete prof.storageAmounts[sid];
        else prof.storageAmounts[sid] = 0;
      });
      markProfileDirty();
      renderInventorySection();
      showToast(`已移除 ${rows.length} 项物品`);
    });

    $("btnClearAllInv").addEventListener("click", () => {
      const prof = state.currentProfile;
      if (!prof) return;
      const cnt = Object.keys(prof.storageAmounts || {}).length;
      if (cnt === 0) return;
      if (!confirm(`确定清空全部 ${cnt} 项自定义库存物品？（背包装备中的物品会在大厅自动保底保留）`)) return;
      prof.storageAmounts = {};
      markProfileDirty();
      renderInventorySection();
      showToast("已清空自定义库存列表，请点击保存档案生效");
    });

    ["invOwnedSearch", "invOwnedCatFilter", "invOwnedQualityFilter"].forEach((id) => {
      $(id).addEventListener("input", () => {
        state.invOwnedPage = 1;
        renderInventorySection();
      });
    });
    $("btnInvOwnedPrev").addEventListener("click", () => {
      state.invOwnedPage = Math.max(1, state.invOwnedPage - 1);
      renderInventorySection();
    });
    $("btnInvOwnedNext").addEventListener("click", () => {
      state.invOwnedPage += 1;
      renderInventorySection();
    });

    $("invPickerSearch").addEventListener("input", () => {
      clearTimeout(state.invPickerDebounce);
      state.invPickerPage = 1;
      state.invPickerDebounce = setTimeout(fetchInventoryPickerPage, 160);
    });
    ["invPickerSub", "invPickerQuality", "invPickerYear"].forEach((id) => {
      $(id).addEventListener("change", () => {
        state.invPickerPage = 1;
        fetchInventoryPickerPage();
      });
    });
    $("btnInvPickerPrev").addEventListener("click", () => {
      if (state.invPickerPage > 1) {
        state.invPickerPage -= 1;
        fetchInventoryPickerPage();
      }
    });
    $("btnInvPickerNext").addEventListener("click", () => {
      state.invPickerPage += 1;
      fetchInventoryPickerPage();
    });
    $("btnInvAddPage").addEventListener("click", () => {
      const items = (state.invPickerResults && state.invPickerResults.items) || [];
      if (items.length === 0) return;
      const customQty = parseInt($("invPickerQty").value, 10);
      items.forEach((item) => {
        addItemToInventory(item, Number.isFinite(customQty) && customQty > 0 ? customQty : item.defaultAmount);
      });
      renderInventoryPickerList();
      showToast(`已将本页 ${items.length} 件物品加入库存`);
    });

    $("btnInvAddAllFiltered").addEventListener("click", async () => {
      const resInfo = state.invPickerResults;
      const total = resInfo ? Number(resInfo.total || 0) : 0;
      if (total <= 0) return;
      if (total > 2000) {
        showToast(`当前筛选共有 ${total} 件物品（单次批量上限 2000 件），请先选择具体大类或缩小筛选范围。`, true);
        return;
      }
      if (total > 100 && !confirm(`确定将当前筛选命中的全部 ${total} 件物品一次性加入个人仓库吗？`)) {
        return;
      }
      try {
        const params = new URLSearchParams({
          cat: state.invPickerCat || "all",
          sub: $("invPickerSub").value || "all",
          quality: $("invPickerQuality").value || "all",
          year: $("invPickerYear").value || "all",
          q: ($("invPickerSearch").value || "").trim(),
          all: "1",
        });
        const allRes = await apiGet(`/api/inventory/search?${params.toString()}`);
        const allItems = allRes.items || [];
        const customQty = parseInt($("invPickerQty").value, 10);
        allItems.forEach((item) => {
          addItemToInventory(item, Number.isFinite(customQty) && customQty > 0 ? customQty : item.defaultAmount);
        });
        renderInventoryPickerList();
        showToast(`已将当前筛选全部 ${allItems.length} 件物品加入库存`);
      } catch (err) {
        showToast(`批量加入失败: ${err.message}`, true);
      }
    });

    $("btnCloneProfile").addEventListener("click", async () => {
      const srcId = state.selectedAccountId || state.profilesIndex.activeAccountId;
      const defaultLabel = `${state.selectedAccountLabel || "小号"}_副本`;
      const label = prompt("请输入新账号备注标签：", defaultLabel);
      if (label === null) return;
      try {
        const res = await apiSend("POST", "/api/profiles", { cloneFromId: srcId, label: label.trim() || defaultLabel });
        await refreshProfilesIndex();
        await selectProfileAccount(res.account.id);
        showToast(`已克隆新账号 [${res.account.label}]`);
      } catch (err) {
        showToast(`克隆账号失败: ${err.message}`, true);
      }
    });

    $("btnRenameProfileLabel").addEventListener("click", async () => {
      if (!state.selectedAccountId || !state.currentProfile) return;
      const next = prompt("请输入新的账号备注标签：", state.selectedAccountLabel);
      if (next === null || !next.trim()) return;
      state.selectedAccountLabel = next.trim();
      $("pLabel").value = state.selectedAccountLabel;
      try {
        await apiSend("PUT", `/api/profiles/${encodeURIComponent(state.selectedAccountId)}`, {
          label: state.selectedAccountLabel,
          profile: state.currentProfile,
        });
        await refreshProfilesIndex();
        showToast("标签已重命名");
      } catch (err) {
        showToast(`重命名失败: ${err.message}`, true);
      }
    });

    $("btnActivateProfile").addEventListener("click", async () => {
      if (!state.selectedAccountId) return;
      try {
        if (state.dirtyProfile) {
          const saved = await saveCurrentProfile();
          if (!saved) return;
        }
        const res = await apiSend("POST", `/api/profiles/${encodeURIComponent(state.selectedAccountId)}/activate`);
        await refreshProfilesIndex();
        await selectProfileAccount(res.activeAccountId);
        showToast(`已将 [${state.selectedAccountLabel}] 设为当前活跃账号（请重启大厅生效）`);
      } catch (err) {
        showToast(`切换活跃账号失败: ${err.message}`, true);
      }
    });

    $("btnDeleteProfile").addEventListener("click", async () => {
      if (!state.selectedAccountId) return;
      if (!confirm(`确定删除本地账号 [${state.selectedAccountLabel}]？`)) return;
      try {
        await apiSend("DELETE", `/api/profiles/${encodeURIComponent(state.selectedAccountId)}`);
        state.selectedAccountId = "";
        await initProfileTab();
        showToast("账号已删除");
      } catch (err) {
        showToast(`删除账号失败: ${err.message}`, true);
      }
    });
  }

  // ---------------- TAB 5: BACKUPS & STATUS ----------------

  async function refreshBackups() {
    try {
      const doc = await apiGet("/api/backups");
      state.backupsDoc = doc;

      const fBody = $("filesStatusBody");
      fBody.innerHTML = "";
      (doc.files || []).forEach((f) => {
        const tr = document.createElement("tr");
        const td1 = document.createElement("td"); td1.className = "mono"; td1.textContent = f.name;
        const td2 = document.createElement("td"); td2.textContent = f.description;
        const td3 = document.createElement("td");
        const b = document.createElement("span");
        b.className = "badge " + (f.exists ? "badge-ok" : "badge-muted");
        b.textContent = f.exists ? "就绪" : "未创建(按默认)";
        td3.appendChild(b);
        const td4 = document.createElement("td"); td4.className = "mono"; td4.textContent = f.exists ? `${f.size} B` : "—";
        const td5 = document.createElement("td"); td5.className = "mono"; td5.textContent = f.mtime || "—";
        const td6 = document.createElement("td"); td6.className = "muted mono"; td6.textContent = f.path;
        tr.append(td1, td2, td3, td4, td5, td6);
        fBody.appendChild(tr);
      });

      const bBody = $("backupsListBody");
      bBody.innerHTML = "";
      if ((doc.backups || []).length === 0) {
        const tr = document.createElement("tr");
        const td = document.createElement("td");
        td.colSpan = 5;
        td.className = "muted";
        td.textContent = "暂无备份记录（首次执行保存或切换账号后自动生成）。";
        tr.appendChild(td);
        bBody.appendChild(tr);
        return;
      }

      doc.backups.forEach((bak) => {
        const tr = document.createElement("tr");
        const td1 = document.createElement("td"); td1.className = "mono"; td1.textContent = bak.filename;
        const td2 = document.createElement("td"); td2.className = "mono"; td2.textContent = bak.target;
        const td3 = document.createElement("td"); td3.className = "mono"; td3.textContent = `${bak.size} B`;
        const td4 = document.createElement("td"); td4.className = "mono"; td4.textContent = bak.mtime;
        const td5 = document.createElement("td");
        const btn = document.createElement("button");
        btn.className = "btn btn-sm btn-primary";
        btn.textContent = "回滚到此版本";
        btn.addEventListener("click", async () => {
          try {
            const res = await apiSend("POST", "/api/backups/restore", { filename: bak.filename });
            showToast(`已回滚 ${res.restoredTarget} (来源: ${res.restoredFrom})`);
            await reloadAllConfigDocs();
            if (res.restoredTarget === "user_profile.json" && state.profileCatalog) {
              await initProfileTab();
            }
            await refreshBackups();
          } catch (err) {
            showToast(`回滚失败: ${err.message}`, true);
          }
        });
        td5.appendChild(btn);
        tr.append(td1, td2, td3, td4, td5);
        bBody.appendChild(tr);
      });
    } catch (err) {
      showToast(`读取状态与备份失败: ${err.message}`, true);
    }
  }

  // ---------------- SAVE ACTIONS & INIT ----------------

  async function saveTemplatesDoc() {
    try {
      const res = await apiSend("PUT", "/api/templates", state.templatesDoc);
      state.templatesDoc = res.data;
      state.dirtyTemplates = false;
      updateDirtyBadge();
      renderTemplateList();
      renderTemplateForm();
      renderRosterControls();
      showToast(`已保存 bot_templates.json${res.backup ? `（旧版已备份: ${res.backup}）` : ""}`);
    } catch (err) {
      showToast(`保存模板失败: ${err.message}`, true);
    }
  }

  async function saveOverridesDoc() {
    try {
      const res = await apiSend("PUT", "/api/overrides", state.overridesDoc);
      state.overridesDoc = res.data;
      state.dirtyOverrides = false;
      updateDirtyBadge();
      renderMatchTab();
      showToast(`已保存 studio_overrides.local.json${res.backup ? `（旧版已备份: ${res.backup}）` : ""}`);
    } catch (err) {
      showToast(`保存覆写配置失败: ${err.message}`, true);
    }
  }

  async function reloadAllConfigDocs() {
    const [templates, styles, overrides] = await Promise.all([
      apiGet("/api/templates"),
      apiGet("/api/styles"),
      apiGet("/api/overrides"),
    ]);
    state.templatesDoc = templates;
    state.stylesDoc = styles;
    state.overridesDoc = overrides;
    state.dirtyTemplates = false;
    state.dirtyOverrides = false;
    if (state.selectedTplIdx >= (templates.templates || []).length) state.selectedTplIdx = 0;
    updateDirtyBadge();
    renderTemplateList();
    renderTemplateForm();
    renderMatchTab();
  }

  function wireGlobalEvents() {
    document.querySelectorAll(".tab-btn").forEach((btn) => {
      btn.addEventListener("click", () => switchTab(btn.dataset.tab));
    });

    ["tplSearch", "tplAffinityFilter", "tplEnabledFilter"].forEach((id) => {
      $(id).addEventListener("input", renderTemplateList);
    });

    $("btnNewTpl").addEventListener("click", () => {
      const list = state.templatesDoc.templates || (state.templatesDoc.templates = []);
      const idx = list.length + 1;
      list.push({
        id: `tpl_custom_${Date.now().toString().slice(-5)}`,
        name: `新Bot选手_${idx}`,
        enabled: true,
        teamAffinity: "any",
        weight: 1.0,
        tags: ["自定义"],
        careers: [],
        careersTeam1: ["type2", "pandora_t"],
        careersTeam2: ["police", "pandora_ct"],
        styleId: "balanced",
        armor: 100,
        hasDefuser: false,
        difficultyOverride: { mode: "inherit", reactionMin: null, reactionMax: null, turnRate: null, aimError: null },
        rerollOnRespawn: false,
        rerollChance: 0.0,
        loadouts: [{
          name: "主配装",
          weight: 1.0,
          primary: [{ weapon: "m4a1", skin: "" }],
          secondary: [{ weapon: "deagle", skin: "" }],
          melee: [{ weapon: "dagger", skin: "" }],
          throwables: [],
        }],
        chat: { enabled: false, cooldownSec: 20, triggerChance: 0.25, lines: { matchStart: [], firstKill: [], multiKill: [], killedByMelee: [], victory: [] } },
      });
      state.selectedTplIdx = list.length - 1;
      markTemplatesDirty();
      renderTemplateList();
      renderTemplateForm();
    });

    $("btnCloneTpl").addEventListener("click", () => {
      const list = state.templatesDoc.templates || [];
      const cur = list[state.selectedTplIdx];
      if (!cur) return;
      const copy = JSON.parse(JSON.stringify(cur));
      copy.id = `${cur.id}_copy_${Date.now().toString().slice(-4)}`;
      copy.name = `${cur.name}_克隆`;
      list.push(copy);
      state.selectedTplIdx = list.length - 1;
      markTemplatesDirty();
      renderTemplateList();
      renderTemplateForm();
    });

    $("btnDeleteTpl").addEventListener("click", () => {
      const list = state.templatesDoc.templates || [];
      if (!list[state.selectedTplIdx]) return;
      list.splice(state.selectedTplIdx, 1);
      state.selectedTplIdx = Math.max(0, state.selectedTplIdx - 1);
      markTemplatesDirty();
      renderTemplateList();
      renderTemplateForm();
    });

    $("btnSaveTemplates").addEventListener("click", saveTemplatesDoc);
    $("btnSaveOverrides").addEventListener("click", saveOverridesDoc);
    $("btnSaveLearningPlaceholder").addEventListener("click", saveOverridesDoc);

    $("fOvBotMode").addEventListener("change", () => { state.overridesDoc.bot_mode = $("fOvBotMode").value; markOverridesDirty(); });
    $("fOvBotDiff").addEventListener("change", () => {
      state.overridesDoc.bot_difficulty = $("fOvBotDiff").value;
      markOverridesDirty();
      updateDifficultyPlaceholders();
    });
    document.querySelectorAll("[data-preset]").forEach((b) => {
      b.addEventListener("click", () => applyMatchPreset(b.dataset.preset));
    });

    $("btnAddRaceTypeRule").addEventListener("click", () => {
      const rt = ($("newRaceTypeInput").value || "").trim();
      if (!rt || !/^\d+$/.test(rt)) return;
      const byRt = state.overridesDoc.mode_bot_counts.by_race_type || (state.overridesDoc.mode_bot_counts.by_race_type = {});
      byRt[rt] = { enabled: true, ally_bot_count: 3, enemy_bot_count: 4 };
      $("newRaceTypeInput").value = "";
      markOverridesDirty();
      renderByRaceTypeRules();
    });

    $("fRosterMode").addEventListener("change", () => { state.overridesDoc.roster.selection_mode = $("fRosterMode").value; markOverridesDirty(); });
    $("fActiveRosterId").addEventListener("change", () => { state.overridesDoc.roster.active_roster_id = $("fActiveRosterId").value; markOverridesDirty(); });
    $("fGlobalRerollEnabled").addEventListener("change", () => {
      const v = $("fGlobalRerollEnabled").value;
      state.overridesDoc.roster.global_reroll_on_respawn = v === "null" ? null : (v === "true");
      markOverridesDirty();
    });
    $("fGlobalRerollChance").addEventListener("input", () => {
      const raw = $("fGlobalRerollChance").value;
      state.overridesDoc.roster.global_reroll_chance = raw === "" ? null : Math.max(0, Math.min(1, parseFloat(raw)));
      markOverridesDirty();
    });
    $("btnClearGlobalChance").addEventListener("click", () => {
      $("fGlobalRerollChance").value = "";
      state.overridesDoc.roster.global_reroll_chance = null;
      markOverridesDirty();
    });
    $("btnNewRoster").addEventListener("click", () => {
      const rosters = state.templatesDoc.rosters || (state.templatesDoc.rosters = []);
      rosters.push({
        id: `roster_custom_${Date.now().toString().slice(-4)}`,
        name: `自定义战队_${rosters.length + 1}`,
        description: "",
        team1TemplateIds: [],
        team2TemplateIds: [],
        ffaTemplateIds: [],
      });
      markTemplatesDirty();
      renderRosterControls();
    });

    $("fDebugUnlimitedBag").addEventListener("change", () => {
      state.overridesDoc.debug.unlimited_bag = $("fDebugUnlimitedBag").checked;
      markOverridesDirty();
    });
    $("fDebugCelebrationSec").addEventListener("input", () => {
      state.overridesDoc.debug.match_over_celebration_sec = Math.max(3, Math.min(60, parseFloat($("fDebugCelebrationSec").value) || 12));
      markOverridesDirty();
    });

    $("fLearnEnabled").addEventListener("change", () => {
      state.overridesDoc.learning.enabled = $("fLearnEnabled").checked;
      markOverridesDirty();
    });
    $("fLearnPersist").addEventListener("change", () => {
      state.overridesDoc.learning.persist_across_matches = $("fLearnPersist").checked;
      markOverridesDirty();
    });

    $("btnCloseWeaponModal").addEventListener("click", closeWeaponModal);
    $("weaponModalBackdrop").addEventListener("click", closeWeaponModal);
    $("weaponSearchInput").addEventListener("input", renderPickerList);
    $("weaponQualitySelect").addEventListener("change", renderPickerList);
    $("weaponYearSelect").addEventListener("change", renderPickerList);
    $("btnAddWildcard").addEventListener("click", () => insertBotWeaponChoice("*"));
    $("btnClearSlotChoice").addEventListener("click", () => {
      const ctx = state.modalContext;
      if (!ctx || ctx.kind !== "profileWeapon" || !state.currentProfile) return;
      state.currentProfile.bags[ctx.bagIndex][ctx.slotKey] = null;
      markProfileDirty();
      renderProfileBagEditor();
      closeWeaponModal();
    });
    $("btnRefreshBackups").addEventListener("click", refreshBackups);

    bindTemplateFieldEvents();
    bindProfileFieldEvents();
  }

  async function init() {
    wireGlobalEvents();
    try {
      const catalogs = await apiGet("/api/catalogs");
      state.catalogs = catalogs;
      state.weaponsByName.clear();
      (catalogs.weapons || []).forEach((w) => state.weaponsByName.set(w.name.toLowerCase(), w));
      $("catalogBadge").textContent = `武器目录: ${(catalogs.weapons || []).length} (${catalogs.weaponSource.includes("Weapon.json") ? "Weapon.json" : "回退池"})`;

      await reloadAllConfigDocs();
      await refreshBackups();
    } catch (err) {
      $("catalogBadge").textContent = "后端连接异常";
      $("catalogBadge").className = "badge badge-warn";
      showToast(`初始化失败: ${err.message}`, true);
    }
  }

  document.addEventListener("DOMContentLoaded", init);
})();
