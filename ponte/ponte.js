// Akauan · ponte entre as extensões e o Akauan (página escondida da extensão "Akauan · ponte")
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later
//
// Recebe os pedidos das extensões (akauan-ext.js) e entrega ao Akauan; leva os avisos do Akauan às extensões. Também
// traduz o número das abas: o motor tem o dele, o Akauan tem o seu ({$t: n} marca um número de aba na mensagem).
(() => {
  'use strict';
  // O canal normal com o Akauan é o chrome.webview. Se o motor não o der a páginas de extensão, o Akauan percebe e
  // oferece outro (akauanPonte, pelo protocolo do depurador).
  let host = chrome.webview;
  if (!host) {
    if (typeof globalThis.akauanPonte !== 'function') return;
    const l = [];
    host = { postMessage: (m) => globalThis.akauanPonte(JSON.stringify(m)), addEventListener: (n, f) => l.push(f) };
    globalThis.akauanReceber = (m) => l.forEach((f) => f({ data: m }));
  }
  const byKey = new Map(), byId = new Map();   // aba do Akauan -> {t, id}; número do motor -> aba do Akauan
  // Abas descarregadas não têm número no motor: ganham um inventado. O motor sorteia o primeiro número dele em toda a
  // faixa possível, então nenhuma faixa é só nossa: vale o que está anotado aqui, e o do motor tem preferência.
  const invented = new Map();                  // número inventado -> aba do Akauan
  let how = 'nenhuma aba ainda', seq = 0;
  const pending = new Map();

  const known = (v) => { const e = byKey.get(v.k); return e && e.t === v.t && e.sure; };

  // Uma conferência por vez: duas ao mesmo tempo poderiam trocar os pares.
  let learning = Promise.resolve();
  function learn(views) { return (learning = learning.then(() => study(views || [])).catch(() => {})); }

  async function study(views) {
    const live = views.filter((v) => v.t);
    let rest = live.filter((v) => !known(v));
    if (!rest.length) return;
    const set = (v, id, sure) => {
      const old = byId.get(id);
      if (old !== undefined && old !== v.k && (byKey.get(old) || {}).id === id) byKey.delete(old); // par errado de antes
      byKey.set(v.k, { t: v.t, id, sure }); byId.set(id, v.k);
    };
    const ways = [];
    // Página que acabou de nascer pode ainda não estar na lista do motor: olha de novo antes de desistir.
    // Sem relógio: esta página fica escondida, e o motor atrasa os relógios de página escondida em até um minuto.
    for (let turn = 0; turn < 4; turn++) {
      try {
        const T = new Map((await chrome.debugger.getTargets()).filter((x) => x.tabId !== undefined).map((x) => [x.id, x.tabId]));
        const n = rest.length;
        rest = rest.filter((v) => { if (!T.has(v.t)) return true; set(v, T.get(v.t), true); return false; });
        if (rest.length < n && !ways.includes('identidade')) ways.push('identidade');
        if (!rest.some((v) => !v.t.startsWith('ordem')) || !live.some((v) => T.has(v.t))) break; // o motor não dá a identidade: não adianta insistir
      } catch (e) { ways.push('getTargets: ' + e.message); break; }
    }
    if (rest.length) {
      let nat = [];
      try { nat = (await chrome.tabs.query({})).sort((a, b) => a.id - b.id); } catch (e) { ways.push('query: ' + e.message); }
      const taken = new Set(live.filter(known).map((v) => byKey.get(v.k).id));
      const free = nat.filter((x) => !taken.has(x.id)), mine = rest.slice().sort((a, b) => a.s - b.s);
      // Pares por ordem de criação ou por endereço são palpites: valem agora e são conferidos de novo no próximo pedido.
      if (free.length && free.length === mine.length) { mine.forEach((v, i) => set(v, free[i].id, false)); rest = []; ways.push('ordem'); }
      else {
        rest = rest.filter((v) => {
          const hit = free.filter((x) => x.url === v.u);
          if (hit.length !== 1 || mine.filter((x) => x.u === v.u).length !== 1) return true;
          set(v, hit[0].id, false); return false;
        });
        ways.push('endereço');
      }
      if (rest.length) ways.push('sem par: ' + rest.length + ' (motor ' + nat.length + ', Akauan ' + live.length + ')');
    }
    how = ways.join(', ');
  }

  const walk = (o, f) => {
    if (o === null || typeof o !== 'object') return o;
    if ('$t' in o) return f(o.$t);
    if (Array.isArray(o)) return o.map((x) => walk(x, f));
    const r = {};
    for (const k of Object.keys(o)) r[k] = walk(o[k], f);
    return r;
  };
  const toId = (k) => { const e = byKey.get(k); if (e) return e.id; let id = 1000 + k; while (byId.has(id)) id++; invented.set(id, k); return id; };
  const out = (o) => walk(o, toId);

  // Uma fila só, para os pedidos chegarem na ordem em que a extensão os fez.
  let line = Promise.resolve();
  const next = (f) => { line = line.then(f).catch((e) => host.postMessage({ log: String(e && e.message) })); };
  let views = [];
  async function into(o) {
    let unknown = false;
    const conv = () => walk(o, (id) => {
      if (byId.has(id)) return { $t: byId.get(id) };
      if (invented.has(id)) return { $t: invented.get(id) };
      unknown = true; return { $t: 0 };
    });
    let r = conv();
    if (unknown) { await askViews(); unknown = false; r = conv(); }
    return r;
  }
  function askViews() {
    return new Promise((done) => {
      const q = ++seq;
      pending.set(q, async (m) => { await learn(m.v); done(); });
      host.postMessage({ q, c: 'views' });
      setTimeout(() => { if (pending.delete(q)) done(); }, 3000);
    });
  }

  chrome.runtime.onMessageExternal.addListener((m, s, reply) => {
    if (!m || m.a !== 1 || !s || !s.id) return;
    // Só as páginas e a parte de fundo da própria extensão mandam no Akauan. O que roda dentro dos sites (scripts de
    // conteúdo e scripts de usuário) também consegue escrever para cá com o nome dela, e não pode ter esse poder: um
    // script feito para um site veria todas as abas e se instalaria em todos os sites.
    const own = 'chrome-extension://' + s.id;
    if (s.origin !== undefined ? s.origin !== own : !String(s.url || '').startsWith(own + '/')) { reply({ e: 'Pedido recusado: não veio da própria extensão.' }); return; }
    next(async () => {
      const p = await into({ p: m.p, tab: s.tab ? { $t: s.tab.id } : null });
      const q = ++seq;
      pending.set(q, async (r) => { await learn(r.v); reply(r.e ? { e: r.e } : { o: out(r.o === undefined ? null : r.o) }); });
      host.postMessage({ q, x: s.id, c: String(m.c), p: p.p, ctx: p.tab });
    });
    return true;
  });

  host.addEventListener('message', (e) => {
    const m = e.data;
    if (!m) return;
    if (m.q) { const f = pending.get(m.q); pending.delete(m.q); if (f) f(m).catch((x) => host.postMessage({ log: String(x) })); return; }
    if (m.ev) next(async () => {
      await learn(m.v);
      const p = out(m.p);
      for (const id of m.to) chrome.runtime.sendMessage(id, { akauan: 1, ev: m.ev, p }).catch(() => {});
    });
    else if (m.c === 'diag') next(async () => { await learn(m.v); host.postMessage({ diag: how, tabs: byKey.size }); });
    else if (m.c === 'download') { const a = document.createElement('a'); a.href = m.url; a.download = m.name || ''; document.body.append(a); a.click(); a.remove(); }
  });
  host.postMessage({ ready: 1 });
})();
