// Append after the planner's initial render(), in its classic script scope.
;(() => {
  'use strict';
  if (window !== window.top || location.origin !== 'http://127.0.0.1:48372' ||
      location.pathname !== '/' || location.search) return;

  document.title = 'PokéCatch · 训练家助手';
  const sessionKey = 'pcdock.page.v1';
  const revisionKey = 'pcdock.revision.v1';
  const supplied = /^#pcdock=([0-9a-f]{64})$/.exec(location.hash);
  let token = supplied?.[1];
  if (supplied) {
    history.replaceState(null, '', '/');
    try { sessionStorage.setItem(sessionKey, token); } catch { /* usable until reload */ }
  } else if (!location.hash && performance.getEntriesByType('navigation')[0]?.type === 'reload') {
    try { token = sessionStorage.getItem(sessionKey); } catch { return; }
  }
  if (!token || !/^[0-9a-f]{64}$/.test(token)) return;

  // The planner already persists a per-profile device marker locally but
  // omits it from manual backups. This reserved marker is scoped to the dock
  // origin and one Edge data directory. Never use a user's alias as identity.
  const marker = '00000000000000000000000000000000';
  const bar = document.createElement('div'), panel = document.createElement('div');
  const status = document.createElement('span'), revert = document.createElement('button');
  bar.id = 'dockStatus';
  bar.className = 'shell';
  bar.style.marginTop = '16px';
  panel.className = 'syncNote';
  const source = document.currentScript?.dataset?.planner;
  if (source) {
    const tag = document.createElement('small');
    tag.style.cssText = 'flex-shrink:0;font-size:12px;border:1px solid currentColor;border-radius:6px;padding:2px 6px';
    tag.textContent = source === 'online' ? '线上版' : source === 'cached' ? '上次在线版' : '内置备用版';
    tag.title = source === 'online' ? '助手页面来自 pokecatch-boxsync.pages.dev，刷新可检查更新'
      : '暂时未能加载最新助手页面，刷新可重试。仍可同步数据。';
    if (source !== 'online') tag.style.color = 'var(--gold)';
    panel.append(tag);
  }
  status.setAttribute('role', 'status');
  revert.className = 'link';
  revert.type = 'button';
  revert.textContent = '撤销本次导入';
  revert.hidden = true;
  panel.append(status, revert);
  bar.append(panel);
  $('main').before(bar);

  let revision = '', ack = '', failures = 0, busy = false, stopped = false, wake = false;
  let undo = null, timer, note = '正在连接启动器…';
  function display(text) {
    if (status.textContent !== text) status.textContent = text;
  }
  function banner(text) { note = text; display(text); }
  function halt(text) { stopped = true; clearTimeout(timer); display(text); }
  display(note);

  function storageMatches() {
    if (!safeToSave || !localOK) return false;
    try {
      const saved = JSON.parse(localStorage.getItem(boxKey));
      if (!saved) return profiles.length === 1 && !current().device && !current().items.size;
      return localStorage.getItem(boxKey)===savedBoxRaw &&
        JSON.stringify(saved.profiles) === JSON.stringify(JSON.parse(pack()).profiles) &&
        profiles.every((p, i) => (saved.devices?.[i] || '') === (p.device || ''));
    } catch { return false; }
  }
  function refresh() { bx.page = 0; resetPages(); render(); }
  revert.addEventListener('click', () => {
    const previous = undo;
    undo = null;
    revert.hidden = true;
    if (!previous || previous.after !== pack() || !storageMatches() || !state.useBox ||
        previous.target.expedition!==previous.applied||previous.target.training!==previous.training) {
      banner('档案已有变化，已保留当前修改。');
      return;
    }
    restoreSnapshot(previous.snapshot,previous.origin,previous.useBox);
    if (previous.fresh) profiles.pop();
    if (!persist()) {
      if(previous.fresh) profiles.push(previous.target);
      swapSnapshot(previous.target,previous.items,previous.sync);
      refresh();
      halt('撤销未保存。请刷新后查看最新档案。');
      return;
    }
    refresh();
    // Keep the applied revision. Undo must survive both polling and reload.
    banner('已撤销本次导入，等待启动器下次更新。');
  });

  function apply(box) {
    if (box?.format !== 'pc-box-1' || box.ownedOnly !== true ||
        !Array.isArray(box.mons) || !box.mons.length || box.mons.length > 20000) return false;
    const {entries, unknown} = BoxIO.parse(JSON.stringify(box), dexIds);
    if (!entries.length || unknown.length) return false;
    const items = makeProfile('',entries).items;
    const sync = profileSync(items,box.expedition,box.training);
    if(box.publicCard&&typeof attachTrainerCard==='function')attachTrainerCard(sync,box.publicCard,'dock');
    if (!storageMatches()) {
      halt('本机档案已变化或无法保存。请检查浏览器存储并刷新助手页面。');
      return false;
    }
    let target = profiles.find(p => p.device === marker);
    const origin = current(), fresh = !target;
    if (fresh) {
      if (profiles.length >= 100) {
        halt('已达 100 个档案。请先备份并整理档案，再刷新助手页面。');
        return false;
      }
      let name = '启动器 Box', n = 1;
      while (profiles.some(p => p.name === name)) name = '启动器 Box (' + (++n) + ')';
      target = makeProfile(name);
      target.device = marker;
      profiles.push(target);
    }
    undo = {target, origin, fresh, items, sync, useBox: state.useBox};
    undo.snapshot=swapSnapshot(target,items,sync);
    if (!persist()) {
      restoreSnapshot(undo.snapshot,origin,undo.useBox);
      if(fresh) profiles.pop();
      undo=null;
      revert.hidden=true;
      refresh();
      halt('本机档案已变化或存储空间不足，同步未保存。请刷新后重试。');
      return false;
    }
    undo.applied=target.expedition;
    undo.training=target.training;
    refresh();
    undo.after = pack();
    revert.hidden = false;
    banner('已同步到「' + target.name + '」 · ' + summaryCounts(target.items) + (target.training?' · 含个体养成':''));
    return true;
  }

  async function post(path, value) {
    const controller = new AbortController();
    const timeout = setTimeout(() => controller.abort(), 4500);
    try {
      const response = await fetch('/dock/' + path, {
        method: 'POST', mode: 'same-origin', credentials: 'omit', redirect: 'error',
        // Suppress Referer without turning the same-origin POST Origin into null.
        cache: 'no-store', referrer: '', referrerPolicy: 'same-origin', signal: controller.signal,
        headers: {'Content-Type': 'application/json', 'X-PC-Dock': token},
        body: JSON.stringify({revision: value})
      });
      if (!response.ok) throw Error();
      if (path === 'ack' || response.status === 204) return null;
      return await response.json();
    } finally { clearTimeout(timeout); }
  }
  async function sync() {
    if (stopped) return;
    if (busy) { wake = true; return; }
    busy = true;
    clearTimeout(timer);
    try {
      if (!ack) {
        const data = await post('poll', revision);
        if (data !== null) {
          if (typeof data?.revision !== 'string' || !/^[0-9a-f]{32}$/.test(data.revision)) throw Error();
          if (data.revision !== revision) {
            if (data.revision !== localStorage.getItem(revisionKey)) {
              // An open confirmation dialog may target a manual profile.
              if ($('dialog').open) { display('收到新 Box，关闭对话框后自动导入。'); return; }
              let ok = false;
              try { ok = apply(data.box); } catch { /* never expose raw JSON parse errors */ }
              if (!ok) {
                if (!stopped) display('未能导入此 Box，请确认图鉴版本和收藏格式。');
                return;
              }
              try { localStorage.setItem(revisionKey, data.revision); }
              catch { halt('导入完成，但未能记录版本。请检查浏览器存储。'); return; }
            } else banner('本次更新已处理，保留当前档案。');
            revision = ack = data.revision;
          }
        } else if (!revision) note = '已连接启动器，等待导入 Box。';
      }
      if (ack) { await post('ack', ack); ack = ''; }
      failures = 0;
      display(note);
    } catch {
      if (++failures >= 5) halt('连接已暂停。请确认启动器仍在运行，再刷新助手页面。');
      else display((ack ? '导入已完成，正在重试确认' : '正在重新连接启动器') + '（' + failures + '/5）');
    } finally {
      busy = false;
      if (!stopped) timer = setTimeout(sync, wake ? 0 : 1500);
      wake = false;
    }
  }
  document.addEventListener('visibilitychange', () => { if (!document.hidden) sync(); });
  window.addEventListener('focus', sync);
  $('dialog').addEventListener('close', sync);
  sync();
})();
