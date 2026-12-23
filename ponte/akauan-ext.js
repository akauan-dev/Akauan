// Akauan · tradutor de funções do Chrome para as extensões
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later
//
// O motor (WebView2) roda as extensões, mas não tem a "interface" do Chrome: abas, janelas, contador no ícone, menu do
// botão direito, painel lateral, atalhos, avisos. O Akauan põe este arquivo em cada extensão, na instalação, antes do
// código dela (parte de fundo e páginas próprias). Aqui essas funções são trocadas por versões que pedem ao Akauan,
// por meio da ponte (a extensão invisível "Akauan · ponte"). O que o motor já faz sozinho fica como está.
(() => {
  'use strict';
  const G = globalThis, C = G.chrome;
  try { if (!C || !C.runtime || !C.runtime.id || !C.runtime.sendMessage || G.__akauanExt) return; } catch (e) { return; }
  Object.defineProperty(G, '__akauanExt', { value: true });
  const CFG = /*AKAUAN_CFG*/{};
  const B = G.browser && G.browser !== C ? G.browser : null;
  const RT = C.runtime, MF = RT.getManifest();
  const IS_SW = typeof G.ServiceWorkerGlobalScope === 'function' && G instanceof G.ServiceWorkerGlobalScope;
  if (!IS_SW && !C.storage && !C.tabs && !C.action) return; // documento "offscreen": só tem o básico, e assim fica
  const PERMS = new Set([...(MF.permissions || []), ...(MF.optional_permissions || [])]);
  const W_MAIN = 1;

  // ---------------------------------------------------------------- Conversa com o Akauan

  const send = RT.sendMessage.bind(RT);
  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
  const WAITS = [100, 200, 400, 800, 1500, 3000];
  let deadUntil = 0, lost = '';
  class NoBridge extends Error {}

  async function call(cmd, args) {
    if (Date.now() < deadUntil) throw new NoBridge('Akauan indisponível');
    for (let i = 0; ; i++) {
      let r;
      try { r = await send(CFG.bridge, { a: 1, c: cmd, p: args === undefined ? null : args }); }
      catch (e) {
        if (i < WAITS.length && /Receiving end|establish connection/i.test(String(e && e.message))) { await sleep(WAITS[i]); continue; }
        deadUntil = Date.now() + 15000;
        lost = cmd + ': ' + String(e && e.message);
        throw new NoBridge(String(e && e.message));
      }
      if (!r) { lost = cmd + ': sem resposta'; throw new NoBridge('sem resposta'); }
      if (lost && cmd !== 'trace') { const t = lost; lost = ''; quiet('trace', { t }); }
      if (r.e) throw new Error(r.e);
      return r.o === null ? undefined : r.o;
    }
  }
  // Cópia do pedido, tirada uma vez só: um pedido com "get" responderia uma coisa à conferência e outra ao motor.
  const jsonOf = JSON.stringify, jsonIn = JSON.parse, plain = (d) => (d && typeof d === 'object' ? jsonIn(jsonOf(d)) : d);
  const quiet = (cmd, args) => { call(cmd, args).catch(() => {}); };
  const T = (id) => (id === undefined || id === null ? null : { $t: id });

  // ---------------------------------------------------------------- Ferramentas

  function withLastError(message, cb) {
    let seen = false;
    try {
      Object.defineProperty(RT, 'lastError', { configurable: true, get() { seen = true; return { message }; } });
      cb();
    } finally {
      try { delete RT.lastError; } catch (e) {}
      if (!seen) console.warn('Unchecked runtime.lastError: ' + message);
    }
  }
  /** Função no estilo do Chrome: com promessa ou com a função de retorno no fim. */
  const api = (fn) => function (...a) {
    while (a.length && a[a.length - 1] === undefined) a.pop();
    const cb = typeof a[a.length - 1] === 'function' ? a.pop() : null;
    let p;
    try { p = Promise.resolve(fn(...a)); } catch (e) { p = Promise.reject(e); }
    if (!cb) return p;
    p.then((v) => { if (v === undefined) cb(); else cb(v); }, (e) => withLastError(String((e && e.message) || e), cb));
  };
  function put(ns, obj) {
    for (const root of B ? [C, B] : [C]) {
      try { root[ns] = obj; } catch (e) {}
      if (root[ns] !== obj) try { Object.defineProperty(root, ns, { configurable: true, enumerable: true, writable: true, value: obj }); } catch (e) {}
    }
  }
  const putNs = put;
  const native = (ns) => { try { return C[ns]; } catch (e) { return undefined; } };
  function over(ns, fns) {
    let o = native(ns);
    if (!o) put(ns, o = {});
    for (const k of Object.keys(fns)) {
      try { o[k] = fns[k]; } catch (e) {}
      if (o[k] !== fns[k]) try { Object.defineProperty(o, k, { configurable: true, enumerable: true, writable: true, value: fns[k] }); } catch (e) {}
    }
    return o;
  }

  // Eventos que o Akauan dispara. Ao ganhar o primeiro interessado, avisa o Akauan (que só manda o que alguém ouve).
  const events = new Map(), wants = new Set();
  let helloTimer = 0;
  function want(name) {
    if (wants.has(name)) return;
    wants.add(name);
    if (!helloTimer) helloTimer = setTimeout(() => { helloTimer = 0; hello(); }, 0);
  }
  class Ev {
    constructor(name) { this.n = name; this.l = []; if (name) events.set(name, this); }
    addListener(f, ...extra) { if (typeof f !== 'function') return; if (!this.l.some((x) => x.f === f)) this.l.push({ f, extra }); if (this.n) want(this.n); }
    removeListener(f) { this.l = this.l.filter((x) => x.f !== f); }
    hasListener(f) { return this.l.some((x) => x.f === f); }
    hasListeners() { return this.l.length > 0; }
    addRules() {} getRules(a, b) { const cb = b || a; if (typeof cb === 'function') cb([]); } removeRules() {}
    fire(args) { for (const x of this.l.slice()) { try { x.f(...args); } catch (e) { setTimeout(() => { throw e; }, 0); } } }
  }

  // Avisos do Akauan chegam como mensagem da ponte. A extensão nunca as vê.
  const ext = RT.onMessageExternal;
  if (ext) {
    ext.addListener((m, s, reply) => {
      if (!s || s.id !== CFG.bridge) return;
      reply(1);
      if (!m || m.akauan !== 1) return;
      const ev = events.get(m.ev);
      if (ev) ev.fire(m.p || []);
    });
  }

  // ---------------------------------------------------------------- Quem mandou a mensagem

  // Para o motor, o painel lateral e a janelinha são "abas" (cada página dele é uma), e as mensagens deles chegam com
  // sender.tab. No Chrome, não: muitas extensões reconhecem o próprio painel justamente por não ter sender.tab, e
  // recusam o resto. Aqui o sender.tab sai das mensagens que vêm do painel e da janelinha, inclusive dos quadros deles.
  const ORIGIN = 'chrome-extension://' + RT.id + '/';
  const kinds = new Map();          // número da página no motor -> 'tab' | 'window' | 'panel' | 'popup'
  const inside = (k) => k === 'panel' || k === 'popup';
  async function learnKind(id) {
    if (!kinds.has(id)) {
      let k = 'tab';
      try { k = await call('kind', T(id)); } catch (e) { return 'tab'; }
      kinds.set(id, k);
      if (kinds.size > 500) kinds.delete(kinds.keys().next().value);
    }
    return kinds.get(id);
  }
  /** true: página de site numa aba comum, sem dúvida. false: pode ser o painel (precisa perguntar). */
  function surelyTab(s) {
    if (typeof s.tab.url === 'string' && s.tab.url) return !s.tab.url.startsWith(ORIGIN);
    return !(s.url || '').startsWith(ORIGIN) && s.frameId === 0;
  }
  const waiting = new WeakMap();
  const bare = (s) => { const o = Object.assign({}, s); delete o.tab; delete o.frameId; return o; };

  function wrapMessages(ev, skip) {
    const add = ev.addListener.bind(ev), rem = ev.removeListener.bind(ev), has = ev.hasListener.bind(ev), map = new Map();
    const w = (f) => (m, s, reply) => {
      if (skip && skip(s, m)) return undefined;
      if (!s || !s.tab || surelyTab(s)) return f(m, s, reply);
      const k = kinds.get(s.tab.id);
      if (k) return f(m, inside(k) ? bare(s) : s, reply);
      // Primeira mensagem desta página: pergunta ao Akauan o que ela é e só então entrega.
      const g = waiting.get(s) || { n: 0, hold: false };
      waiting.set(s, g); g.n++;
      learnKind(s.tab.id).then((kind) => {
        try {
          const r = f(m, inside(kind) ? bare(s) : s, reply);
          if (r === true) g.hold = true; else if (r && typeof r.then === 'function') { g.hold = true; r.then(reply, () => reply()); }
        } finally {
          // Ninguém vai responder: solta quem mandou (no Chrome seria na hora; a folga é para outra página da extensão responder).
          if (--g.n === 0 && !g.hold) setTimeout(() => reply(), 3000);
        }
      });
      return true;
    };
    ev.addListener = (f) => { if (typeof f !== 'function' || map.has(f)) return; const x = w(f); map.set(f, x); add(x); };
    ev.removeListener = (f) => { const x = map.get(f); if (x) { map.delete(f); rem(x); } };
    ev.hasListener = (f) => (map.has(f) ? has(map.get(f)) : false);
  }
  /** Uma conexão com o remetente corrigido. O que chegar antes de alguém ouvir fica guardado. */
  function wrapPort(port, sender) {
    const p = { name: port.name, sender, postMessage: (m) => port.postMessage(m), disconnect: () => port.disconnect(), onMessage: new Ev(), onDisconnect: new Ev() };
    let early = [], open = false;
    port.onMessage.addListener((m) => { if (open) p.onMessage.fire([m, p]); else early.push(() => p.onMessage.fire([m, p])); });
    port.onDisconnect.addListener(() => { if (open) p.onDisconnect.fire([p]); else early.push(() => p.onDisconnect.fire([p])); });
    p.start = () => { delete p.start; open = true; const l = early; early = []; l.forEach((f) => f()); };
    return p;
  }
  function wrapConnects(ev) {
    const add = ev.addListener.bind(ev), rem = ev.removeListener.bind(ev), has = ev.hasListener.bind(ev), map = new Map();
    const w = (f) => (port) => {
      if (String(port.name).startsWith(US_TAG)) return undefined;
      const s = port.sender;
      if (!s || !s.tab || surelyTab(s) || (kinds.has(s.tab.id) && !inside(kinds.get(s.tab.id)))) return f(port);
      const p = wrapPort(port, s), go = p.start;
      if (kinds.has(s.tab.id)) { p.sender = bare(s); f(p); go(); return; }
      learnKind(s.tab.id).then((k) => { if (inside(k)) p.sender = bare(s); f(p); go(); });
    };
    ev.addListener = (f) => { if (typeof f !== 'function' || map.has(f)) return; const x = w(f); map.set(f, x); add(x); };
    ev.removeListener = (f) => { const x = map.get(f); if (x) { map.delete(f); rem(x); } };
    ev.hasListener = (f) => (map.has(f) ? has(map.get(f)) : false);
  }
  // Scripts de usuário: as mensagens deles chegam marcadas e vão para runtime.onUserScriptMessage e onUserScriptConnect.
  const US_TAG = 'akauanScript:', fromScript = (s, m) => !!m && m.akauanScript === 1 && !!s && s.id === RT.id;
  const HAS_US = (MF.permissions || []).includes('userScripts') && !native('userScripts') && !!native('scripting');
  if (HAS_US) {
    const msg = new Ev(), con = new Ev();
    RT.onMessage.addListener((m, s, reply) => {
      if (!fromScript(s, m)) return undefined;
      const from = Object.assign({}, s, { userScriptWorldId: m.w || undefined });
      let later = false;
      for (const x of msg.l.slice()) {
        try { const r = x.f(m.m, from, reply); if (r === true) later = true; else if (r && typeof r.then === 'function') { later = true; r.then(reply, () => reply()); } } catch (e) { setTimeout(() => { throw e; }, 0); }
      }
      return later;
    });
    RT.onConnect.addListener((port) => {
      if (!String(port.name).startsWith(US_TAG)) return;
      let w = '', name = '';
      try { [w, name] = JSON.parse(port.name.slice(US_TAG.length)); } catch (e) {}
      const p = wrapPort(port, Object.assign({}, port.sender, { userScriptWorldId: w || undefined })), go = p.start;
      p.name = name;
      con.fire([p]); go();
    });
    over('runtime', { onUserScriptMessage: msg, onUserScriptConnect: con });
  }
  if (RT.onMessage) wrapMessages(RT.onMessage, fromScript);
  if (ext) wrapMessages(ext, (s) => s && s.id === CFG.bridge);
  if (RT.onConnect) wrapConnects(RT.onConnect);
  if (RT.onConnectExternal) wrapConnects(RT.onConnectExternal);

  // Lista das partes abertas da extensão: o painel e a janelinha também com o nome que têm no Chrome.
  if (RT.getContexts) {
    const all = RT.getContexts.bind(RT);
    over('runtime', { getContexts: api(async (q) => {
      q = q || {};
      const out = [];
      for (const c of await all({})) {
        const x = Object.assign({}, c);
        if (x.contextType === 'TAB') {
          const k = await learnKind(x.tabId);
          if (inside(k)) { x.contextType = k === 'panel' ? 'SIDE_PANEL' : 'POPUP'; x.tabId = -1; x.windowId = W_MAIN; }
        }
        const hit = (key, field) => !q[key] || q[key].includes(x[field]);
        if (hit('contextTypes', 'contextType') && hit('contextIds', 'contextId') && hit('tabIds', 'tabId') && hit('windowIds', 'windowId') && hit('documentIds', 'documentId') &&
            hit('documentUrls', 'documentUrl') && hit('documentOrigins', 'documentOrigin') && hit('frameIds', 'frameId') && (q.incognito === undefined || q.incognito === x.incognito)) out.push(x);
      }
      return out;
    }) });
  }

  // ---------------------------------------------------------------- Abas

  function matchPattern(p, u) {
    if (typeof u !== 'string') return false;
    if (p === '<all_urls>') return /^(https?|file|ftp|chrome-extension):/i.test(u);
    const m = /^(\*|[a-z-]+):\/\/([^/]*)(\/.*)$/i.exec(p);
    if (!m) return false;
    let x; try { x = new URL(u); } catch (e) { return false; }
    const scheme = x.protocol.slice(0, -1);
    if (m[1] === '*' ? !/^(https?|wss?)$/.test(scheme) : m[1].toLowerCase() !== scheme) return false;
    let h = m[2].toLowerCase(), port = '';
    const pm = /^(.*):(\d+|\*)$/.exec(h);
    if (pm) { h = pm[1]; port = pm[2]; }
    if (port && port !== '*' && port !== (x.port || (scheme === 'https' ? '443' : '80'))) return false;
    if (!h && scheme !== 'file') return false; // "https:///*" não é site nenhum
    if (h && h !== '*' && !(h.startsWith('*.') ? x.hostname === h.slice(2) || x.hostname.endsWith(h.slice(1)) : x.hostname === h)) return false;
    return glob(m[3], x.pathname + x.search);
  }
  const glob = (p, s) => new RegExp('^' + p.replace(/[.+^${}()|[\]\\?]/g, '\\$&').replace(/\*/g, '.*') + '$', 's').test(s);
  const arr = (x) => (Array.isArray(x) ? x : [x]);

  const nt = native('tabs') || {};
  const nQuery = nt.query ? nt.query.bind(nt) : null, nGet = nt.get ? nt.get.bind(nt) : null;

  async function query(q) {
    q = q || {};
    let r;
    try { r = await call('tabs.list'); }
    catch (e) { if (e instanceof NoBridge && nQuery) return nQuery(q); throw e; }
    return r.tabs.filter((t) => {
      for (const k of Object.keys(q)) {
        const v = q[k];
        if (v === undefined || v === null) continue;
        if (k === 'url') { if (!arr(v).some((p) => matchPattern(p, t.url))) return false; }
        else if (k === 'title') { if (t.title === undefined || !glob(v, t.title)) return false; }
        else if (k === 'currentWindow') { if ((t.windowId === r.cur) !== v) return false; }
        else if (k === 'lastFocusedWindow') { if ((t.windowId === r.last) !== v) return false; }
        else if (k === 'windowId') { if (t.windowId !== (v === -2 ? r.cur : v) && !(v > 5000 && t.windowId === W_MAIN)) return false; }
        else if (k === 'windowType') { if ((t.windowId === W_MAIN ? 'normal' : 'popup') !== v) return false; }
        else if (k === 'muted') { if (t.mutedInfo.muted !== v) return false; }
        else if (k === 'highlighted' || k === 'active' || k === 'pinned' || k === 'audible' || k === 'discarded' || k === 'status' ||
                 k === 'index' || k === 'groupId' || k === 'autoDiscardable') { if (t[k] !== v) return false; }
      }
      return true;
    });
  }
  const abs = (u) => { if (typeof u !== 'string') return u; try { return new URL(u, RT.getURL('/')).href; } catch (e) { return u; } };
  const idFirst = (fn) => api((id, x) => { if (id !== null && typeof id === 'object') { x = id; id = undefined; } return fn(id, x); });
  /** Funções do motor que, sem o número da aba, usariam a "aba atual" dele (que não é a que está na tela). */
  const nativeWithTab = (f) => f && function (...a) {
    if (typeof a[0] === 'number') return f(...a);
    if (a[0] === null || a[0] === undefined) a.shift();
    const p = query({ active: true, currentWindow: true }).then((t) => f(t[0] && t[0].id, ...a));
    if (typeof a[a.length - 1] !== 'function') return p;
    p.catch(() => {});
  };

  const EVT = (n) => new Ev('tabs.' + n);
  const tabs = {
    TAB_ID_NONE: -1, TAB_INDEX_NONE: -1,
    query: api(query),
    get: api(async (id) => {
      try { return await call('tabs.get', T(id)); }
      catch (e) { if (e instanceof NoBridge && nGet) return nGet(id); throw e; }
    }),
    getCurrent: api(() => call('tabs.current')),
    create: api((p) => { p = p || {}; return call('tabs.create', { url: abs(p.url), active: p.active !== false && p.selected !== false, index: p.index, windowId: p.windowId, opener: T(p.openerTabId) }); }),
    update: idFirst((id, p) => { p = p || {}; return call('tabs.update', { t: T(id), url: abs(p.url), active: p.active || p.highlighted || p.selected, muted: p.muted }); }),
    remove: api((ids) => call('tabs.remove', arr(ids).map(T))),
    move: api(async (ids, p) => { const r = await call('tabs.move', { t: arr(ids).map(T), index: p && p.index }); return Array.isArray(ids) ? r : r[0]; }),
    duplicate: api((id) => call('tabs.duplicate', T(id))),
    reload: idFirst((id, p) => call('tabs.reload', { t: T(id), hard: !!(p && p.bypassCache) })),
    goBack: idFirst((id) => call('tabs.back', { t: T(id) })),
    goForward: idFirst((id) => call('tabs.forward', { t: T(id) })),
    highlight: api(async (p) => { await call('tabs.highlight', { index: arr(p && p.tabs)[0] }); return call('windows.get', { id: W_MAIN, populate: true }); }),
    discard: api((id) => call('tabs.discard', { t: T(id) })),
    group: api((p) => call('groups.add', { t: arr(p.tabIds).map(T), group: p.groupId })),
    ungroup: api((ids) => call('groups.remove', { t: arr(ids).map(T) })),
    getZoom: idFirst((id) => call('tabs.zoom', { t: T(id) })),
    setZoom: api((a, b) => (b === undefined ? call('tabs.zoom', { t: null, set: a }) : call('tabs.zoom', { t: T(a), set: b })).then(() => {})),
    getZoomSettings: idFirst(() => ({ mode: 'automatic', scope: 'per-origin', defaultZoomFactor: 1 })),
    setZoomSettings: idFirst(() => {}),
    captureVisibleTab: api((w, o) => { if (w !== null && typeof w === 'object') o = w; o = o || {}; return call('tabs.capture', { format: o.format === 'png' ? 'png' : 'jpeg', windowId: typeof w === 'number' ? w : undefined }); }),
    onActivated: EVT('onActivated'), onUpdated: EVT('onUpdated'), onCreated: EVT('onCreated'), onRemoved: EVT('onRemoved'),
    onHighlighted: EVT('onHighlighted'), onMoved: EVT('onMoved'), onReplaced: EVT('onReplaced'),
    onAttached: new Ev(), onDetached: new Ev(), onZoomChange: new Ev(),
  };
  if (nt.detectLanguage) tabs.detectLanguage = nativeWithTab(nt.detectLanguage.bind(nt));
  // onUpdated aceita um filtro no segundo argumento.
  tabs.onUpdated.fire = function (args) {
    const [id, ch, tab] = args;
    for (const { f, extra } of this.l.slice()) {
      const q = extra[0];
      if (q) {
        if (q.tabId !== undefined && q.tabId !== id) continue;
        if (q.urls && !q.urls.some((p) => matchPattern(p, tab.url))) continue;
        if (q.properties && !q.properties.some((p) => (p === 'url' || p === 'title' || p === 'favIconUrl' || p === 'mutedInfo' || p in ch) && ch[p] !== undefined)) continue;
      }
      try { f(id, ch, tab); } catch (e) { setTimeout(() => { throw e; }, 0); }
    }
  };
  over('tabs', tabs);

  // Listas de constantes: existem no Chrome, e o motor pode não trazê-las. Só entra o que faltar.
  const list = (...a) => Object.fromEntries(a.map((x) => [x.replace(/[-]/g, '_').toUpperCase(), x]));
  const CONSTS = {
    tabs: { TabStatus: list('unloaded', 'loading', 'complete'), WindowType: list('normal', 'popup', 'panel', 'app', 'devtools'), MutedInfoReason: list('user', 'capture', 'extension'),
      ZoomSettingsMode: list('automatic', 'manual', 'disabled'), ZoomSettingsScope: { PER_ORIGIN: 'per-origin', PER_TAB: 'per-tab' }, MAX_CAPTURE_VISIBLE_TAB_CALLS_PER_SECOND: 2 },
    windows: { WindowType: list('normal', 'popup', 'panel', 'app', 'devtools'), CreateType: list('normal', 'popup', 'panel'), WindowState: { NORMAL: 'normal', MINIMIZED: 'minimized', MAXIMIZED: 'maximized', FULLSCREEN: 'fullscreen', LOCKED_FULLSCREEN: 'locked-fullscreen' } },
    tabGroups: { Color: list('grey', 'blue', 'red', 'yellow', 'green', 'pink', 'purple', 'cyan', 'orange') },
    notifications: { TemplateType: list('basic', 'image', 'list', 'progress'), PermissionLevel: list('granted', 'denied') },
    sidePanel: { Side: list('left', 'right') },
    identity: { AccountStatus: { SYNC: 'SYNC', ANY: 'ANY' } },
    runtime: { ContextType: { TAB: 'TAB', POPUP: 'POPUP', BACKGROUND: 'BACKGROUND', OFFSCREEN_DOCUMENT: 'OFFSCREEN_DOCUMENT', SIDE_PANEL: 'SIDE_PANEL', DEVELOPER_TOOLS: 'DEVELOPER_TOOLS' },
      OnInstalledReason: list('install', 'update', 'chrome_update', 'shared_module_update'), PlatformOs: list('mac', 'win', 'android', 'cros', 'linux', 'openbsd') },
  };
  function fillConsts() {
    for (const ns of Object.keys(CONSTS)) {
      const o = native(ns);
      if (!o) continue;
      for (const k of Object.keys(CONSTS[ns])) if (o[k] === undefined) over(ns, { [k]: CONSTS[ns][k] });
    }
  }

  // ---------------------------------------------------------------- Janelas

  const wq = (fn) => api((id, q) => { if (id !== null && typeof id === 'object') { q = id; id = undefined; } return fn(id, q || {}); });
  over('windows', {
    WINDOW_ID_NONE: -1, WINDOW_ID_CURRENT: -2,
    get: wq((id, q) => call('windows.get', { id, populate: !!q.populate })),
    getCurrent: wq((_, q) => call('windows.get', { id: -2, populate: !!q.populate })),
    getLastFocused: wq((_, q) => call('windows.get', { id: -3, populate: !!q.populate })),
    getAll: wq(async (_, q) => (await call('windows.all', { populate: !!q.populate })).filter((w) => !q.windowTypes || q.windowTypes.includes(w.type))),
    create: api((d) => { d = d || {}; return call('windows.create', { url: arr(d.url === undefined ? [] : d.url).map(abs), tab: T(d.tabId), type: d.type || 'normal', focused: d.focused !== false,
      left: num(d.left), top: num(d.top), width: num(d.width), height: num(d.height), state: d.state }); }),
    update: api((id, d) => call('windows.update', { id, focused: d && d.focused, state: d && d.state, left: num(d && d.left), top: num(d && d.top), width: num(d && d.width), height: num(d && d.height), attention: !!(d && d.drawAttention) })),
    remove: api((id) => call('windows.remove', { id })),
    onFocusChanged: new Ev('windows.onFocusChanged'), onCreated: new Ev('windows.onCreated'), onRemoved: new Ev('windows.onRemoved'), onBoundsChanged: new Ev(),
  });
  function num(x) { return typeof x === 'number' && isFinite(x) ? Math.round(x) : undefined; }

  // ---------------------------------------------------------------- Botão na barra

  if (MF.action || native('action')) {
    const set = (k, f) => api((d) => { d = d || {}; return Promise.resolve(f(d)).then((v) => call('action.set', { k, v, t: T(d.tabId) })); });
    const get = (k) => api((d) => call('action.get', { k, t: T(d && d.tabId) }));
    const color = (c) => (typeof c === 'string' ? c : Array.isArray(c) ? 'rgba(' + c[0] + ',' + c[1] + ',' + c[2] + ',' + (c[3] === undefined ? 255 : c[3]) / 255 + ')' : null);
    async function icon(d) {
      let im = d.imageData;
      if (im) {
        if (!(im.data && im.width)) { const ks = Object.keys(im).sort((a, b) => a - b); im = im[ks.find((k) => +k >= 32) || ks[ks.length - 1]]; }
        const cv = new OffscreenCanvas(im.width, im.height);
        cv.getContext('2d').putImageData(im instanceof ImageData ? im : new ImageData(new Uint8ClampedArray(im.data), im.width, im.height), 0, 0);
        const bytes = new Uint8Array(await (await cv.convertToBlob({ type: 'image/png' })).arrayBuffer());
        let s = ''; for (let i = 0; i < bytes.length; i += 8192) s += String.fromCharCode.apply(null, bytes.subarray(i, i + 8192));
        return { png: btoa(s) };
      }
      let p = d.path;
      if (p && typeof p === 'object') { const ks = Object.keys(p).sort((a, b) => a - b); p = p[ks.find((k) => +k >= 32) || ks[ks.length - 1]]; }
      if (typeof p !== 'string') return null;
      if (p.startsWith('data:')) return { png: p.slice(p.indexOf(',') + 1) };
      // Relativo à página ou à parte de fundo que chamou, como no Chrome.
      try { return { path: new URL(p, G.location.href).pathname }; } catch (e) { return { path: p }; }
    }
    over('action', {
      setBadgeText: set('badge', (d) => (d.text === undefined || d.text === null ? null : String(d.text))),
      setBadgeBackgroundColor: set('badgeBack', (d) => color(d.color)),
      setBadgeTextColor: set('badgeInk', (d) => color(d.color)),
      setTitle: set('title', (d) => d.title),
      setPopup: set('popup', (d) => { if (!d.popup) return ''; const u = new URL(d.popup, RT.getURL('/')); return u.pathname + u.search + u.hash; }),
      setIcon: set('icon', icon),
      enable: api((id) => call('action.set', { k: 'on', v: true, t: T(id) })),
      disable: api((id) => call('action.set', { k: 'on', v: false, t: T(id) })),
      isEnabled: api((id) => call('action.get', { k: 'on', t: T(id) })),
      getBadgeText: get('badge'), getTitle: get('title'),
      getPopup: api(async (d) => { const p = await call('action.get', { k: 'popup', t: T(d && d.tabId) }); return p ? RT.getURL(p) : ''; }),
      getBadgeBackgroundColor: api(async (d) => rgba(await call('action.get', { k: 'badgeBack', t: T(d && d.tabId) }))),
      getBadgeTextColor: api(async (d) => rgba(await call('action.get', { k: 'badgeInk', t: T(d && d.tabId) }))),
      getUserSettings: api(() => call('action.settings')),
      openPopup: api(() => call('action.open')),
      onClicked: new Ev('action.onClicked'), onUserSettingsChanged: new Ev(),
    });
    function rgba(c) { const m = /rgba?\(([^)]+)\)/.exec(c || ''); if (!m) return [0, 0, 0, 0]; const v = m[1].split(',').map(Number); return [v[0], v[1], v[2], Math.round((v[3] === undefined ? 1 : v[3]) * 255)]; }
  }

  // ---------------------------------------------------------------- Menu do botão direito

  if (PERMS.has('contextMenus') || PERMS.has('menus')) {
    const clicks = new Map();
    let auto = 0;
    const clean = (p) => { const o = Object.assign({}, p); delete o.onclick; return o; };
    const onClicked = new Ev('menus.onClicked');
    const fire = onClicked.fire;
    onClicked.fire = function (args) { const f = clicks.get(args[0].menuItemId); if (f) { try { f(...args); } catch (e) { console.error(e); } } fire.call(this, args); };
    const m = {
      ACTION_MENU_TOP_LEVEL_LIMIT: 6,
      ContextType: { ALL: 'all', PAGE: 'page', FRAME: 'frame', SELECTION: 'selection', LINK: 'link', EDITABLE: 'editable', IMAGE: 'image', VIDEO: 'video', AUDIO: 'audio', LAUNCHER: 'launcher', BROWSER_ACTION: 'browser_action', PAGE_ACTION: 'page_action', ACTION: 'action' },
      ItemType: { NORMAL: 'normal', CHECKBOX: 'checkbox', RADIO: 'radio', SEPARATOR: 'separator' },
      create(p, cb) {
        p = p || {};
        const id = p.id !== undefined && p.id !== null ? p.id : ++auto;
        if (p.onclick) { clicks.set(id, p.onclick); want('menus.onClicked'); }
        call('menus.create', Object.assign(clean(p), { id })).then(() => cb && cb(), (e) => { if (cb) withLastError(e.message, cb); else if (!(e instanceof NoBridge)) console.warn('contextMenus.create: ' + e.message); });
        return id;
      },
      update: api((id, p) => { p = p || {}; if ('onclick' in p) { if (p.onclick) clicks.set(id, p.onclick); else clicks.delete(id); } return call('menus.update', { id, props: clean(p) }); }),
      remove: api((id) => { clicks.delete(id); return call('menus.remove', { id }); }),
      removeAll: api(() => { clicks.clear(); return call('menus.clear'); }),
      onClicked,
    };
    over('contextMenus', m);
  }

  // ---------------------------------------------------------------- Painel lateral, avisos, atalhos, login

  if (PERMS.has('sidePanel')) over('sidePanel', {
    setOptions: api((o) => call('panel.set', { t: T(o.tabId), path: o.path, enabled: o.enabled })),
    getOptions: api((o) => call('panel.get', { t: T(o && o.tabId) })),
    open: api((o) => call('panel.open', { t: T(o && o.tabId) })),
    close: api((o) => call('panel.close', { t: T(o && o.tabId) })),
    setPanelBehavior: api((b) => call('panel.behavior', { click: b && b.openPanelOnActionClick })),
    getPanelBehavior: api(async () => ({ openPanelOnActionClick: !!(await call('panel.behavior', {})) })),
    getLayout: api(() => ({ side: 'right' })),
    onOpened: new Ev('panel.onOpened'), onClosed: new Ev('panel.onClosed'),
  });

  if (PERMS.has('notifications')) {
    const make = (id, o) => call('notify', { id, title: String(o.title || ''), message: String(o.message || ''), buttons: (o.buttons || []).map((b) => String(b.title || '')), stay: !!o.requireInteraction });
    const newId = () => (crypto.randomUUID ? crypto.randomUUID() : String(Math.random()));
    over('notifications', {
      create: api(async (id, o) => { if (id !== null && typeof id === 'object') { o = id; id = ''; } id = id || newId(); await make(id, o || {}); return id; }),
      update: api(async (id, o) => { await make(id, o || {}); return true; }),
      clear: api((id) => call('notify.clear', { id })),
      getAll: api(() => call('notify.all')),
      getPermissionLevel: api(() => 'granted'),
      onClicked: new Ev('notify.onClicked'), onClosed: new Ev('notify.onClosed'), onButtonClicked: new Ev('notify.onButtonClicked'),
      onPermissionLevelChanged: new Ev(), onShowSettings: new Ev(),
    });
  }

  if (MF.commands) over('commands', { getAll: api(() => call('commands.all')), onCommand: new Ev('commands.onCommand') });

  if (PERMS.has('identity')) over('identity', {
    getRedirectURL: (p) => 'https://' + RT.id + '.chromiumapp.org/' + String(p || '').replace(/^\//, ''),
    launchWebAuthFlow: api((d) => call('auth', { url: d.url, interactive: !!d.interactive })),
    getAuthToken: api(() => { throw new Error('OAuth2 com a conta do Chrome não existe no Akauan.'); }),
    getProfileUserInfo: api(() => ({ email: '', id: '' })),
    getAccounts: api(() => []), removeCachedAuthToken: api(() => {}), clearAllCachedAuthTokens: api(() => {}),
    onSignInChanged: new Ev(),
  });

  if (PERMS.has('tabGroups')) over('tabGroups', {
    TAB_GROUP_ID_NONE: -1,
    get: api((id) => call('groups.get', { id })), query: api(async (q) => (await call('groups.all')).filter((g) => Object.keys(q || {}).every((k) => k === 'windowId' || g[k] === q[k]))),
    update: api((id, p) => call('groups.update', { id, title: p.title, color: p.color, collapsed: p.collapsed })), move: api((id) => call('groups.get', { id })),
    onCreated: new Ev(), onUpdated: new Ev(), onRemoved: new Ev(), onMoved: new Ev(),
  });

  if (PERMS.has('search')) over('search', { query: api((q) => call('search', { text: q.text, tab: q.disposition && q.disposition !== 'CURRENT_TAB' })) });

  // Tamanho das telas (algumas extensões ajustam capturas por ele).
  if (PERMS.has('system.display') && !(native('system') && C.system.display)) {
    const sys = native('system') || {};
    sys.display = { getInfo: api(() => call('display')), onDisplayChanged: new Ev() };
    put('system', sys);
  }
  // Programas do computador: sem suporte no motor, a resposta é a mesma do Chrome quando o programa não está instalado.
  if (PERMS.has('nativeMessaging') && !RT.connectNative) {
    const none = 'Specified native messaging host not found.';
    over('runtime', {
      connectNative: (name) => { const p = { name, onMessage: new Ev(), onDisconnect: new Ev(), postMessage() {}, disconnect() {} }; setTimeout(() => withLastError(none, () => p.onDisconnect.fire([p])), 0); return p; },
      sendNativeMessage: api(() => { throw new Error(none); }),
    });
  }

  // Scripts que ficam registrados: no Chrome, só entram nos sites a que a extensão tem acesso (o clique não conta).
  const shape = /^(\*|[a-z-]+):\/\/([^/]*)(\/.*)$/i;
  const hostIn = (h, w) => w === '*' || h === w || (w.startsWith('*.') && (h === w.slice(2) || h.endsWith(w.slice(1))));
  const parts = (p) => { const x = shape.exec(p === '<all_urls>' ? '*://*/*' : p); return x && (x[2] || /^file$/i.test(x[1])) ? { s: x[1].toLowerCase(), h: x[2].toLowerCase(), p: x[3] } : null; };
  const schemeIn = (s, w) => s === w || (w === '*' && (s === 'http' || s === 'https'));
  const both = (m, h) => { // o que está nos dois padrões; null: nada
    const a = parts(m), b = parts(h);
    if (!a || !b) return null;
    const sch = schemeIn(a.s, b.s) ? a.s : schemeIn(b.s, a.s) ? b.s : null;
    const host = hostIn(a.h, b.h) ? a.h : hostIn(b.h, a.h) ? b.h : null;
    return sch && host !== null ? sch + '://' + host + a.p : null;
  };
  const cut = (l) => (!CFG.widened ? l : (plain(l) || []).map((x) => {
    if (!x || !x.matches) return x;
    const m = [...new Set(x.matches.flatMap((p) => (CFG.hosts || []).map((h) => both(p, h))).filter(Boolean))];
    return Object.assign({}, x, { matches: m.length ? m : ['https://sem-acesso.invalid/*'] });
  }));

  // Permissões pedidas durante o uso: o motor não tem a janela de confirmação. O Akauan pergunta, e valem ao reabrir.
  if (native('permissions')) {
    let has = C.permissions.contains.bind(C.permissions);
    // O acesso a tudo é do Akauan, não dela (ver "activeTab", abaixo). Ela vê o que tem de verdade; senão, acharia que já
    // pode tudo, e o pedido de mais acesso nem chegaria à pessoa.
    if (CFG.widened) {
      const all = C.permissions.getAll.bind(C.permissions), real = has, hid = (x) => CFG.hideRules && x === 'declarativeNetRequest', hosts = CFG.hosts || [];
      const covers = (h, o) => { const w = parts(h), a = parts(o); return !!w && !!a && schemeIn(a.s, w.s) && hostIn(a.h, w.h); };
      has = async (p) => ((p && p.permissions) || []).every((x) => !hid(x)) && ((p && p.origins) || []).every((o) => hosts.some((h) => covers(h, o))) && real({ permissions: (p && p.permissions) || [] });
      over('permissions', { contains: api(has), getAll: api(async () => { const r = await all(); return { permissions: (r.permissions || []).filter((x) => !hid(x)), origins: [...hosts] }; }) });
      const seen = JSON.parse(JSON.stringify(MF)), net = seen.declarative_net_request;
      seen.host_permissions = [...hosts];
      seen.permissions = (seen.permissions || []).filter((x) => !hid(x));
      if (net && net.rule_resources) net.rule_resources = net.rule_resources.filter((x) => x.id !== 'akauan-rede');
      if (CFG.hideRules) delete seen.declarative_net_request;
      over('runtime', { getManifest: () => JSON.parse(JSON.stringify(seen)) });
    }
    over('permissions', { request: api(async (p) => ((await has(p)) ? true : !!(await call('perm.request', { permissions: p.permissions || [], origins: p.origins || [] })))) });
  }
  over('runtime', { openOptionsPage: api(() => call('options')) });

  // Scripts de usuário: o motor não tem chrome.userScripts, mas roda arquivos da extensão. O Akauan grava cada script num
  // arquivo da pasta dela, e aqui o arquivo é registrado. Os registros do Akauan ficam fora da vista da extensão.
  if (HAS_US) {
    const S = C.scripting, PRE = 'akauan-us:', ours = (x) => x.id.startsWith(PRE);
    const reg0 = S.registerContentScripts.bind(S), upd0 = S.updateContentScripts.bind(S), reg = (l) => reg0(cut(l)), upd = (l) => upd0(cut(l)), unreg = S.unregisterContentScripts.bind(S), list = S.getRegisteredContentScripts.bind(S);
    // Um pedido de cada vez. Antes do primeiro, confere se o motor tem o mesmo que o Akauan guardou.
    let line = (async () => {
      if (!IS_SW) return;
      const want = await call('us.sync');
      if (!want) return;
      const has = (await list()).filter(ours), ids = new Set(want.map((x) => x.id));
      const extra = has.filter((x) => !ids.has(x.id)).map((x) => x.id), had = new Set(has.map((x) => x.id));
      if (extra.length) await unreg({ ids: extra });
      const old = want.filter((x) => had.has(x.id)), fresh = want.filter((x) => !had.has(x.id));
      if (old.length) await upd(old);
      if (fresh.length) await reg(fresh);
    })().catch((e) => console.warn('scripts de usuário: ' + (e && e.message)));
    const turn = (fn) => (...a) => { const p = line.then(() => fn(...a)); line = p.catch(() => {}); return p; };
    const put = (update) => api(turn(async (l) => {
      if (!l || !l.length) return;
      const n = await call('us.build', { list: l, update });
      const ids = l.map((x) => x.id);
      try { await (update ? upd(n) : reg(n)); } catch (e) { quiet('us.drop', { ids }); throw e; }
      await call('us.commit', { ids });
    }));
    const worlds = new Map();
    putNs('userScripts', {
      ExecutionWorld: { MAIN: 'MAIN', USER_SCRIPT: 'USER_SCRIPT' },
      register: put(false), update: put(true),
      getScripts: api(turn((f) => call('us.get', { ids: (f && f.ids) || null }))),
      unregister: api(turn(async (f) => {
        const ids = await call('us.check', { ids: (f && f.ids) || null });
        if (!ids.length) return;
        const has = new Set((await list()).map((x) => x.id)), out = ids.map((x) => PRE + x).filter((x) => has.has(x));
        if (out.length) await unreg({ ids: out });
        await call('us.del', { ids });
      })),
      execute: api(async (d) => {
        const path = await call('us.once', { js: d.js, world: d.world, worldId: d.worldId });
        const o = { target: d.target, files: [path], world: d.world === 'MAIN' ? 'MAIN' : 'ISOLATED' };
        if (d.injectImmediately) o.injectImmediately = true;
        try { return await C.scripting.executeScript(o); } finally { quiet('us.done', { path }); }
      }),
      // O espaço dos scripts é o mesmo das outras partes da extensão na página; as mensagens estão sempre ligadas.
      configureWorld: api((c) => { worlds.set((c && c.worldId) || '', Object.assign({}, c)); }),
      getWorldConfigurations: api(() => [...worlds.values()]),
      resetWorldConfiguration: api((id) => { worlds.delete(id || ''); }),
    });
    over('scripting', {
      getRegisteredContentScripts: api(async (f) => (await (f ? list(f) : list())).filter((x) => !ours(x))),
      unregisterContentScripts: api(async (f) => {
        if (f && f.ids) return unreg(f);
        const ids = (await list()).filter((x) => !ours(x)).map((x) => x.id);
        if (ids.length) return unreg({ ids });
      }),
    });
  }

  // "Só na aba em que você clicou" (activeTab): o motor não conhece o clique no botão do Akauan. A extensão recebe
  // acesso às páginas na instalação, e aqui ele só vale na aba em que houve o clique, como no Chrome. O acesso do motor
  // também abriria a ela todos os sites com o seu login. A rede quem segura é o motor, com as regras que o Akauan põe no
  // manifest (ExtPatch.Barrier: valem para tudo, até Worker e "offscreen"); aqui ficam os scripts, os cookies e os avisos
  // de rede. O site da aba em que houve o clique se abre só durante o pedido.
  const rulesOf = CFG.widened ? native('declarativeNetRequest') : null, TOP = 1000000000; // a prioridade da barreira: a mesma de ExtPatch.Barrier
  if (CFG.widened && native('scripting')) {
    const HOSTS = CFG.hosts || [], S = C.scripting, o = {};
    const mine = (u) => HOSTS.some((p) => matchPattern(p, u));
    const clicked = () => Promise.race([call('grants').then((l) => l || [], () => []), sleep(1500).then(() => [])]);
    const hostOf = (u) => { try { return new URL(u).hostname; } catch (e) { return ''; } };
    const near = (l, host) => !!host && l.some((x) => hostOf(x) === host); // cookies não têm porta nem "http ou https"
    // O clique vale para o site em que houve o clique: não para os quadros de outros sites dentro da página (um banco, um
    // e-mail), nem para o site a que a aba foi depois. Cada quadro pedido diz de quem é, e o código segue pelo documento
    // conferido, não pelo número da aba ou do quadro: se a página mudar no meio, ele não entra na nova.
    const NOPE = 'Cannot access contents of the page. Extension manifest must request permission to access the respective host.';
    const run = S.executeScript && S.executeScript.bind(S);
    const checked = async (d, site) => {
      const t = d.target, some = t.documentIds ? { documentIds: [...new Set(t.documentIds)] } : t.allFrames ? { allFrames: true } : { frameIds: [...new Set(t.frameIds || [0])] };
      const l = await run({ target: Object.assign({ tabId: t.tabId }, some), injectImmediately: true, func: () => [location.href, self.origin] });
      const of = (r) => { const [u, o] = r.result || ['', '']; return /^https?:/i.test(u) ? new URL(u).origin : o; };
      const free = l.filter((r) => { const o = of(r); return !!o && o !== 'null' && (o === site || mine(o + '/')); });
      if (!free.length || (t.allFrames ? !free.some((r) => r.frameId === 0) : free.length < l.length)) throw new Error(NOPE);
      return Object.assign({}, d, { target: { tabId: t.tabId, documentIds: free.map((r) => r.documentId) } });
    };
    for (const k of ['executeScript', 'insertCSS', 'removeCSS']) {
      if (!S[k] || !run) continue;
      const f = S[k].bind(S);
      o[k] = api(async (d) => {
        let site;
        try { site = await call('grant', T(d && d.target && d.target.tabId)); } catch (e) { if (!(e instanceof NoBridge)) throw e; }
        if (!site) throw new Error(NOPE);
        return f(await checked(d, site));
      });
    }
    for (const k of ['registerContentScripts', 'updateContentScripts']) if (S[k]) { const f = S[k].bind(S); o[k] = api((l) => f(cut(l))); }
    over('scripting', o);

    const NR = rulesOf, web = (u) => /^https?:/i.test(u);
    const urlOf = (i) => { try { return new URL(i && typeof i === 'object' && typeof i.url === 'string' ? i.url : String(i), G.location.href).href; } catch (e) { return ''; } };
    const edit = NR && NR.updateSessionRules ? NR.updateSessionRules.bind(NR) : null, active = NR && NR.getSessionRules ? NR.getSessionRules.bind(NR) : async () => [];
    // Se quem pediu some no meio (a janelinha fechou, a parte de fundo foi encerrada), ninguém desfaria a liberação, e o
    // site ficaria aberto até o Akauan fechar. A página desfaz as dela ao sair; o que sobrar sai pelo número da regra, que
    // guarda a hora (em segundos) e quem a criou (par: a parte de fundo, que é uma só; ímpar: uma página).
    const live = new Set(), now = () => Math.floor(Date.now() / 1000) % 1000000, FIRST = 1000000000;
    const sweep = async (boot) => {
      const old = (await active()).filter((r) => r.priority > TOP).map((r) => r.id).filter((id) => id >= FIRST && id < 2 * FIRST && !live.has(id) &&
        ((boot && id % 2 === 0) || (now() - Math.floor((id - FIRST) / 1000) + 1000000) % 1000000 > 120));
      if (old.length) await edit({ removeRuleIds: old });
    };
    if (edit && IS_SW) sweep(true).catch(() => {});
    else if (edit) G.addEventListener('pagehide', () => { if (live.size) edit({ removeRuleIds: [...live] }).catch(() => {}); });
    const through = async (u, run) => {
      if (!edit || !(await clicked()).includes(new URL(u).origin)) return run();
      sweep(false).catch(() => {});
      let id;
      do id = FIRST + now() * 1000 + Math.floor(Math.random() * 500) * 2 + (IS_SW ? 0 : 1); while (live.size < 400 && live.has(id)); // dois pedidos juntos, dois números
      const at = new URL(u).origin.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
      live.add(id);
      await edit({ addRules: [{ id, priority: TOP + 2, action: { type: 'allow' }, condition: { initiatorDomains: [RT.id], resourceTypes: ['xmlhttprequest', 'other'], regexFilter: '^' + at + '/' } }] }).catch(() => {});
      try { return await run(); } finally { live.delete(id); edit({ removeRuleIds: [id] }).catch(() => {}); }
    };
    const nFetch = G.fetch.bind(G);
    Object.defineProperty(G, 'fetch', { configurable: true, enumerable: true, writable: true, value: function fetch(i, init) {
      const u = urlOf(i);
      return !web(u) || mine(u) ? nFetch(i, init) : through(u, () => nFetch(i, init));
    } });
    if (typeof G.XMLHttpRequest === 'function') {
      const X = G.XMLHttpRequest.prototype, away = new WeakMap(), open = X.open, send = X.send, abort = X.abort;
      X.open = function (method, url, sync) {
        const u = urlOf(url);
        away.set(this, web(u) && !mine(u) && sync !== false ? { u } : null);
        return open.apply(this, arguments);
      };
      X.abort = function () { const c = away.get(this); if (c) c.off = true; return abort.call(this); };
      X.send = function (body) {
        const c = away.get(this);
        if (!c) return send.call(this, body);
        through(c.u, () => new Promise((done) => {
          if (c.off) { done(); return; }
          this.addEventListener('readystatechange', () => { if (this.readyState >= 2) done(); });
          this.addEventListener('loadend', done);
          send.call(this, body);
        })).catch(() => {});
        return undefined;
      };
    }

    const nc = native('cookies');
    if (nc) {
      const at = (c) => 'http' + (c.secure ? 's' : '') + '://' + String(c.domain || '').replace(/^\./, '') + (c.path || '/'), f = {};
      for (const k of ['get', 'set', 'remove']) {
        const g = nc[k].bind(nc);
        f[k] = api(async (q) => { const d = plain(q), u = d && d.url; if (!mine(u) && !near(await clicked(), hostOf(u))) throw new Error('No host permissions for cookies at url: "' + u + '".'); return g(d); });
      }
      // Cada cookie é conferido pelo site dele: o clique em "banco.com" não mostra os de "conta.banco.com".
      const all = nc.getAll.bind(nc);
      f.getAll = api(async (d) => { const [l, sites] = await Promise.all([all(d || {}), clicked()]); return l.filter((c) => mine(at(c)) || near(sites, hostOf(at(c)))); });
      over('cookies', f);
      only(nc.onChanged, (i) => mine(at(i.cookie)));
    }
    const wr = native('webRequest');
    if (wr) for (const k of Object.keys(wr)) if (/^on[A-Z]/.test(k) && k !== 'onActionIgnored') only(wr[k], (d) => mine(d.url));
  }
  // As regras do Akauan não são da extensão: quem não pediu essa função continua sem ela, e quem pediu não as vê.
  if (rulesOf && CFG.hideRules) put('declarativeNetRequest', undefined);
  else if (rulesOf) {
    const MINE = 'akauan-rede', up = rulesOf.updateEnabledRulesets.bind(rulesOf), on = rulesOf.getEnabledRulesets.bind(rulesOf), other = (l) => (l || []).filter((x) => x !== MINE);
    // Desviar páginas ou mexer nos cabeçalhos, só nos sites que ela declarou (ver ExtPatch.Tame, que faz o mesmo com as
    // regras que vieram prontas); e nenhuma regra dela passa por cima da barreira.
    const base = CFG.nets || [], under = (a, d) => a === d || a.endsWith('.' + d);
    const tame = (r) => {
      if (!r) return r;
      const type = r.action && r.action.type, c = r.condition || (r.condition = {});
      if (r.priority >= TOP) r.priority = TOP - 1;
      if (type !== 'redirect' && type !== 'modifyHeaders') return r;
      if (CFG.netsHttp && !c.regexFilter && (!c.urlFilter || /^\|http:\/\//i.test(c.urlFilter))) { c.urlFilter = c.urlFilter || '|http://'; return r; }
      const asked = (c.requestDomains || []).map((x) => String(x).toLowerCase());
      const have = asked.length ? [...new Set([...asked.filter((a) => base.some((d) => under(a, d))), ...base.filter((d) => asked.some((a) => under(d, a)))])] : base;
      c.requestDomains = have.length ? have : ['sem-acesso.invalid'];
      return r;
    };
    const below = (d) => { const x = plain(d); if (x && x.addRules) x.addRules = x.addRules.map(tame); return x; };
    const own = {}, seen = rulesOf.getSessionRules && rulesOf.getSessionRules.bind(rulesOf);
    for (const k of ['updateSessionRules', 'updateDynamicRules']) if (rulesOf[k]) { const f = rulesOf[k].bind(rulesOf); own[k] = api((d) => f(below(d))); }
    // Desligar regras uma a uma, só nas listas dela: a do Akauan "não existe", como no Chrome.
    for (const k of ['updateStaticRules', 'getDisabledRuleIds']) if (rulesOf[k]) { const f = rulesOf[k].bind(rulesOf); own[k] = api(async (d) => { if (d && String(d.rulesetId) === MINE) throw new Error('Invalid ruleset id: ' + MINE + '.'); return f(d); }); }
    if (seen) own.getSessionRules = api(async (f) => (await (f ? seen(f) : seen())).filter((r) => !(r.priority > TOP)));
    over('declarativeNetRequest', Object.assign(own, {
      updateEnabledRulesets: api((d) => up(Object.assign({}, d, { disableRulesetIds: other(d && d.disableRulesetIds) }))),
      getEnabledRulesets: api(async () => other(await on())),
    }));
  }
  /** Evento do motor que só entrega o que passa no teste. */
  function only(ev, test) {
    if (!ev || !ev.addListener) return;
    const add = ev.addListener.bind(ev), rem = ev.removeListener.bind(ev), has = ev.hasListener.bind(ev), map = new Map();
    ev.addListener = (f, ...more) => { if (typeof f !== 'function' || map.has(f)) return; const x = (d) => (test(d) ? f(d) : undefined); map.set(f, x); add(x, ...more); };
    ev.removeListener = (f) => { const x = map.get(f); if (x) { map.delete(f); rem(x); } };
    ev.hasListener = (f) => (map.has(f) ? has(map.get(f)) : false);
  }

  // ---------------------------------------------------------------- O que não existe aqui

  // Uma função ausente derrubava a extensão inteira na abertura ("Cannot read properties of undefined"). No lugar, uma
  // versão que avisa que não há suporte: o resto da extensão continua.
  const missing = [];
  const NS = ['alarms', 'bookmarks', 'browsingData', 'contentSettings', 'cookies', 'debugger', 'declarativeContent', 'declarativeNetRequest', 'desktopCapture', 'downloads',
    'fontSettings', 'gcm', 'history', 'idle', 'management', 'offscreen', 'pageCapture', 'power', 'privacy', 'proxy', 'readingList', 'scripting', 'sessions', 'storage',
    'tabCapture', 'topSites', 'tts', 'ttsEngine', 'userScripts', 'webNavigation', 'webRequest', 'omnibox'];
  const stub = (path) => {
    const memo = {};
    return new Proxy(memo, {
      get(o, k) {
        if (typeof k !== 'string' || k in o) return o[k];
        if (k === 'then' || k === 'toJSON') return undefined;
        if (/^on[A-Z]/.test(k)) return (o[k] = new Ev());
        if (/^[A-Z]/.test(k)) return (o[k] = stub(path + '.' + k));
        return (o[k] = api(() => { throw new Error('chrome.' + path + '.' + k + ' não existe no Akauan'); }));
      },
    });
  };
  for (const ns of NS) {
    if (ns === 'declarativeNetRequest' && CFG.hideRules) continue;
    const asked = ns === 'omnibox' ? !!MF.omnibox : ns === 'declarativeNetRequest' ? PERMS.has(ns) || PERMS.has('declarativeNetRequestWithHostAccess') : (MF.permissions || []).includes(ns);
    if (!asked || native(ns)) continue;
    missing.push(ns);
    if (ns === 'downloads') {
      const o = stub(ns);
      let seq = 0;
      o.download = api(async (d) => {
        let url = abs(d.url);
        // Arquivo montado pela própria extensão (blob:): só ela consegue abrir esse endereço, a ponte não. Numa página, o
        // download sai dali mesmo; na parte de fundo, que não tem página, o conteúdo vai junto do pedido.
        if (/^blob:/i.test(url)) {
          if (!IS_SW) {
            const a = document.createElement('a');
            a.href = url; a.download = String(d.filename || '').split(/[\\/]/).pop();
            (document.body || document.documentElement).append(a); a.click(); a.remove();
            return ++seq;
          }
          const b = await (await fetch(url)).blob();
          if (b.size > 32 * 1024 * 1024) throw new Error('Download failed: file too large');
          // O FileReader existe em service worker (só o FileReaderSync é que não); conferido no motor.
          url = await new Promise((ok, no) => { const f = new FileReader(); f.onload = () => ok(f.result); f.onerror = () => no(f.error); f.readAsDataURL(b); });
        }
        return call('download', { url, filename: d.filename });
      });
      put(ns, o);
    }
    else put(ns, stub(ns));
  }

  fillConsts();
  let tries = 0;
  function hello() {
    call('hello', { sw: IS_SW, ev: [...wants], miss: missing }).catch(() => { if (++tries < 3) setTimeout(hello, 16000); });
  }
  if (IS_SW) helloTimer = helloTimer || setTimeout(() => { helloTimer = 0; hello(); }, 0);
})();
