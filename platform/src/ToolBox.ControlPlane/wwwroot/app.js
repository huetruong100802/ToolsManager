// Dashboard: chỉ hiển thị dữ liệu từ API, không tự suy state. Mọi dữ liệu render bằng textContent (chặn XSS từ output process).
(() => {
  'use strict';

  const POLL_MS = 1500;
  const KEY_STORE = 'toolbox.key';
  const TABS = ['workers', 'enrollments', 'executions', 'workflows', 'runs', 'audit'];
  const PILL = {
    Requested: 'wait', AwaitingApproval: 'wait', Queued: 'wait', Cancelled: 'wait', Expired: 'wait',
    Dispatched: 'run', Accepted: 'run', Running: 'run', CancelRequested: 'run',
    Succeeded: 'ok',
    Failed: 'bad', Denied: 'bad', Rejected: 'bad', TimedOut: 'bad',
    DispatchUncertain: 'uncertain', ReconciliationRequired: 'uncertain', ManualReview: 'uncertain',
    // run và bước workflow (G3)
    Pending: 'wait', Waiting: 'wait', Scheduling: 'wait', Skipped: 'wait', Submitted: 'run', Cancelling: 'run',
    NeedsAttention: 'uncertain',
  };
  const RUN_TERMINAL = ['Succeeded', 'Failed', 'Cancelled', 'NeedsAttention'];

  const state = { tab: 'workers', selected: null, principal: null, lastPanelId: null, run: null, runStep: null };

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

  // ---------- workflows (G3) ----------
  async function renderWorkflows() {
    const list = await api('GET', '/workflows?limit=200');
    const head = el('tr', {}, ['Workflow', 'Name', 'Latest', 'Last run', ''].map((h) => el('th', { text: h })));
    const rows = list.map((w) => el('tr', {},
      el('td', { class: 'mono', text: w.id }),
      el('td', { text: w.name }),
      el('td', { class: 'mono', text: 'v' + w.latestVersion }),
      el('td', {}, w.lastRun ? el('a', { href: '#', onclick: (ev) => { ev.preventDefault(); openRun(w.lastRun.id); } }, pill(w.lastRun.state)) : el('span', { class: 'sub', text: 'never' })),
      el('td', {}, el('button', { type: 'button', class: 'primary', text: 'Run…', onclick: () => startRun(w) }))));
    $('tab-workflows').replaceChildren(list.length === 0
      ? el('p', { class: 'empty', text: 'No workflows yet. Publish one with: tbx wf publish <file.json>' })
      : el('div', {},
        el('div', { class: 'tablewrap' }, el('table', {}, el('thead', {}, head), el('tbody', {}, rows))),
        el('p', { class: 'sub', text: isHuman() ? 'Publishing is done with tbx wf publish. Every change becomes a new version.'
          : 'Only a Human principal can publish workflows. You can start runs; each step still goes through policy.' })));
  }

  async function startRun(w) {
    const detail = await api('GET', `/workflows/${encodeURIComponent(w.id)}`);
    const declared = Object.keys((detail.definition.spec && detail.definition.spec.inputs) || {});
    const inputs = {};
    if (declared.length) {
      const text = window.prompt(`Inputs for ${w.id} v${w.latestVersion} as k=v, separated by spaces (${declared.join(', ')}):`, declared.map((k) => k + '=').join(' '));
      if (text == null) return;
      for (const part of text.split(/\s+/).filter(Boolean)) {
        const eq = part.indexOf('=');
        if (eq > 0 && part.slice(eq + 1) !== '') inputs[part.slice(0, eq)] = part.slice(eq + 1);
      }
    }
    await act('start run', async () => {
      const run = await api('POST', '/runs', { workflowId: w.id, inputs });
      state.run = run.id;
      state.runStep = null;
      selectTab('runs');
    });
  }

  function openRun(id) {
    state.run = id;
    state.runStep = null;
    selectTab('runs');
  }

  // ---------- runs (G3) ----------
  async function renderRuns() {
    if (state.run) return renderRunDetail(state.run);
    const list = await api('GET', '/runs?limit=100');
    const head = el('tr', {}, ['Time', 'Run', 'Workflow', 'Started by', 'Steps', 'State'].map((h) => el('th', { text: h })));
    const rows = list.map((r) => el('tr', { class: 'clickable', onclick: () => openRun(r.id) },
      el('td', { text: fmtTime(r.createdAt) }),
      el('td', { class: 'mono', text: r.id.slice(0, 12) }),
      el('td', { class: 'mono', text: `${r.workflowId} v${r.workflowVersion}` }),
      el('td', { text: r.requestedBy }),
      el('td', { text: `${r.stepsDone}/${r.stepCount}` }),
      el('td', {}, pill(r.state))));
    $('tab-runs').replaceChildren(list.length === 0
      ? el('p', { class: 'empty', text: 'No runs yet. Start one from the Workflows tab or with: tbx wf run <id> --wait' })
      : el('div', { class: 'tablewrap' }, el('table', {}, el('thead', {}, head), el('tbody', {}, rows))));
  }

  async function renderRunDetail(id) {
    const r = await api('GET', `/runs/${encodeURIComponent(id)}`);
    const done = RUN_TERMINAL.includes(r.state);
    const head = el('tr', {}, ['Step', 'Action', 'Waits for', 'Worker', 'Try', 'State', 'Execution'].map((h) => el('th', { text: h })));
    const rows = r.steps.map((s) => {
      const e = s.execution;
      const stateCell = el('td', {}, pill(s.state));
      if (s.state === 'Submitted' && e) stateCell.append(el('span', { class: 'sub', text: e.state }));
      if (s.state === 'Submitted' && e && e.state === 'AwaitingApproval' && isHuman()) {
        stateCell.append(' ', el('button', { type: 'button', class: 'primary', text: 'Approve',
          onclick: (ev) => { ev.stopPropagation(); act('approve', () => api('POST', `/executions/${e.id}/approve`)); } }));
      }
      if (['Waiting', 'Skipped', 'Failed', 'NeedsAttention', 'Scheduling'].includes(s.state) && s.stateReason) {
        stateCell.append(el('span', { class: 'sub', text: s.stateReason }));
      }
      return el('tr', { class: 'clickable' + (s.id === state.runStep ? ' selected' : ''), onclick: () => { state.runStep = s.id; refresh(); } },
        el('td', {}, el('b', { text: s.id })),
        el('td', { class: 'mono', text: s.action || '-' }),
        el('td', { class: 'sub', text: s.dependsOn.length ? s.dependsOn.join(', ') : '-' }),
        el('td', { class: 'mono', text: e ? e.workerId.slice(0, 12) : '-' }),
        el('td', { class: 'mono', text: s.attempt ? `${s.attempt}/${s.maxAttempts}` : '-' }),
        stateCell,
        el('td', {}, e ? el('a', { href: '#', class: 'mono', text: e.id.slice(0, 10) + ' ↗',
          onclick: (ev) => { ev.preventDefault(); ev.stopPropagation(); openPanel(e.id); } }) : el('span', { class: 'sub', text: '-' })));
    });

    const inputs = Object.entries(r.inputs || {}).map(([k, v]) => `${k}=${v}`).join(' ') || '-';
    $('tab-runs').replaceChildren(
      el('div', { class: 'backlink' }, el('button', { type: 'button', class: 'ghost', text: '← All runs', onclick: () => { state.run = null; refresh(); } })),
      el('div', { class: 'runhead' },
        el('h3', {}, el('span', { text: 'Run ' }), el('span', { class: 'mono', text: r.id })),
        pill(r.state),
        el('div', { class: 'spacer' }, done ? null : el('button', { type: 'button', class: 'danger', text: 'Cancel run',
          onclick: () => window.confirm('Cancel this run? Running steps are stopped on their Workers.') && act('cancel run', () => api('POST', `/runs/${r.id}/cancel`)) }))),
      el('div', { class: 'meta' },
        el('span', { text: `workflow ${r.workflowId} v${r.workflowVersion}` }),
        el('span', { text: `started by ${r.requestedBy} (${r.principalKind})` }),
        el('span', { text: `inputs ${inputs}` }),
        el('span', { text: `parallel limit ${r.maxParallel}` }),
        el('span', { text: `started ${fmtDateTime(r.createdAt)}` }),
        r.endedAt ? el('span', { text: `ended ${fmtDateTime(r.endedAt)}` }) : null,
        r.stateReason ? el('span', { text: r.stateReason }) : null),
      el('div', { class: 'tablewrap' }, el('table', {}, el('thead', {}, head), el('tbody', {}, rows))),
      selectionBox(r.steps.find((s) => s.id === state.runStep)));
  }

  function selectionBox(step) {
    if (!step) return el('p', { class: 'sub', text: 'Click a step to see which Workers were considered and why.' });
    const attempts = step.attempts || [];
    return el('div', { class: 'selection' },
      el('h4', { text: `Step ${step.id} · ${step.action || ''} · ${attempts.length} attempt(s)` }),
      step.worker ? el('div', { class: 'mono', text: 'rule: ' + JSON.stringify(step.worker) }) : el('div', { class: 'sub', text: 'rule: any worker' }),
      attempts.length === 0 ? el('p', { class: 'sub', text: 'No Worker has been chosen yet.' }) : null,
      attempts.map((a) => el('div', {},
        el('h4', { text: `attempt ${a.attempt}` + (a.executionId ? ` · execution ${a.executionId.slice(0, 10)}` : ' · not submitted') }),
        ((a.selection && a.selection.candidates) || []).map((c) => el('div', { class: 'cand' },
          el('span', { class: c.eligible ? 'y' : 'n', text: c.eligible ? '✓' : '✗' }),
          el('span', { class: 'mono', text: c.workerId }),
          el('span', { text: c.reason }))))));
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
      const render = { workers: renderWorkers, enrollments: renderEnrollments, executions: renderExecutions,
        workflows: renderWorkflows, runs: renderRuns, audit: renderAudit }[state.tab];
      await render();
      await renderPanel();
      if ($('notice').textContent.startsWith('refresh:')) notice('');
    } catch (e) {
      notice(`refresh: ${e.message}`);
    } finally {
      busy = false;
    }
  }

  for (const b of document.querySelectorAll('#tabs button')) b.addEventListener('click', () => {
    if (b.dataset.tab === 'runs') state.run = null; // bấm tab Runs: về danh sách
    selectTab(b.dataset.tab);
  });
  $('change-key').addEventListener('click', () => { askKey(); refresh(); });
  if (!getKey()) askKey();
  refresh();
  setInterval(refresh, POLL_MS);
})();
