// Dashboard: chỉ hiển thị dữ liệu từ API, không tự suy state. Mọi dữ liệu render bằng textContent (chặn XSS từ output process).
(() => {
  'use strict';

  const POLL_MS = 1500;
  const KEY_STORE = 'toolbox.key';
  const TABS = ['workers', 'enrollments', 'executions', 'audit'];
  const PILL = {
    Requested: 'wait', AwaitingApproval: 'wait', Queued: 'wait', Cancelled: 'wait', Expired: 'wait',
    Dispatched: 'run', Accepted: 'run', Running: 'run', CancelRequested: 'run',
    Succeeded: 'ok',
    Failed: 'bad', Denied: 'bad', Rejected: 'bad', TimedOut: 'bad',
    DispatchUncertain: 'uncertain', ReconciliationRequired: 'uncertain', ManualReview: 'uncertain',
  };

  const state = { tab: 'workers', selected: null, principal: null, lastPanelId: null };

  // ---------- helpers ----------
  const $ = (id) => document.getElementById(id);

  function el(tag, props, ...children) {
    const node = document.createElement(tag);
    for (const [k, v] of Object.entries(props || {})) {
      if (v == null || v === false) continue;
      if (k === 'class') node.className = v;
      else if (k === 'text') node.textContent = String(v);
      else if (k.startsWith('on')) node.addEventListener(k.slice(2), v);
      else node.setAttribute(k, v === true ? '' : String(v));
    }
    for (const c of children.flat()) if (c != null) node.append(c);
    return node;
  }

  const fmtTime = (ms) => (ms ? new Date(ms).toLocaleTimeString() : '-');
  const fmtDateTime = (ms) => (ms ? new Date(ms).toLocaleString() : '-');
  const pill = (s) => el('span', { class: 'pill ' + (PILL[s] || 'wait'), text: s });

  function getKey() {
    try { return sessionStorage.getItem(KEY_STORE); } catch { return null; }
  }
  function askKey() {
    const k = window.prompt('API key (see <DataDir>/dev-keys.txt):', getKey() || '');
    if (k) { try { sessionStorage.setItem(KEY_STORE, k.trim()); } catch { /* sessionStorage bị chặn: dùng được cho phiên này */ } }
    return getKey();
  }

  async function api(method, path, body) {
    const headers = { 'X-Api-Key': getKey() || '' };
    if (body !== undefined) headers['Content-Type'] = 'application/json';
    const resp = await fetch('/api/v1' + path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
    const text = await resp.text();
    let json = null;
    try { json = text ? JSON.parse(text) : null; } catch { /* không phải JSON */ }
    if (!resp.ok) {
      const err = new Error(json ? `${json.title || resp.status}: ${json.detail || ''}` : `HTTP ${resp.status}`);
      err.status = resp.status;
      throw err;
    }
    return json;
  }

  function notice(msg) {
    const n = $('notice');
    n.textContent = msg || '';
    n.hidden = !msg;
  }

  async function act(label, fn) {
    try { await fn(); notice(''); } catch (e) { notice(`${label}: ${e.message}`); }
    refresh();
  }

  // ---------- header / tabs ----------
  function selectTab(name) {
    state.tab = name;
    for (const b of document.querySelectorAll('#tabs button')) b.setAttribute('aria-selected', String(b.dataset.tab === name));
    for (const t of TABS) $('tab-' + t).hidden = t !== name;
    refresh();
  }

  async function refreshHeader() {
    const status = $('cp-status');
    try {
      const h = await api('GET', '/health');
      status.textContent = `Control Plane ok · v${h.version} · pid ${h.pid}`;
      status.className = 'chip ok';
    } catch {
      status.textContent = 'Control Plane unreachable';
      status.className = 'chip bad';
    }
    const p = $('principal');
    try {
      state.principal = await api('GET', '/me');
      p.textContent = `${state.principal.name} (${state.principal.kind})`;
      p.className = 'chip';
    } catch (e) {
      state.principal = null;
      p.textContent = e.status === 401 ? 'invalid or missing key' : 'no principal';
      p.className = 'chip bad';
    }
  }

  const isHuman = () => state.principal && state.principal.kind === 'Human';

  // ---------- workers ----------
  async function renderWorkers() {
    const workers = await api('GET', '/workers?limit=200');
    const root = $('tab-workers');
    root.replaceChildren(workers.length === 0
      ? el('p', { class: 'empty', text: 'No workers yet. Create a token (tbx token create) and enroll one.' })
      : el('div', { class: 'cards' }, workers.map((w) => el('div', { class: 'card' },
        el('h3', {}, el('span', { class: 'dot' + (w.online ? ' online' : '') , title: w.online ? 'online' : 'offline' }),
          el('span', { text: w.hostname }), el('span', { class: 'badge', text: w.context })),
        el('div', { class: 'row mono', text: w.id }),
        el('div', { class: 'row', text: `host ${w.hostId} · v${w.workerVersion || '?'} · ${w.os || '?'}/${w.arch || '?'}` }),
        el('div', { class: 'row', text: `${(w.capabilities || []).length} capabilities · status ${w.status} · last seen ${fmtTime(w.lastSeenAt)}` }),
        w.status === 'active' && isHuman() ? el('div', { class: 'actions' },
          el('button', { type: 'button', class: 'danger', text: 'Revoke',
            onclick: () => window.confirm(`Revoke worker ${w.hostname}?`) && act('revoke', () => api('POST', `/workers/${w.id}/revoke`)) })) : null))));
  }

  // ---------- enrollments ----------
  async function renderEnrollments() {
    const list = await api('GET', '/enrollments?status=pending&limit=100');
    const root = $('tab-enrollments');
    root.replaceChildren(list.length === 0
      ? el('p', { class: 'empty', text: 'No pending enrollments.' })
      : el('div', { class: 'cards' }, list.map((e) => el('div', { class: 'card' },
        el('h3', {}, el('span', { text: e.hostname }), el('span', { class: 'badge', text: e.context })),
        el('div', { class: 'row mono', text: e.id }),
        el('div', { class: 'row', text: `host ${e.hostId} · v${e.workerVersion || '?'} · ${e.os || '?'}/${e.arch || '?'}` }),
        el('div', { class: 'row', text: `requested ${fmtDateTime(e.createdAt)} · expires ${fmtTime(e.expiresAt)}` }),
        isHuman() ? el('div', { class: 'actions' },
          el('button', { type: 'button', class: 'primary', text: 'Approve', onclick: () => act('approve', () => api('POST', `/enrollments/${e.id}/approve`)) }),
          el('button', { type: 'button', class: 'danger', text: 'Reject', onclick: () => act('reject', () => api('POST', `/enrollments/${e.id}/reject`)) })) : null))));
  }

  // ---------- executions ----------
  async function renderExecutions() {
    const list = await api('GET', '/executions?limit=100');
    const head = el('tr', {}, ['Time', 'Action', 'Worker', 'State', 'Exit'].map((h) => el('th', { text: h })));
    const rows = list.map((e) => el('tr', { class: 'clickable' + (e.id === state.selected ? ' selected' : ''), onclick: () => openPanel(e.id) },
      el('td', { text: fmtTime(e.createdAt) }),
      el('td', { class: 'mono', text: `${e.actionId}@${e.actionVersion}` }),
      el('td', { class: 'mono', text: e.workerId.slice(0, 8) }),
      el('td', {}, pill(e.state)),
      el('td', { text: e.exitCode == null ? '-' : e.exitCode })));
    $('tab-executions').replaceChildren(list.length === 0
      ? el('p', { class: 'empty', text: 'No executions yet. Try: tbx run <workerId> probe.identity@1 --wait' })
      : el('div', { class: 'tablewrap' }, el('table', {}, el('thead', {}, head), el('tbody', {}, rows))));
  }

  function openPanel(id) {
    state.selected = id;
    state.lastPanelId = null;
    $('panel').hidden = false;
    refresh();
  }
  function closePanel() {
    state.selected = null;
    $('panel').hidden = true;
  }

  const atBottom = (n) => n.scrollHeight - n.scrollTop - n.clientHeight < 24;

  async function renderPanel() {
    if (!state.selected) return;
    const id = state.selected;
    const e = await api('GET', `/executions/${id}`);
    let timeline = null;
    if (isHuman()) {
      try {
        const audit = await api('GET', '/audit?limit=100');
        timeline = audit.filter((a) => a.target === id && a.kind === 'execution').reverse();
      } catch { timeline = null; }
    }

    const panel = $('panel');
    const keep = {};
    for (const pre of panel.querySelectorAll('pre')) keep[pre.dataset.name] = { top: pre.scrollTop, bottom: atBottom(pre) };

    const buttons = [];
    if (isHuman() && e.state === 'AwaitingApproval') {
      buttons.push(el('button', { type: 'button', class: 'primary', text: 'Approve', onclick: () => act('approve', () => api('POST', `/executions/${id}/approve`)) }));
      buttons.push(el('button', { type: 'button', class: 'danger', text: 'Deny', onclick: () => act('deny', () => api('POST', `/executions/${id}/deny`)) }));
    }
    if (['AwaitingApproval', 'Queued', 'Accepted', 'Running', 'ReconciliationRequired', 'CancelRequested'].includes(e.state)) {
      buttons.push(el('button', { type: 'button', class: 'danger', text: 'Cancel', onclick: () => act('cancel', () => api('POST', `/executions/${id}/cancel`)) }));
    }

    const fields = [
      ['id', e.id], ['requested by', `${e.requestedBy} (${e.principalKind})`], ['worker', e.workerId],
      ['params', JSON.stringify(e.params || {})], ['policy', `${e.policyDecision} (${e.policyVersion})`],
      ['approved by', e.approvedBy || '-'], ['reason', e.stateReason || '-'], ['pid / exit', `${e.pid ?? '-'} / ${e.exitCode ?? '-'}`],
      ['created', fmtDateTime(e.createdAt)], ['started', fmtDateTime(e.startedAt)], ['ended', fmtDateTime(e.endedAt)],
      ['output', `stdout ${e.stdoutBytes} B · stderr ${e.stderrBytes} B${e.truncated ? ' · truncated' : ''}${e.outputIncomplete ? ' · incomplete' : ''}`],
    ];

    panel.replaceChildren(
      el('h2', {}, el('span', { class: 'mono', text: `${e.actionId}@${e.actionVersion}` }), pill(e.state),
        el('button', { type: 'button', class: 'ghost', text: 'Close', onclick: () => { closePanel(); refresh(); } })),
      buttons.length ? el('div', { class: 'actions' }, buttons) : null,
      el('h4', { text: 'Details' }),
      el('dl', { class: 'kv' }, fields.flatMap(([k, v]) => [el('dt', { text: k }), el('dd', { text: v })])),
      el('h4', { text: 'State timeline (audit)' }),
      timeline == null
        ? el('p', { class: 'empty', text: 'Audit timeline requires a Human principal.' })
        : el('ul', { class: 'timeline' }, timeline.map((a) => el('li', { text: `${fmtTime(a.at)}  ${a.action}  ${describe(a)}` }))),
      el('h4', { text: 'stdout' }), el('pre', { 'data-name': 'stdout', text: e.stdoutTail || '' }),
      el('h4', { text: 'stderr' }), el('pre', { 'data-name': 'stderr', text: e.stderrTail || '' }));

    // Tự cuộn xuống cuối khi đang ở cuối (hoặc lần mở đầu); giữ nguyên vị trí nếu người dùng đã cuộn lên.
    for (const pre of panel.querySelectorAll('pre')) {
      const k = keep[pre.dataset.name];
      if (!k || k.bottom || state.lastPanelId !== id) pre.scrollTop = pre.scrollHeight;
      else pre.scrollTop = k.top;
    }
    state.lastPanelId = id;
  }

  function describe(a) {
    if (!a.detailJson) return '';
    try {
      const d = JSON.parse(a.detailJson);
      return d.to ? `${d.from} -> ${d.to}${d.reason ? ' (' + d.reason + ')' : ''}` : a.detailJson;
    } catch { return a.detailJson; }
  }

  // ---------- audit ----------
  async function renderAudit() {
    const root = $('tab-audit');
    if (!isHuman()) {
      root.replaceChildren(el('p', { class: 'empty', text: 'Audit log requires a Human principal.' }));
      return;
    }
    const list = await api('GET', '/audit?limit=100');
    const head = el('tr', {}, ['Time', 'Principal', 'Kind', 'Action', 'Target', 'Detail'].map((h) => el('th', { text: h })));
    const rows = list.map((a) => el('tr', {},
      el('td', { text: fmtTime(a.at) }), el('td', { text: a.principal }), el('td', { text: a.kind }), el('td', { text: a.action }),
      el('td', { class: 'mono', text: a.target ? a.target.slice(0, 12) : '-' }), el('td', { class: 'mono', text: a.detailJson || '' })));
    root.replaceChildren(el('div', { class: 'tablewrap' }, el('table', {}, el('thead', {}, head), el('tbody', {}, rows))));
  }

  // ---------- loop ----------
  let busy = false;
  async function refresh() {
    if (busy) return;
    busy = true;
    try {
      await refreshHeader();
      if (!state.principal) return;
      const render = { workers: renderWorkers, enrollments: renderEnrollments, executions: renderExecutions, audit: renderAudit }[state.tab];
      await render();
      await renderPanel();
      if ($('notice').textContent.startsWith('refresh:')) notice('');
    } catch (e) {
      notice(`refresh: ${e.message}`);
    } finally {
      busy = false;
    }
  }

  for (const b of document.querySelectorAll('#tabs button')) b.addEventListener('click', () => selectTab(b.dataset.tab));
  $('change-key').addEventListener('click', () => { askKey(); refresh(); });
  if (!getKey()) askKey();
  refresh();
  setInterval(refresh, POLL_MS);
})();
