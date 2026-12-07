(() => {
  const $ = (id) => document.getElementById(id);

  const state = {
    authenticated: false,
    fleetOnline: false,
    overview: null,
    activeTab: 'accounts',
    statusFilter: 'all',
    searchQuery: '',
    viewMode: 'list',
    remoteTarget: '',
    streamTimer: null,
    streaming: false,
    lastBlobUrl: null,
    kbCapture: false,
    fgMode: false,
    padsVisible: false,
    heldKeys: new Set(),
    deferredInstallPrompt: null,
    pollTimer: null
  };

  function toast(msg, isError = false) {
    const el = document.createElement('div');
    el.className = 'toast' + (isError ? ' err' : '');
    el.textContent = msg;
    $('toastStack').appendChild(el);
    setTimeout(() => el.remove(), 3200);
  }

  async function api(url, opts = {}) {
    const res = await fetch(url, {
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', ...(opts.headers || {}) },
      ...opts
    });
    if (res.status === 401) { showLogin(); throw new Error('Session expired'); }
    const data = await res.json().catch(() => ({}));
    if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);
    return data;
  }

  function showLogin() {
    state.authenticated = false;
    stopStream();
    clearInterval(state.pollTimer);
    $('appShell').classList.add('hidden');
    $('loginScreen').classList.remove('hidden');
  }

  function showApp() {
    state.authenticated = true;
    $('loginScreen').classList.add('hidden');
    $('appShell').classList.remove('hidden');
    refreshOverview();
    loadScriptsList();
    clearInterval(state.pollTimer);
    state.pollTimer = setInterval(refreshOverview, 3000);
  }

  function switchTab(tabName) {
    state.activeTab = tabName;
    document.querySelectorAll('.nav-item, .mnav-btn').forEach((b) => b.classList.toggle('active', b.dataset.tab === tabName));
    document.querySelectorAll('.tab-panel').forEach((p) => p.classList.toggle('active', p.id === `tab-${tabName}`));
    if (tabName === 'remote') {
      if (!state.remoteTarget) {
        const running = (state.overview?.accountsData?.accounts || []).find((a) => a.pid > 0);
        if (running) selectRemoteAccount(running.accountId);
      } else {
        startStream();
      }
    } else {
      stopStream();
    }
    if (tabName === 'logs') refreshLogs();
    if (tabName === 'scripts') loadScriptsList();
  }

  document.querySelectorAll('.nav-item, .mnav-btn').forEach((btn) => btn.addEventListener('click', () => switchTab(btn.dataset.tab)));

  $('toggleTargetBarBtn').addEventListener('click', () => {
    const hidden = $('targetDrawer').classList.toggle('hidden');
    $('toggleTargetBarBtn').textContent = hidden ? 'Target Place / Server ▾' : 'Target Place / Server ▴';
  });

  $('accStatusTabs').addEventListener('click', (e) => {
    const btn = e.target.closest('button[data-filter]');
    if (!btn) return;
    state.statusFilter = btn.dataset.filter;
    document.querySelectorAll('#accStatusTabs .seg-btn').forEach((b) => b.classList.toggle('active', b === btn));
    rerenderAccountsFromState();
  });

  $('accSearchInput').addEventListener('input', (e) => {
    state.searchQuery = e.target.value.trim().toLowerCase();
    rerenderAccountsFromState();
  });

  $('viewModeBtn').addEventListener('click', () => {
    state.viewMode = state.viewMode === 'list' ? 'cards' : 'list';
    $('viewModeBtn').textContent = state.viewMode === 'list' ? 'View: List' : 'View: Cards';
    rerenderAccountsFromState();
  });

  $('loginForm').addEventListener('submit', async (e) => {
    e.preventDefault();
    $('loginError').classList.add('hidden');
    try {
      await fetch('/api/auth/login', {
        method: 'POST',
        credentials: 'same-origin',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ password: $('loginPassword').value })
      }).then(async (r) => {
        const d = await r.json().catch(() => ({}));
        if (!r.ok) throw new Error(d.error || 'Login failed');
      });
      $('loginPassword').value = '';
      showApp();
    } catch (err) {
      $('loginError').textContent = err.message;
      $('loginError').classList.remove('hidden');
    }
  });

  $('logoutBtn').addEventListener('click', async () => {
    await fetch('/api/auth/logout', { method: 'POST', credentials: 'same-origin' }).catch(() => {});
    showLogin();
  });

  $('changePwForm').addEventListener('submit', async (e) => {
    e.preventDefault();
    try {
      await api('/api/auth/change-password', {
        method: 'POST',
        body: JSON.stringify({ currentPassword: $('curPwInput').value, newPassword: $('newPwInput').value })
      });
      $('curPwInput').value = '';
      $('newPwInput').value = '';
      toast('Password updated');
    } catch (err) { toast(err.message, true); }
  });

  async function startFleetOnPc() {
    try {
      const r = await api('/api/host/start-fleet', { method: 'POST', body: '{}' });
      toast(r.alreadyRunning ? 'Fleet is already running' : 'Starting Fleet on host PC...');
      setTimeout(refreshOverview, 2200);
    } catch (err) { toast(err.message, true); }
  }
  $('startFleetBtn').addEventListener('click', startFleetOnPc);
  $('mobileStartFleetBtn').addEventListener('click', startFleetOnPc);

  async function refreshOverview() {
    if (!state.authenticated) return;
    try {
      const [host, ov] = await Promise.all([api('/api/host'), api('/api/fleet/overview')]);
      state.overview = ov;
      state.fleetOnline = !!ov.fleetOnline;

      $('pcNameLabel').textContent = `${host.hostname} · ${host.freeMemGb} GB free`;
      $('mobileHostSub').textContent = `${host.hostname} · ${host.freeMemGb} GB free`;

      const online = !!ov.fleetOnline;
      $('fleetBadge').textContent = online ? 'Fleet Online' : 'Fleet Offline';
      $('fleetBadge').className = 'status-badge ' + (online ? 'online' : 'offline');
      $('mobileFleetBadge').textContent = online ? 'Online' : 'Offline';
      $('mobileFleetBadge').className = 'status-badge ' + (online ? 'online' : 'offline');
      $('startFleetBtn').classList.toggle('hidden', online || !host.fleetExeFound);
      $('mobileStartFleetBtn').classList.toggle('hidden', online || !host.fleetExeFound);

      const st = ov.status || {};
      const accounts = ov.accountsData?.accounts || [];
      const running = accounts.filter((a) => a.pid > 0);
      const bridged = running.filter((a) => a.executorConnected);

      $('fleetStatsMini').textContent = online ? `${running.length} active · ${Math.round(st.totalRamMb || 0)} MB` : 'Host Ready';
      $('kpiRunning').textContent = `${running.length} / ${accounts.length}`;
      $('kpiBridge').textContent = `${bridged.length}`;
      $('kpiRam').textContent = `${Math.round(st.totalRamMb || 0)} MB`;
      $('kpiWeao').textContent = st.weao?.currentWindows ? String(st.weao.currentWindows).slice(0, 12) : '--';

      const savedSel = $('savedPlacesSelect');
      const curSaved = savedSel.value;
      const saved = ov.accountsData?.savedPlaces || [];
      savedSel.innerHTML = '<option value="">Presets...</option>' +
        saved.map((p) => `<option value="${p.placeId}">${escapeHtml(p.name)} (${p.placeId})</option>`).join('');
      if (curSaved) savedSel.value = curSaved;
      if (!$('launchPlaceInput').value && ov.accountsData?.defaultPlaceId) {
        $('launchPlaceInput').placeholder = `Default: ${ov.accountsData.defaultPlaceId}`;
      }

      const grpSel = $('groupFilterSelect');
      const prevGrp = grpSel.value || 'all';
      const groups = ov.accountsData?.groups || ['Default'];
      grpSel.innerHTML = '<option value="all">All Groups</option>' +
        groups.map((g) => `<option value="${escapeHtml(g)}">${escapeHtml(g)}</option>`).join('');
      if ([...grpSel.options].some((o) => o.value === prevGrp)) grpSel.value = prevGrp;

      const execSel = $('execTargetSelect');
      const prevExec = execSel.value || 'all';
      const allowedRunning = running.filter((a) => !a.isClean);
      const cleanRunning = running.filter((a) => a.isClean);
      execSel.innerHTML = '<option value="all">All Allowed Accounts</option>' +
        allowedRunning.map((a) => `<option value="${a.accountId}">${escapeHtml(a.username)} (${escapeHtml(a.statusDetail || '')})</option>`).join('') +
        cleanRunning.map((a) => `<option value="${a.accountId}" disabled>${escapeHtml(a.username)} [CLEAN - Executor disabled]</option>`).join('');
      if ([...execSel.options].some((o) => o.value === prevExec && !o.disabled)) execSel.value = prevExec;
      $('executeScriptBtn').disabled = allowedRunning.length === 0;
      $('executeScriptBtn').title = allowedRunning.length === 0 ? 'No Executor-Allowed account is running' : '';
      updateRemoteExecutorCapability(accounts);

      if (ov.accountsData?.activeExecutor) {
        $('executorInfoLabel').textContent = `Active Executor: ${ov.accountsData.activeExecutor.Name || ov.accountsData.activeExecutor.name || 'Executor'}`;
      }

      rerenderAccountsFromState();
      renderRemoteChips(running);
    } catch { }
  }

  function escapeHtml(s) {
    return String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  }

  function rerenderAccountsFromState() {
    renderAccountsGrouped(state.overview?.accountsData?.accounts || []);
  }

  function renderAccountItemHtml(a) {
    const running = a.pid > 0;
    const inGame = a.status === 'InGame';
    const dotCls = inGame ? 'acc-dot ingame' : (running ? 'acc-dot starting' : 'acc-dot');
    const pillCls = inGame ? 'pill pill-ingame' : (running ? 'pill pill-starting' : 'pill');
    const statusText = running ? (a.statusDetail || a.status) : 'Offline';
    const modeBadge = a.isClean
      ? '<span class="pill pill-clean">CLEAN</span>'
      : (running ? (a.executorConnected ? '<span class="pill pill-ingame">Bridge</span>' : '<span class="pill pill-starting">Wait Bridge</span>') : '');
    const metricsText = running
      ? `PID ${a.pid} · ${a.ramMb} MB · ${escapeHtml(a.uptime || '--')}`
      : `Place ${a.targetPlaceId || 'Default'}`;
    const actionsHtml = !running
      ? `<button class="btn btn-primary btn-xs" data-act="launch" data-id="${a.accountId}">Launch</button>`
      : `<button class="btn btn-accent btn-xs" data-act="remote" data-id="${a.accountId}">Remote</button>
         <button class="btn btn-secondary btn-xs" data-act="restart" data-id="${a.accountId}">Restart</button>
         <button class="btn btn-danger btn-xs" data-act="stop" data-id="${a.accountId}">Stop</button>`;

    if (state.viewMode === 'cards') {
      return `
        <div class="acc-card">
          <div class="acc-top">
            <div class="acc-main">
              <span class="${dotCls}"></span>
              <div>
                <div class="acc-name">${escapeHtml(a.alias || a.username)}</div>
                <div class="acc-sub">@${escapeHtml(a.username)}</div>
              </div>
            </div>
            <span class="${pillCls}">${escapeHtml(statusText)}</span>
          </div>
          <div class="acc-badges">${modeBadge} <span class="mono-sm">${metricsText}</span></div>
          <div class="acc-actions">${actionsHtml}</div>
        </div>
      `;
    }

    return `
      <div class="acc-row">
        <div class="acc-main">
          <span class="${dotCls}"></span>
          <div style="min-width:0">
            <div class="acc-name">${escapeHtml(a.alias || a.username)}</div>
            <div class="acc-sub">@${escapeHtml(a.username)}</div>
          </div>
        </div>
        <div class="acc-badges">
          <span class="${pillCls}">${escapeHtml(statusText)}</span>
          ${modeBadge}
        </div>
        <div class="acc-metrics">${metricsText}</div>
        <div class="acc-row-actions">${actionsHtml}</div>
      </div>
    `;
  }

  function renderAccountsGrouped(accounts) {
    const grid = $('accountsGrid');
    let list = accounts.slice();
    if (state.statusFilter === 'running') list = list.filter((a) => a.pid > 0);
    if (state.statusFilter === 'offline') list = list.filter((a) => a.pid <= 0);
    if (state.searchQuery) {
      list = list.filter((a) =>
        (a.username || '').toLowerCase().includes(state.searchQuery) ||
        (a.alias || '').toLowerCase().includes(state.searchQuery) ||
        (a.groupName || '').toLowerCase().includes(state.searchQuery));
    }

    if (!list.length) {
      grid.innerHTML = '<div class="card glass muted">No accounts match this filter.</div>';
      return;
    }

    const groups = new Map();
    for (const a of list) {
      const g = a.groupName || 'Default';
      if (!groups.has(g)) groups.set(g, []);
      groups.get(g).push(a);
    }

    grid.innerHTML = [...groups.entries()].map(([grpName, items]) => {
      const activeCount = items.filter((i) => i.pid > 0).length;
      const bodyCls = state.viewMode === 'cards' ? 'accounts-cards-grid' : 'acc-list';
      return `
        <div class="group-block glass">
          <div class="group-head">
            <div class="group-title">
              <span>${escapeHtml(grpName)}</span>
              <span class="pill ${activeCount > 0 ? 'pill-ingame' : ''}">${activeCount} / ${items.length} active</span>
            </div>
            <div class="group-actions">
              <button class="btn btn-primary btn-xs" data-grp-act="launch" data-grp="${escapeHtml(grpName)}">Launch Group</button>
              <button class="btn btn-danger btn-xs" data-grp-act="stop" data-grp="${escapeHtml(grpName)}" ${activeCount === 0 ? 'disabled' : ''}>Stop</button>
            </div>
          </div>
          <div class="${bodyCls}">
            ${items.map(renderAccountItemHtml).join('')}
          </div>
        </div>
      `;
    }).join('');
  }

  $('accountsGrid').addEventListener('click', async (e) => {
    const grpBtn = e.target.closest('button[data-grp-act]');
    if (grpBtn) {
      const act = grpBtn.dataset.grpAct;
      const grp = grpBtn.dataset.grp;
      try {
        if (act === 'launch') {
          const placeId = Number($('launchPlaceInput').value.trim()) || 0;
          const jobId = $('launchJobInput').value.trim() || null;
          await api('/api/fleet/launch', { method: 'POST', body: JSON.stringify({ target: `group:${grp}`, placeId, jobId }) });
          toast(`Launching '${grp}'...`);
        } else {
          await api('/api/fleet/stop', { method: 'POST', body: JSON.stringify({ target: `group:${grp}` }) });
          toast(`Stopped '${grp}'`);
        }
        refreshOverview();
      } catch (err) { toast(err.message, true); }
      return;
    }

    const btn = e.target.closest('button[data-act]');
    if (!btn) return;
    const act = btn.dataset.act;
    const id = btn.dataset.id;
    try {
      if (act === 'launch') {
        const placeId = Number($('launchPlaceInput').value.trim()) || 0;
        const jobId = $('launchJobInput').value.trim() || null;
        toast('Launching account...');
        await api('/api/fleet/launch', { method: 'POST', body: JSON.stringify({ target: id, placeId, jobId }) });
        refreshOverview();
      } else if (act === 'stop') {
        await api('/api/fleet/stop', { method: 'POST', body: JSON.stringify({ target: id }) });
        toast('Account stopped');
        refreshOverview();
      } else if (act === 'restart') {
        await api('/api/fleet/restart', { method: 'POST', body: JSON.stringify({ target: id }) });
        toast('Restarting account...');
        refreshOverview();
      } else if (act === 'remote') {
        selectRemoteAccount(id);
        switchTab('remote');
      }
    } catch (err) { toast(err.message, true); }
  });

  $('savedPlacesSelect').addEventListener('change', (e) => { if (e.target.value) $('launchPlaceInput').value = e.target.value; });

  $('launchAllBtn').addEventListener('click', async () => {
    try {
      const placeId = Number($('launchPlaceInput').value.trim()) || 0;
      const jobId = $('launchJobInput').value.trim() || null;
      await api('/api/fleet/launch', { method: 'POST', body: JSON.stringify({ target: 'all', placeId, jobId }) });
      toast('Launching all enabled accounts...');
      refreshOverview();
    } catch (err) { toast(err.message, true); }
  });

  $('launchGroupBtn').addEventListener('click', async () => {
    try {
      const grp = $('groupFilterSelect').value || 'all';
      const target = grp === 'all' ? 'all' : `group:${grp}`;
      const placeId = Number($('launchPlaceInput').value.trim()) || 0;
      const jobId = $('launchJobInput').value.trim() || null;
      await api('/api/fleet/launch', { method: 'POST', body: JSON.stringify({ target, placeId, jobId }) });
      toast(`Launching ${grp}...`);
      refreshOverview();
    } catch (err) { toast(err.message, true); }
  });

  $('stopAllBtn').addEventListener('click', async () => {
    try {
      await api('/api/fleet/stop', { method: 'POST', body: JSON.stringify({ target: 'all' }) });
      toast('Stopped all instances');
      refreshOverview();
    } catch (err) { toast(err.message, true); }
  });

  // Remote Control
  function updateRemoteExecutorCapability(accounts) {
    const acc = (accounts || []).find((a) => a.accountId === state.remoteTarget);
    const luaInput = $('remoteQuickLuaInput');
    const luaBtn = $('remoteQuickLuaForm')?.querySelector('button[type="submit"]');
    const disabled = !acc || !!acc.isClean;
    if (luaInput) {
      luaInput.disabled = disabled;
      luaInput.placeholder = acc?.isClean
        ? 'Disabled (CLEAN / NO EXEC account)'
        : 'Quick Lua e.g. print("hi")';
    }
    if (luaBtn) {
      luaBtn.disabled = disabled;
      luaBtn.style.opacity = disabled ? '0.4' : '';
    }
  }

  function renderRemoteChips(running) {
    const box = $('remoteAccountChips');
    if (!running.length) { box.innerHTML = '<span class="muted">No running Roblox instance</span>'; return; }
    box.innerHTML = running.map((a) => `
      <button class="chip-btn ${state.remoteTarget === a.accountId ? 'active' : ''}" data-remote-id="${a.accountId}">
        <span class="chip-dot"></span><span>${escapeHtml(a.alias || a.username)}</span>
      </button>
    `).join('');
  }

  $('remoteAccountChips').addEventListener('click', (e) => {
    const btn = e.target.closest('button[data-remote-id]');
    if (btn) selectRemoteAccount(btn.dataset.remoteId);
  });

  function selectRemoteAccount(accountId) {
    releaseAllKeys();
    state.remoteTarget = accountId;
    const accounts = state.overview?.accountsData?.accounts || [];
    renderRemoteChips(accounts.filter((a) => a.pid > 0));
    updateRemoteExecutorCapability(accounts);
    $('remotePlaceholder').classList.add('hidden');
    if (state.activeTab === 'remote') startStream();
  }

  function startStream() { if (state.remoteTarget) { state.streaming = true; scheduleNextFrame(0); } }
  function stopStream() { state.streaming = false; clearTimeout(state.streamTimer); releaseAllKeys(); }
  function scheduleNextFrame(delayMs) {
    clearTimeout(state.streamTimer);
    if (state.streaming && state.activeTab === 'remote' && state.remoteTarget) state.streamTimer = setTimeout(fetchFrame, delayMs);
  }

  async function fetchFrame() {
    if (!state.streaming || !state.remoteTarget) return;
    const t0 = performance.now();
    const [w, q] = ($('streamQualitySelect').value || '1280:85').split(':');
    try {
      const fgParam = state.fgMode ? '&fg=1' : '';
      const resp = await fetch(`/api/fleet/viewport?target=${encodeURIComponent(state.remoteTarget)}&w=${w}&q=${q}&focus=1${fgParam}&ts=${Date.now()}`, {
        credentials: 'same-origin'
      });
      if (!resp.ok) { $('streamStat').textContent = `Waiting (${resp.status})`; scheduleNextFrame(450); return; }
      const blob = await resp.blob();
      const dt = Math.max(1, Math.round(performance.now() - t0));
      const url = URL.createObjectURL(blob);
      $('remoteFrame').src = url;
      if (state.lastBlobUrl) URL.revokeObjectURL(state.lastBlobUrl);
      state.lastBlobUrl = url;
      $('remotePlaceholder').classList.add('hidden');
      $('streamStat').textContent = `${Math.min(30, Math.round(1000 / Math.max(45, dt)))} FPS · ${dt} ms`;
      scheduleNextFrame(35);
    } catch {
      $('streamStat').textContent = 'Stream Error';
      scheduleNextFrame(600);
    }
  }

  function sendInput(payload) {
    if (!state.remoteTarget) return;
    fetch('/api/fleet/input', {
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ target: state.remoteTarget, fg: state.fgMode, ...payload })
    }).catch(() => {});
  }

  function sendKey(key, action) {
    if (!state.remoteTarget) return;
    if (action === 'keydown') state.heldKeys.add(key);
    if (action === 'keyup') state.heldKeys.delete(key);
    sendInput({ kind: action, key });
  }

  function releaseAllKeys() {
    if (state.heldKeys.size > 0 && state.remoteTarget) sendInput({ kind: 'reset_keys' });
    state.heldKeys.clear();
  }

  function getNormalizedCoords(clientX, clientY) {
    const img = $('remoteFrame');
    const wrap = $('viewportWrap').getBoundingClientRect();
    const natW = img.naturalWidth || 16;
    const natH = img.naturalHeight || 9;
    const wrapRatio = wrap.width / wrap.height;
    const imgRatio = natW / natH;
    let drawW = wrap.width, drawH = wrap.height, offX = 0, offY = 0;
    if (imgRatio > wrapRatio) { drawH = wrap.width / imgRatio; offY = (wrap.height - drawH) / 2; }
    else { drawW = wrap.height * imgRatio; offX = (wrap.width - drawW) / 2; }
    return {
      x: Math.max(0, Math.min(1, (clientX - wrap.left - offX) / Math.max(1, drawW))),
      y: Math.max(0, Math.min(1, (clientY - wrap.top - offY) / Math.max(1, drawH)))
    };
  }

  function showTapRipple(clientX, clientY) {
    const wrap = $('viewportWrap');
    const r = wrap.getBoundingClientRect();
    const dot = document.createElement('div');
    dot.className = 'tap-ripple';
    dot.style.left = `${clientX - r.left}px`;
    dot.style.top = `${clientY - r.top}px`;
    wrap.appendChild(dot);
    setTimeout(() => dot.remove(), 380);
  }

  const vp = $('viewportWrap');
  let pointerState = null;
  vp.addEventListener('contextmenu', (e) => e.preventDefault());

  vp.addEventListener('pointerdown', (e) => {
    if (e.target.closest('.joystick-zone') || e.target.closest('.touch-btn')) return;
    if (!state.remoteTarget) return;
    try { vp.setPointerCapture(e.pointerId); } catch {}
    pointerState = {
      id: e.pointerId, isTouch: e.pointerType === 'touch', button: e.button,
      startX: e.clientX, startY: e.clientY, lastX: e.clientX, lastY: e.clientY,
      moved: false, dragButtonDown: null
    };
  });

  let lastMoveSentAt = 0;
  vp.addEventListener('pointermove', (e) => {
    if (!pointerState || pointerState.id !== e.pointerId) return;
    const dxTotal = e.clientX - pointerState.startX;
    const dyTotal = e.clientY - pointerState.startY;
    const dx = Math.round(e.clientX - pointerState.lastX);
    const dy = Math.round(e.clientY - pointerState.lastY);

    if (!pointerState.moved && Math.hypot(dxTotal, dyTotal) > (pointerState.isTouch ? 16 : 6)) {
      pointerState.moved = true;
      const ptStart = getNormalizedCoords(pointerState.startX, pointerState.startY);
      const dragBtn = pointerState.button === 2 || pointerState.isTouch ? 'right' : 'left';
      pointerState.dragButtonDown = dragBtn;
      sendInput({ kind: 'mousedown', button: dragBtn, x: ptStart.x, y: ptStart.y });
    }

    const now = performance.now();
    if (pointerState.moved && (Math.abs(dx) > 0 || Math.abs(dy) > 0) && now - lastMoveSentAt > 28) {
      lastMoveSentAt = now;
      pointerState.lastX = e.clientX;
      pointerState.lastY = e.clientY;
      if (pointerState.dragButtonDown === 'right') {
        sendInput({ kind: 'mousedrag_rel', dx: dx * 2, dy: dy * 2 });
      } else {
        const pt = getNormalizedCoords(e.clientX, e.clientY);
        sendInput({ kind: 'mousemove', button: 'left_held', x: pt.x, y: pt.y });
      }
    }
  });

  function finishPointer(e) {
    if (!pointerState || pointerState.id !== e.pointerId) return;
    const ps = pointerState;
    pointerState = null;
    const pt = getNormalizedCoords(e.clientX, e.clientY);
    if (ps.moved && ps.dragButtonDown) {
      sendInput({ kind: 'mouseup', button: ps.dragButtonDown, x: pt.x, y: pt.y });
    } else if (!ps.moved) {
      showTapRipple(e.clientX, e.clientY);
      sendInput({ kind: 'click', button: ps.button === 2 ? 'right' : 'left', x: pt.x, y: pt.y });
    }
  }
  vp.addEventListener('pointerup', finishPointer);
  vp.addEventListener('pointercancel', finishPointer);

  vp.addEventListener('wheel', (e) => {
    if (!state.remoteTarget) return;
    e.preventDefault();
    const pt = getNormalizedCoords(e.clientX, e.clientY);
    sendInput({ kind: 'wheel', x: pt.x, y: pt.y, delta: e.deltaY < 0 ? 120 : -120 });
  }, { passive: false });

  const joyZone = $('joystickZone');
  const joyKnob = $('joystickKnob');
  let joyPointerId = null;
  let joyDirs = { W: false, A: false, S: false, D: false };

  function updateJoystick(clientX, clientY) {
    const rect = joyZone.getBoundingClientRect();
    const cx = rect.left + rect.width / 2;
    const cy = rect.top + rect.height / 2;
    const maxR = rect.width * 0.36;
    let dx = clientX - cx, dy = clientY - cy;
    const dist = Math.hypot(dx, dy);
    if (dist > maxR) { dx = (dx / dist) * maxR; dy = (dy / dist) * maxR; }
    joyKnob.style.transform = `translate(${Math.round(dx)}px, ${Math.round(dy)}px)`;
    const dead = maxR * 0.25;
    const next = { W: dy < -dead, S: dy > dead, A: dx < -dead, D: dx > dead };
    for (const k of ['W', 'A', 'S', 'D']) {
      if (next[k] !== joyDirs[k]) { joyDirs[k] = next[k]; sendKey(k, next[k] ? 'keydown' : 'keyup'); }
    }
  }

  function resetJoystick() {
    joyPointerId = null;
    joyKnob.style.transform = 'translate(0px, 0px)';
    for (const k of ['W', 'A', 'S', 'D']) { if (joyDirs[k]) { joyDirs[k] = false; sendKey(k, 'keyup'); } }
  }

  joyZone.addEventListener('pointerdown', (e) => { e.stopPropagation(); joyZone.setPointerCapture(e.pointerId); joyPointerId = e.pointerId; updateJoystick(e.clientX, e.clientY); });
  joyZone.addEventListener('pointermove', (e) => { if (joyPointerId === e.pointerId) updateJoystick(e.clientX, e.clientY); });
  joyZone.addEventListener('pointerup', (e) => { if (joyPointerId === e.pointerId) resetJoystick(); });
  joyZone.addEventListener('pointercancel', resetJoystick);

  document.querySelectorAll('.touch-btn').forEach((btn) => {
    const k = btn.dataset.key, wheel = btn.dataset.wheel;
    if (wheel) { btn.addEventListener('pointerdown', (e) => { e.stopPropagation(); sendInput({ kind: 'wheel', x: 0.5, y: 0.5, delta: Number(wheel) }); }); return; }
    if (!k) return;
    btn.addEventListener('pointerdown', (e) => { e.stopPropagation(); btn.setPointerCapture(e.pointerId); sendKey(k, 'keydown'); });
    const rel = (e) => { e.stopPropagation(); sendKey(k, 'keyup'); };
    btn.addEventListener('pointerup', rel);
    btn.addEventListener('pointercancel', rel);
  });

  $('toggleInputModeBtn').addEventListener('click', () => {
    state.fgMode = !state.fgMode;
    $('toggleInputModeBtn').textContent = state.fgMode ? 'Mouse: Direct (FG)' : 'Mouse: Free (BG)';
    $('toggleInputModeBtn').classList.toggle('btn-primary', state.fgMode);
    $('toggleInputModeBtn').classList.toggle('btn-secondary', !state.fgMode);
    toast(state.fgMode ? 'Direct mode enabled (uses real cursor)' : 'Background mode enabled (keeps desktop mouse free)');
  });

  $('togglePadsBtn').addEventListener('click', () => {
    state.padsVisible = !state.padsVisible;
    $('touchOverlay').classList.toggle('hidden', !state.padsVisible);
    $('togglePadsBtn').textContent = state.padsVisible ? 'Pads: ON' : 'Pads: OFF';
    $('togglePadsBtn').classList.toggle('btn-primary', state.padsVisible);
    $('togglePadsBtn').classList.toggle('btn-secondary', !state.padsVisible);
  });

  $('toggleKbBtn').addEventListener('click', () => {
    state.kbCapture = !state.kbCapture;
    $('toggleKbBtn').textContent = `Keyboard: ${state.kbCapture ? 'ON' : 'OFF'}`;
    $('toggleKbBtn').classList.toggle('btn-primary', state.kbCapture);
    $('toggleKbBtn').classList.toggle('btn-secondary', !state.kbCapture);
    if (!state.kbCapture) releaseAllKeys();
  });

  $('parkWindowBtn').addEventListener('click', () => { sendInput({ kind: 'park' }); toast('Parked window offscreen'); });
  $('fullscreenRemoteBtn').addEventListener('click', () => {
    const stage = $('remoteStage');
    const fs = stage.classList.toggle('is-fullscreen');
    $('fullscreenRemoteBtn').textContent = fs ? 'Close' : 'Fullscreen';
    if (fs && document.documentElement.requestFullscreen) document.documentElement.requestFullscreen().catch(() => {});
    else if (!fs && document.fullscreenElement) document.exitFullscreen().catch(() => {});
  });

  window.addEventListener('keydown', (e) => {
    if (!state.kbCapture || state.activeTab !== 'remote' || ['INPUT', 'TEXTAREA', 'SELECT'].includes(document.activeElement?.tagName) || e.repeat) return;
    e.preventDefault(); sendKey(e.code || e.key, 'keydown');
  });
  window.addEventListener('keyup', (e) => {
    if (!state.kbCapture || state.activeTab !== 'remote' || ['INPUT', 'TEXTAREA', 'SELECT'].includes(document.activeElement?.tagName)) return;
    e.preventDefault(); sendKey(e.code || e.key, 'keyup');
  });
  window.addEventListener('blur', releaseAllKeys);

  $('remoteChatForm').addEventListener('submit', (e) => {
    e.preventDefault();
    const txt = $('remoteChatInput').value;
    if (!txt) return;
    sendInput({ kind: 'type', text: txt, openChat: true, pressEnter: true });
    $('remoteChatInput').value = '';
  });

  $('remoteQuickLuaForm').addEventListener('submit', async (e) => {
    e.preventDefault();
    const code = $('remoteQuickLuaInput').value.trim();
    if (!code) return;
    try {
      await api('/api/fleet/execute', { method: 'POST', body: JSON.stringify({ target: state.remoteTarget || 'all', code }) });
      toast('Lua executed');
    } catch (err) { toast(err.message, true); }
  });

  async function loadScriptsList() {
    if (!state.authenticated) return;
    try {
      const data = await api('/api/fleet/scripts');
      const all = [...(data.scripts || []), ...(data.autoexec || [])];
      const box = $('scriptsList');
      if (!all.length) { box.innerHTML = '<div class="muted">No scripts found.</div>'; return; }
      box.innerHTML = all.map((s) => `
        <button class="script-item" data-folder="${escapeHtml(s.folder)}" data-name="${escapeHtml(s.name)}">
          <span>${escapeHtml(s.name)}</span><span class="pill">${escapeHtml(s.folder)}</span>
        </button>
      `).join('');
    } catch { }
  }
  $('refreshScriptsBtn').addEventListener('click', loadScriptsList);

  $('scriptsList').addEventListener('click', async (e) => {
    const btn = e.target.closest('button[data-name]');
    if (!btn) return;
    try {
      const r = await api(`/api/fleet/scripts/read?folder=${encodeURIComponent(btn.dataset.folder)}&name=${encodeURIComponent(btn.dataset.name)}`);
      $('scriptFileName').value = r.name;
      $('scriptFolderSelect').value = r.folder;
      $('luaEditor').value = r.content || '';
    } catch (err) { toast(err.message, true); }
  });

  $('saveScriptBtn').addEventListener('click', async () => {
    try {
      await api('/api/fleet/scripts/save', { method: 'POST', body: JSON.stringify({ folder: $('scriptFolderSelect').value, name: $('scriptFileName').value.trim(), content: $('luaEditor').value }) });
      toast('Script saved');
      loadScriptsList();
    } catch (err) { toast(err.message, true); }
  });

  $('executeScriptBtn').addEventListener('click', async () => {
    const code = $('luaEditor').value.trim();
    if (!code) return toast('Editor is empty', true);
    try {
      const res = await api('/api/fleet/execute', { method: 'POST', body: JSON.stringify({ target: $('execTargetSelect').value || 'all', code }) });
      toast(res.queuedCount != null ? `Queued on ${res.queuedCount} instance(s)` : (res.message || 'Executed'));
    } catch (err) { toast(err.message, true); }
  });

  $('gameSearchForm').addEventListener('submit', async (e) => {
    e.preventDefault();
    const q = $('gameSearchInput').value.trim();
    if (!q) return;
    $('gamesResultsGrid').innerHTML = '<div class="muted">Searching Roblox...</div>';
    try {
      const data = await api(`/api/roblox/search?q=${encodeURIComponent(q)}`);
      const games = data.games || [];
      if (!games.length) { $('gamesResultsGrid').innerHTML = '<div class="muted">No games found.</div>'; return; }
      $('gamesResultsGrid').innerHTML = games.map((g) => `
        <div class="game-card glass">
          <img class="game-icon" src="${escapeHtml(g.iconUrl || '/icon.png')}" alt="" />
          <div class="game-info">
            <div class="game-title" title="${escapeHtml(g.name)}">${escapeHtml(g.name)}</div>
            <div class="mono-sm">Place ${g.placeId} · ${g.playerCount || 0} playing</div>
            <div class="btn-row">
              <button class="btn btn-primary btn-xs" data-pick-place="${g.placeId}">Set Target</button>
              <button class="btn btn-secondary btn-xs" data-launch-place="${g.placeId}">Launch All</button>
            </div>
          </div>
        </div>
      `).join('');
    } catch (err) { $('gamesResultsGrid').innerHTML = `<div class="alert-error">${escapeHtml(err.message)}</div>`; }
  });

  $('gamesResultsGrid').addEventListener('click', async (e) => {
    const pick = e.target.closest('[data-pick-place]');
    const launch = e.target.closest('[data-launch-place]');
    if (pick) {
      $('launchPlaceInput').value = pick.dataset.pickPlace;
      $('targetDrawer').classList.remove('hidden');
      $('toggleTargetBarBtn').textContent = 'Target Place / Server ▴';
      switchTab('accounts');
      toast(`Set target Place ID ${pick.dataset.pickPlace}`);
    } else if (launch) {
      try {
        await api('/api/fleet/launch', { method: 'POST', body: JSON.stringify({ target: 'all', placeId: Number(launch.dataset.launchPlace) }) });
        toast(`Launching all into Place ${launch.dataset.launchPlace}...`);
        switchTab('accounts');
      } catch (err) { toast(err.message, true); }
    }
  });

  async function refreshLogs() {
    if (!state.authenticated) return;
    try {
      const data = await api('/api/fleet/logs');
      $('consoleLogBox').textContent = (data.console || []).map((l) => typeof l === 'string' ? l : `[${l.timestamp || ''}] ${l.username || ''} (${l.level || ''}): ${l.text || ''}`).join('\n') || '(No console logs)';
      $('watchdogLogBox').textContent = (data.watchdog || []).map((l) => typeof l === 'string' ? l : `[${l.timestamp || ''}] ${l.message || JSON.stringify(l)}`).join('\n') || '(No watchdog events)';
    } catch { }
  }
  $('refreshLogsBtn').addEventListener('click', refreshLogs);

  if ('serviceWorker' in navigator) navigator.serviceWorker.register('/sw.js').catch(() => {});
  window.addEventListener('beforeinstallprompt', (e) => { e.preventDefault(); state.deferredInstallPrompt = e; $('installPwaBtn').classList.remove('hidden'); });
  $('installPwaBtn').addEventListener('click', async () => {
    if (!state.deferredInstallPrompt) return;
    state.deferredInstallPrompt.prompt();
    await state.deferredInstallPrompt.userChoice;
    state.deferredInstallPrompt = null;
    $('installPwaBtn').classList.add('hidden');
  });

  fetch('/api/auth/status', { credentials: 'same-origin' })
    .then((r) => r.json())
    .then((d) => (d.authenticated ? showApp() : showLogin()))
    .catch(showLogin);
})();
