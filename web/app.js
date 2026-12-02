(() => {
  "use strict";

  const data = window.__WUWA_ACHIEVEMENT_DATA__;
  if (!data) {
    document.body.innerHTML = "<p style='padding:2rem'>数据文件缺失：data/data.js</p>";
    return;
  }

  const allAchievements = data.groups.flatMap(group => group.achievements);
  const groupById = new Map(data.groups.map(group => [Number(group.id), group]));
  const categories = Array.isArray(data.categories) ? data.categories : [];
  const achievementById = new Map(allAchievements.map(item => [Number(item.id), item]));
  const variantById = new Map();
  data.variantPairs.forEach(pair => pair.forEach(id => variantById.set(Number(id), pair.map(Number))));
  const initialCompleted = new Set(allAchievements.filter(item => item.completed).map(item => Number(item.id)));
  const storageKey = `wuwa-achievement-manager-${data.gameVersion}-completed`;
  const detailsStorageKey = `wuwa-achievement-manager-${data.gameVersion}-details`;
  const captureStorageKey = `wuwa-achievement-manager-${data.gameVersion}-latest-import`;
  let hasSavedCompleted = false;
  let completed = new Set(initialCompleted);
  let selectedGroup = "all";
  let search = "";
  let completionFilter = "all";
  let versionFilter = "all";
  let hiddenFilter = "all";
  const collapsedCategories = new Set();
  let toastTimer;

  try {
    const saved = JSON.parse(localStorage.getItem(storageKey));
    if (Array.isArray(saved)) {
      completed = normalizeCompleted(saved.map(Number));
      hasSavedCompleted = true;
    }
  } catch (_) {}

  const $ = id => document.getElementById(id);
  const els = {
    groupList: $("groupList"), list: $("achievementList"), empty: $("emptyState"),
    search: $("searchInput"), completion: $("completionFilter"), version: $("versionFilter"),
    hidden: $("hiddenFilter"), groupTitle: $("groupTitle"), groupEnglish: $("groupEnglishName"),
    resultCount: $("resultCount"), file: $("fileInput"), toast: $("toast")
  };

  function normalizeCompleted(ids) {
    const out = new Set();
    ids.map(id => Number(data.idAliases?.[id] ?? id)).filter(id => achievementById.has(id)).forEach(rawId => {
      const id = Number(rawId);
      const pair = variantById.get(id);
      if (pair) pair.forEach(other => out.delete(other));
      out.add(id);
    });
    return out;
  }

  function save() {
    try {
      localStorage.setItem(storageKey, JSON.stringify(Array.from(completed)));
      saveDetails();
      return true;
    } catch (_) {
      showToast("浏览器不允许保存本地状态，本次数据仍可查看和导出");
      return false;
    }
  }

  function applyDetails(states, raw = false) {
    let restored = 0;
    states.forEach(state => {
      const item = achievementById.get(Number(data.idAliases?.[state.id] ?? state.id));
      if (!item) return;
      const progress = state.progress;
      const current = Number(raw ? progress?.cur_progress ?? 0 : progress?.current ?? 0);
      const total = Number(raw ? progress?.total_progress ?? 0 : progress?.total ?? 0);
      if (Number.isFinite(current) && Number.isFinite(total) && current >= 0 && total > 0) {
        item.progress = { current, total };
        restored++;
      } else if (raw || progress) {
        item.progress = { current: 0, total: 0 };
      }
      item.claimed = Boolean(raw ? state.is_receive : state.claimed);
      item.finishTime = Number(raw ? state.finish_time || 0 : state.finishTime || 0) || null;
      item.finishTimeLocal = item.finishTime ? new Date(item.finishTime * 1000).toISOString() : null;
    });
    return restored;
  }

  function saveDetails() {
    const achievements = allAchievements.filter(item => Number(item.progress?.total) > 0 || item.finishTime).map(item => ({
      id: item.id, progress: item.progress, claimed: item.claimed, finishTime: item.finishTime
    }));
    localStorage.setItem(detailsStorageKey, JSON.stringify({
      schema: "wuwa-achievement-details/1", gameVersion: data.gameVersion,
      earnedStars: data.summary.earnedStars, achievements
    }));
  }

  function restoreDetails() {
    try {
      const saved = JSON.parse(localStorage.getItem(detailsStorageKey));
      if (saved?.schema === "wuwa-achievement-details/1" && saved.gameVersion === data.gameVersion && Array.isArray(saved.achievements)) {
        applyDetails(saved.achievements);
        if (Number.isFinite(saved.earnedStars)) data.summary.earnedStars = saved.earnedStars;
        return;
      }
    } catch (_) {}
    // Migrate older releases that persisted only completed IDs. Hydrate the
    // captured details without changing any manually checked completion state.
    const groups = window.__WUWA_LATEST_CAPTURE__?.AchievementInfoResponse?.achievement_group_info_list;
    if (Array.isArray(groups)) {
      applyDetails(groups.flatMap(group => group.achievement_entry_list || []), true);
      try { saveDetails(); } catch (_) {}
    }
  }

  function showToast(message) {
    clearTimeout(toastTimer);
    els.toast.textContent = message;
    els.toast.classList.add("show");
    toastTimer = setTimeout(() => els.toast.classList.remove("show"), 3200);
  }

  function unitsFor(items) {
    const source = new Map(items.map(item => [Number(item.id), item]));
    const seen = new Set();
    const units = [];
    items.forEach(item => {
      const id = Number(item.id);
      if (seen.has(id)) return;
      const pair = variantById.get(id);
      if (pair) {
        const options = pair.map(other => achievementById.get(other)).filter(Boolean);
        options.forEach(option => seen.add(Number(option.id)));
        units.push({ key: `variant-${pair.join("-")}`, options, variant: true });
      } else {
        seen.add(id);
        units.push({ key: String(id), options: [source.get(id) || item], variant: false });
      }
    });
    return units;
  }

  const allUnits = unitsFor(allAchievements);
  function unitCompleted(unit) { return unit.options.some(item => completed.has(Number(item.id))); }
  function unitClaimed(unit) { return unit.options.some(item => item.claimed); }
  function effectiveCompleted() { return allUnits.filter(unitCompleted).length; }

  function updateStats() {
    const done = effectiveCompleted();
    const total = Number(data.summary.officialCount);
    const percent = total ? (done / total) * 100 : 0;
    $("completedStat").textContent = done.toLocaleString("zh-CN");
    $("completedSub").textContent = `公开成就 · ${percent.toFixed(1)}%`;
    $("totalStat").textContent = total.toLocaleString("zh-CN");
    if ($("totalSub")) $("totalSub").textContent = `${data.gameVersion} 目录 · 互斥成就去重`;
    data.summary.claimed = allUnits.filter(unitClaimed).length;
    $("claimedStat").textContent = data.summary.claimed.toLocaleString("zh-CN");
    $("starsStat").textContent = data.summary.earnedStars.toLocaleString("zh-CN");
    $("headerProgress").textContent = `完成进度 ${percent.toFixed(1)}% · ${done.toLocaleString("zh-CN")} / ${total.toLocaleString("zh-CN")}`;
  }

  function renderGroups() {
    els.groupList.innerHTML = "";
    const renderGroupButton = group => {
      const units = unitsFor(group.achievements);
      const done = units.filter(unitCompleted).length;
      const button = document.createElement("button");
      button.className = `group-button${String(group.id) === selectedGroup ? " active" : ""}`;
      button.innerHTML = `<strong>${escapeHtml(group.name)}</strong><span>${done}/${units.length}</span><small>${escapeHtml(group.nameEn)}</small>`;
      button.addEventListener("click", () => { selectedGroup = String(group.id); render(); });
      return button;
    };
    if (!categories.length) {
      data.groups.forEach(group => els.groupList.appendChild(renderGroupButton(group)));
      return;
    }
    categories.forEach(category => {
      const groups = category.groupIds.map(id => groupById.get(Number(id))).filter(Boolean);
      const units = unitsFor(groups.flatMap(group => group.achievements));
      const done = units.filter(unitCompleted).length;
      const collapsed = collapsedCategories.has(Number(category.id));
      const block = document.createElement("section");
      block.className = "category-block";
      const header = document.createElement("div");
      header.className = `category-header${selectedGroup === `category-${category.id}` ? " active" : ""}`;
      const select = document.createElement("button");
      select.className = "category-select";
      select.innerHTML = `<strong>${escapeHtml(category.name)}</strong><span>${done}/${units.length}</span>`;
      select.addEventListener("click", () => { selectedGroup = `category-${category.id}`; render(); });
      const toggleButton = document.createElement("button");
      toggleButton.className = "category-toggle";
      toggleButton.title = collapsed ? `展开${category.name}` : `折叠${category.name}`;
      toggleButton.setAttribute("aria-expanded", String(!collapsed));
      toggleButton.textContent = "⌄";
      toggleButton.addEventListener("click", () => {
        if (collapsed) collapsedCategories.delete(Number(category.id));
        else collapsedCategories.add(Number(category.id));
        renderGroups();
      });
      header.append(select, toggleButton);
      const children = document.createElement("div");
      children.className = "category-groups";
      children.hidden = collapsed;
      groups.forEach(group => children.appendChild(renderGroupButton(group)));
      block.append(header, children);
      els.groupList.appendChild(block);
    });
  }

  function matchesUnit(unit) {
    const text = search.trim().toLowerCase();
    if (text && !unit.options.some(item => [item.id, item.name, item.description, item.nameEn, item.descriptionEn].join(" ").toLowerCase().includes(text))) return false;
    const isDone = unitCompleted(unit);
    if (completionFilter === "completed" && !isDone) return false;
    if (completionFilter === "incomplete" && isDone) return false;
    if (versionFilter !== "all" && !unit.options.some(item => item.version === versionFilter)) return false;
    const isHidden = unit.options.some(item => item.hidden);
    if (hiddenFilter === "hidden" && !isHidden) return false;
    if (hiddenFilter === "visible" && isHidden) return false;
    return true;
  }

  function toggle(id) {
    id = Number(id);
    if (completed.has(id)) completed.delete(id);
    else {
      const pair = variantById.get(id);
      if (pair) pair.forEach(other => completed.delete(Number(other)));
      completed.add(id);
    }
    save();
    render();
  }

  function renderCard(unit) {
    const representative = unit.options[0];
    const done = unitCompleted(unit);
    const card = document.createElement("article");
    card.className = `achievement${done ? " completed" : ""}`;
    const check = document.createElement("button");
    check.className = "check";
    check.title = done ? "标记为未完成" : "标记为已完成";
    check.textContent = "✓";
    check.addEventListener("click", () => toggle(done ? unit.options.find(item => completed.has(Number(item.id))).id : representative.id));
    const main = document.createElement("div");
    main.className = "achievement-main";
    const current = Number(representative.progress?.current || 0);
    const target = Number(representative.progress?.total || 0);
    const hasProgress = !done && !unit.variant && target > 1 && Number.isFinite(current) && current >= 0;
    const remaining = hasProgress ? Math.max(0, target - current) : 0;
    const progressPercent = hasProgress ? Math.max(0, Math.min(100, (current / target) * 100)) : 0;
    main.innerHTML = `
      <div class="achievement-title"><h3>${escapeHtml(unit.variant ? "互斥分支成就" : representative.name)}</h3>${unit.variant ? '<span class="chip variant">二选一</span>' : `<code>#${representative.id}</code>`}</div>
      ${unit.variant ? "" : `<p>${escapeHtml(representative.description)}</p>`}
      ${hasProgress ? `<div class="achievement-progress" aria-label="当前进度 ${current} / ${target}，还差 ${remaining}"><div class="achievement-progress-track"><span style="width:${progressPercent.toFixed(1)}%"></span></div><span class="achievement-progress-text">进度 ${current.toLocaleString("zh-CN")} / ${target.toLocaleString("zh-CN")} · 还差 ${remaining.toLocaleString("zh-CN")}</span></div>` : ""}
      <div class="chips">
        <span class="chip reward">星声 ${representative.reward}</span>
        <span class="chip">v${escapeHtml(representative.version)}</span>
        ${representative.hidden ? '<span class="chip hidden">隐藏</span>' : ""}
        ${representative.claimed ? '<span class="chip">已领取</span>' : ""}
      </div>`;
    const side = document.createElement("div");
    side.className = "achievement-side";
    const completeOption = unit.options.find(item => completed.has(Number(item.id)));
    side.innerHTML = `<strong>${done ? "已完成" : "未完成"}</strong><span>${completeOption?.finishTimeLocal ? formatDate(completeOption.finishTimeLocal) : unitClaimed(unit) ? "奖励已领取" : "—"}</span>`;
    card.append(check, main, side);

    if (unit.variant) {
      const wrap = document.createElement("div");
      wrap.className = "variant-wrap";
      unit.options.forEach(option => {
        const optionDone = completed.has(Number(option.id));
        const box = document.createElement("button");
        box.className = `variant-option${optionDone ? " completed" : ""}`;
        box.innerHTML = `<span class="mini-check">✓</span><strong>${escapeHtml(option.name)} <code>#${option.id}</code></strong><p>${escapeHtml(option.description)}</p>`;
        box.addEventListener("click", () => toggle(option.id));
        wrap.appendChild(box);
      });
      card.appendChild(wrap);
    }
    return card;
  }

  function renderAchievements() {
    const category = selectedGroup.startsWith("category-")
      ? categories.find(item => Number(item.id) === Number(selectedGroup.slice(9)))
      : null;
    const group = selectedGroup === "all" || category ? null : data.groups.find(item => String(item.id) === selectedGroup);
    const sourceItems = category
      ? category.groupIds.flatMap(id => groupById.get(Number(id))?.achievements || [])
      : group ? group.achievements : allAchievements;
    const units = unitsFor(sourceItems).filter(matchesUnit);
    els.groupTitle.textContent = category ? category.name : group ? group.name : "全部成就";
    els.groupEnglish.textContent = category ? "ACHIEVEMENT CATEGORY" : group ? group.nameEn : "ALL COLLECTIONS";
    els.resultCount.textContent = `显示 ${units.length} 项`;
    els.list.innerHTML = "";
    units.forEach(unit => els.list.appendChild(renderCard(unit)));
    els.empty.hidden = units.length !== 0;
  }

  function render() {
    updateStats();
    renderGroups();
    renderAchievements();
  }

  function escapeHtml(value) {
    return String(value ?? "").replace(/[&<>'"]/g, char => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", "'": "&#39;", '"': "&quot;" })[char]);
  }
  function formatDate(value) {
    try { return new Intl.DateTimeFormat("zh-CN", { year: "numeric", month: "2-digit", day: "2-digit" }).format(new Date(value)); }
    catch (_) { return value; }
  }
  function downloadJson(value, name) {
    const blob = new Blob([JSON.stringify(value, null, 2)], { type: "application/json;charset=utf-8" });
    const url = URL.createObjectURL(blob);
    const link = document.createElement("a");
    link.href = url; link.download = name; link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }
  function orderedCompletedIds() {
    return allAchievements.map(item => Number(item.id)).filter(id => completed.has(id));
  }
  function moealkyneProgress() {
    const output = [];
    const seenSerials = new Set();
    const missing = [];
    allAchievements.forEach(item => {
      if (!completed.has(Number(item.id))) return;
      const mapping = item.moealkyne;
      if (!mapping?.name || !mapping?.serialNumber) {
        missing.push(Number(item.id));
        return;
      }
      if (seenSerials.has(mapping.serialNumber)) return;
      seenSerials.add(mapping.serialNumber);
      output.push({
        name: mapping.name,
        serial_number: mapping.serialNumber,
        is_completed: true,
        completed_at: item.finishTimeLocal || null
      });
    });
    return { output, missing };
  }

  function importParsed(parsed) {
    let ids = [];
    if (Array.isArray(parsed)) {
      ids = parsed.map(Number);
    } else if (parsed?.AchievementInfoResponse?.achievement_group_info_list) {
      const entries = parsed.AchievementInfoResponse.achievement_group_info_list.flatMap(group => group.achievement_entry_list || []);
      ids = entries.filter(item => Number(item.finish_time || 0) > 0).map(item => Number(item.id));
      applyDetails(entries, true);
      const stars = parsed.AchievementInfoResponse.achievement_finished_star;
      if (Number.isFinite(stars) && stars >= 0) data.summary.earnedStars = stars;
    } else if (Array.isArray(parsed?.groups)) {
      const entries = parsed.groups.flatMap(group => group.achievements || []);
      ids = entries.filter(item => item.completed).map(item => Number(item.id));
      applyDetails(entries);
      if (Number.isFinite(parsed.summary?.earnedStars)) data.summary.earnedStars = parsed.summary.earnedStars;
    } else throw new Error("格式不受支持");
    completed = normalizeCompleted(ids);
    const saved = save(); render();
    showToast(`导入成功：识别 ${effectiveCompleted()} / ${data.summary.officialCount} 项成就${saved ? "" : "（浏览器未允许保存，请导出备份）"}`);
  }

  async function importJson(file) {
    try {
      importParsed(JSON.parse(await file.text()));
    } catch (error) {
      showToast(`导入失败：${error.message || error}`);
    } finally { els.file.value = ""; }
  }

  Array.from(new Set(allAchievements.map(item => item.version).filter(Boolean)))
    .sort((a, b) => a.localeCompare(b, undefined, { numeric: true }))
    .forEach(version => {
      const option = document.createElement("option"); option.value = version; option.textContent = `版本 ${version}`; els.version.appendChild(option);
    });
  els.search.addEventListener("input", event => { search = event.target.value; renderAchievements(); });
  els.completion.addEventListener("change", event => { completionFilter = event.target.value; renderAchievements(); });
  els.version.addEventListener("change", event => { versionFilter = event.target.value; renderAchievements(); });
  els.hidden.addEventListener("change", event => { hiddenFilter = event.target.value; renderAchievements(); });
  $("allGroupsButton").addEventListener("click", () => { selectedGroup = "all"; render(); });
  $("importButton").addEventListener("click", () => els.file.click());
  els.file.addEventListener("change", event => event.target.files[0] && importJson(event.target.files[0]));
  $("exportTrackerButton").addEventListener("click", () => {
    const ids = orderedCompletedIds();
    const supported = ids.map(id => Number(achievementById.get(id)?.trackerId ?? id));
    downloadJson(supported, `${new Date().toISOString().slice(0, 10)}_wuwatracker-achievements.json`);
    showToast(`已导出 ${supported.length} 项，可直接导入 WuWa Tracker`);
  });
  $("exportMoealkyneButton").addEventListener("click", () => {
    const { output, missing } = moealkyneProgress();
    if (missing.length) {
      showToast(`泰缇斯映射缺失：${missing.slice(0, 5).join(", ")}`);
      return;
    }
    downloadJson(output, `${new Date().toISOString().slice(0, 10)}_泰缇斯成就进度.json`);
    showToast(`已导出 ${output.length} 项，可直接导入泰缇斯`);
  });
  $("exportReadableButton").addEventListener("click", () => {
    const output = JSON.parse(JSON.stringify(data));
    output.groups.flatMap(group => group.achievements).forEach(item => item.completed = completed.has(Number(item.id)));
    output.summary.completed = effectiveCompleted();
    downloadJson(output, `${new Date().toISOString().slice(0, 10)}_鸣潮成就可读备份.json`);
    showToast("可读备份已导出");
  });

  restoreDetails();
  render();
  // A file:// shell launch may omit the query, and browsers can isolate storage
  // for different file URLs. The desktop bridge therefore marks each capture
  // by content hash; import it once from either entry, not on every refresh.
  const latest = window.__WUWA_LATEST_CAPTURE__;
  const meta = window.__WUWA_LATEST_CAPTURE_META__;
  const explicitImport = new URLSearchParams(window.location.search).get("import") === "latest";
  if (latest && (explicitImport || meta?.autoImport === true || !hasSavedCompleted)) {
    try {
      // Legacy bridge scripts have no metadata. This fingerprint is only a
      // change detector (not a security check), and retains old import support.
      let id = meta?.id;
      if (!id) {
        const json = JSON.stringify(latest);
        let hash = 2166136261;
        for (let i = 0; i < json.length; i++) hash = Math.imul(hash ^ json.charCodeAt(i), 16777619);
        id = `legacy-${json.length}-${hash >>> 0}`;
      }
      let previous;
      try { previous = localStorage.getItem(captureStorageKey); } catch (_) {}
      if (previous !== id || !hasSavedCompleted) {
        importParsed(latest);
        try { localStorage.setItem(captureStorageKey, id); } catch (_) {}
      }
    } catch (error) {
      showToast(`自动导入失败：${error.message || error}`);
    }
  } else if (explicitImport && !latest) {
    showToast("自动导入失败：没有可导入的最新成就文件");
  }
})();
