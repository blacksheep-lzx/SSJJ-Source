(() => {
  "use strict";

  const state = {
    catalogs: { weapons: [], careers: { team1: [], team2: [], all: [] }, modes: [], weaponSource: "" },
    weaponsByName: new Map(),
    templatesDoc: { schemaVersion: 1, templates: [], rosters: [] },
    stylesDoc: { schemaVersion: 1, styles: [], builtinStyles: [], styleParams: [] },
    overridesDoc: {},
    backupsDoc: { files: [], backups: [] },
    selectedTplIdx: 0,
    dirtyTemplates: false,
    dirtyOverrides: false,
    modalContext: null,
    modalTypeFilter: "all",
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

  const $ = (id) => document.getElementById(id);

  function showToast(msg, isError = false) {
    const el = $("toast");
    el.textContent = msg;
    el.className = isError ? "toast error" : "toast";
    clearTimeout(showToast._timer);
    showToast._timer = setTimeout(() => el.classList.add("hidden"), 3200);
  }

  function updateDirtyBadge() {
    const anyDirty = state.dirtyTemplates || state.dirtyOverrides;
    $("dirtyBadge").classList.toggle("hidden", !anyDirty);
  }

  async function apiGet(url) {
    const res = await fetch(url);
    const data = await res.json();
    if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);
    return data;
  }

  async function apiSend(method, url, body) {
    const res = await fetch(url, {
      method,
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    });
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

  function switchTab(tabName) {
    document.querySelectorAll(".tab-btn").forEach((b) => {
      b.classList.toggle("active", b.dataset.tab === tabName);
    });
    document.querySelectorAll(".tab-panel").forEach((p) => {
      p.classList.toggle("active", p.id === `tab-${tabName}`);
    });
    if (tabName === "backups") refreshBackups();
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

    renderCareerChips(tpl);
    renderLoadouts(tpl);
    renderStyleSelect(tpl);
    renderChatDraft(tpl);
  }

  function renderCareerChips(tpl) {
    const container = $("fTplCareersChips");
    container.innerHTML = "";
    const selected = new Set(tpl.careers || []);
    const allCareers = Array.from(new Set([...(state.catalogs.careers.all || []), ...selected]));

    allCareers.forEach((c) => {
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = "chip" + (selected.has(c) ? " selected" : "");
      btn.textContent = c;
      btn.addEventListener("click", () => {
        if (!tpl.careers) tpl.careers = [];
        const pos = tpl.careers.indexOf(c);
        if (pos >= 0) tpl.careers.splice(pos, 1);
        else tpl.careers.push(c);
        markTemplatesDirty();
        renderCareerChips(tpl);
      });
      container.appendChild(btn);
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
        addBtn.addEventListener("click", () => openWeaponModal(lidx, slot));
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

    $("btnAddCustomCareer").addEventListener("click", () => {
      const t = cur(); if (!t) return;
      const val = $("fCustomCareerInput").value.trim();
      if (!val) return;
      if (!t.careers) t.careers = [];
      if (!t.careers.includes(val)) t.careers.push(val);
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

  // ---------------- WEAPON PICKER MODAL ----------------

  function openWeaponModal(loadoutIdx, slotName) {
    state.modalContext = { loadoutIdx, slotName };
    state.modalTypeFilter = slotName === "secondary" ? "手枪" : (slotName === "melee" ? "近战" : "all");
    $("weaponModalTitle").textContent = `添加武器到 [${slotName === "primary" ? "主武器" : (slotName === "secondary" ? "副武器" : "近战")}]`;
    $("weaponSearchInput").value = "";
    renderWeaponTypePills();
    renderWeaponModalList();
    $("weaponModal").classList.remove("hidden");
    $("weaponSearchInput").focus();
  }

  function closeWeaponModal() {
    $("weaponModal").classList.add("hidden");
    state.modalContext = null;
  }

  function renderWeaponTypePills() {
    const types = ["all", "步枪", "狙击", "机枪", "冲锋", "霰弹", "手枪", "近战", "重武器", "投掷"];
    const box = $("weaponTypePills");
    box.innerHTML = "";
    types.forEach((tp) => {
      const b = document.createElement("button");
      b.type = "button";
      b.className = "pill" + (state.modalTypeFilter === tp ? " active" : "");
      b.textContent = tp === "all" ? "全部类型" : tp;
      b.addEventListener("click", () => {
        state.modalTypeFilter = tp;
        renderWeaponTypePills();
        renderWeaponModalList();
      });
      box.appendChild(b);
    });
  }

  function renderWeaponModalList() {
    const listEl = $("weaponPickerList");
    listEl.innerHTML = "";
    const q = ($("weaponSearchInput").value || "").trim().toLowerCase();
    const tFilter = state.modalTypeFilter;
    const filtered = [];
    for (const w of state.catalogs.weapons || []) {
      if (tFilter !== "all" && w.typeLabel !== tFilter) continue;
      if (q) {
        const hay = `${w.name} ${w.displayName} ${w.typeLabel}`.toLowerCase();
        if (!hay.includes(q)) continue;
      }
      filtered.push(w);
      if (filtered.length >= 120) break;
    }

    if (filtered.length === 0) {
      const empty = document.createElement("div");
      empty.className = "hint";
      empty.textContent = "未匹配到武器，请换个关键词或切换上方类型筛选。";
      listEl.appendChild(empty);
      return;
    }

    filtered.forEach((w) => {
      const row = document.createElement("div");
      row.className = "weapon-row";
      const left = document.createElement("div");
      left.innerHTML = "";
      const title = document.createElement("strong");
      title.textContent = w.displayName || w.name;
      const code = document.createElement("span");
      code.className = "muted mono";
      code.textContent = ` [${w.name}]`;
      left.append(title, code);

      const right = document.createElement("div");
      right.className = "inline-controls";
      const badge = document.createElement("span");
      badge.className = "badge badge-info";
      badge.textContent = w.typeLabel;
      const skinCount = document.createElement("span");
      skinCount.className = "muted";
      skinCount.textContent = w.skins.length ? `${w.skins.length} 皮肤` : "";
      right.append(skinCount, badge);

      row.append(left, right);
      row.addEventListener("click", () => insertWeaponChoice(w.name));
      listEl.appendChild(row);
    });
  }

  function insertWeaponChoice(weaponName) {
    const ctx = state.modalContext;
    const tpl = (state.templatesDoc.templates || [])[state.selectedTplIdx];
    if (!ctx || !tpl) return;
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
    $("fOvBotDiff").value = ov.bot_difficulty || "auto";

    renderModeCountsTable();
    renderByRaceTypeRules();
    renderRosterControls();
    renderDebugAndLearning();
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
        tot.type = "number";
        tot.min = "0";
        tot.max = "31";
        tot.style.width = "84px";
        tot.value = rule.total_bot_count ?? 15;
        tot.addEventListener("input", () => {
          rule.total_bot_count = Math.max(0, Math.min(31, parseInt(tot.value || "0", 10)));
          markOverridesDirty();
        });
        tdA.appendChild(tot);
        tdB.textContent = "— (个人战无友方)";
      } else {
        const ally = document.createElement("input");
        ally.type = "number";
        ally.min = "0";
        ally.max = "31";
        ally.style.width = "84px";
        ally.value = rule.ally_bot_count ?? 3;
        ally.addEventListener("input", () => {
          rule.ally_bot_count = Math.max(0, Math.min(31, parseInt(ally.value || "0", 10)));
          markOverridesDirty();
        });
        const enemy = document.createElement("input");
        enemy.type = "number";
        enemy.min = "0";
        enemy.max = "31";
        enemy.style.width = "84px";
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

  // ---------------- TAB 5: BACKUPS & STATUS ----------------

  async function refreshBackups() {
    try {
      const doc = await apiGet("/api/backups");
      state.backupsDoc = doc;

      const fBody = $("filesStatusBody");
      fBody.innerHTML = "";
      (doc.files || []).forEach((f) => {
        const tr = document.createElement("tr");
        tr.innerHTML = "";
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
        td.textContent = "暂无备份记录（首次执行保存后自动生成）。";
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
        careers: ["pandora_ct", "pandora_t"],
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
    $("fOvBotDiff").addEventListener("change", () => { state.overridesDoc.bot_difficulty = $("fOvBotDiff").value; markOverridesDirty(); });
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
      state.overridesDoc.debug.match_over_celebration_sec = Math.max(1, parseFloat($("fDebugCelebrationSec").value) || 12);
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
    $("weaponSearchInput").addEventListener("input", renderWeaponModalList);
    $("btnAddWildcard").addEventListener("click", () => insertWeaponChoice("*"));
    $("btnRefreshBackups").addEventListener("click", refreshBackups);

    bindTemplateFieldEvents();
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
