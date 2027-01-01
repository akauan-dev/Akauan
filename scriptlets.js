// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later
// Akauan: "scriptlets" das listas (regras "+js"). Pequenas defesas que rodam antes dos scripts do site,
// só nos sites que têm regra: desarmam detectores de bloqueador, avisos e anúncios por dentro.
// Código próprio do Akauan (segue a mesma sintaxe de regras do uBlock Origin e do AdGuard).
(() => {
  'use strict';
  // Tudo o que mexe nos dados fica numa função à parte, que devolve só as regras deste site. (Hoje os dados são
  // um pedaço do próprio código-fonte, que o motor guarda enquanto o script tiver algo vivo; assim, nenhuma
  // defesa de vida longa criada mais abaixo prende referência a eles, mesmo que isso mude.)
  // Quadro sem endereço de site (about:blank, data:, blob:): nem chega a olhar os dados.
  let host;
  try { host = location.hostname; } catch (e) { return; }
  if (!host) return;
  const rules = (() => {
    // Os dados ficam num comentário dentro de uma função que nunca roda. O motor guarda o código-fonte do script de
    // qualquer jeito; o que se lê aqui é um pedaço dele (sem cópia). Escritos como texto ("..."), viravam um segundo texto
    // em cada processo de página. (O formato está em Scriptlets.cs; os dados não têm "*".)
    const DATA = (() => {
      try {
        const src = Function.prototype.toString.call(function () { /*PLUMA_SL_DATA*/ });
        const a = src.indexOf('/*'), b = src.lastIndexOf('*/');
        const d = a >= 0 && b > a ? src.slice(a + 2, b) : '';
        return d === 'PLUMA_SL_DATA' ? '' : d;
      } catch (e) { return ''; }
    })();
    const OFF = /*PLUMA_SL_OFF*/[];
    if (!DATA) return;

    // Chaves possíveis deste endereço: "a.b.c.com", "b.c.com", ... e as do tipo "google.*" e "www.google.*".
    const labels = host.split('.');
    const keys = [];
    for (let i = 0; i < labels.length; i++) {
      keys.push(labels.slice(i).join('.'));
      for (let j = i + 1; j < labels.length; j++) keys.push(labels.slice(i, j).join('.') + '.*');
    }
    const N0 = DATA.indexOf('\n'), N1 = DATA.indexOf('\n', N0 + 1), N2 = DATA.indexOf('\n', N1 + 1);
    if (N0 < 7 || N1 < 0 || N2 < 0) return;
    const drawers = DATA.slice(N0 + 1, N1).split(',');
    const digit = (c) => (c > 42 ? c - 34 : c - 33);
    // O código de 5 letras de um site (o mesmo de Scriptlets.Code). Quase todo quadro de quase toda página para aqui.
    const code = (k) => {
      let h = 0x811c9dc5, s = '';
      for (let i = 0; i < k.length; i++) h = Math.imul(h ^ k.charCodeAt(i), 0x01000193);
      h ^= h >>> 16; h = Math.imul(h, 0x85ebca6b); h ^= h >>> 13; h = Math.imul(h, 0xc2b2ae35); h = (h ^ (h >>> 16)) >>> 0;
      for (let i = 0; i < 5; i++) { const n = h % 93; s += String.fromCharCode(n < 9 ? n + 33 : n + 34); h = Math.floor(h / 93); }
      return s;
    };
    // Cada site ocupa 7 letras na gaveta dele: 4 do código e 3 com o número do conjunto de regras.
    const ids = [];
    for (const k of keys) {
      const c = code(k), n = digit(c.charCodeAt(0)), rest = c.slice(1);
      let from = 0;
      for (let i = 0; i < n; i++) from += +drawers[i];
      const box = DATA.slice(from * 7, (from + +drawers[n]) * 7);
      let at = box.indexOf(rest);
      while (at >= 0 && at % 7) at = box.indexOf(rest, at + 1);
      if (at < 0) continue;
      const id = (digit(box.charCodeAt(at + 4)) * 93 + digit(box.charCodeAt(at + 5))) * 93 + digit(box.charCodeAt(at + 6));
      if (ids.indexOf(id) < 0) ids.push(id);
    }
    if (!ids.length) return;

    const topHost = (() => {
      try {
        if (window.top === window) return host;
        const ao = location.ancestorOrigins;
        if (ao && ao.length) return new URL(ao[ao.length - 1]).hostname;
      } catch (e) {}
      return host;
    })();
    // Site protegido ou com bloqueio desligado: nada.
    if (OFF.some((d) => topHost === d || topHost.endsWith('.' + d))) return;

    // Daqui em diante, só nos sites que têm regra (poucos). Descompacta um bloco de "deflate" (RFC 1951).
    const inflate = (b) => {
      let p = 0, cur = 0, nb = 0;
      const out = [];
      const bits = (n) => { while (nb < n) { cur |= b.charCodeAt(p++) << nb; nb += 8; } const v = cur & ((1 << n) - 1); cur >>>= n; nb -= n; return v; };
      const tree = (len) => {
        const count = new Uint16Array(16), at = new Uint16Array(16), sym = new Uint16Array(len.length);
        for (const l of len) count[l]++;
        count[0] = 0;
        for (let i = 1; i < 16; i++) at[i] = at[i - 1] + count[i - 1];
        for (let i = 0; i < len.length; i++) if (len[i]) sym[at[len[i]]++] = i;
        return { count, sym };
      };
      const next = (t) => {
        for (let l = 1, c = 0, first = 0, i = 0; l < 16; l++) {
          c |= bits(1);
          const n = t.count[l];
          if (c - first < n) return t.sym[i + c - first];
          i += n; first = (first + n) << 1; c <<= 1;
        }
        throw new Error('dados');
      };
      const LB = [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258],
        LE = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0],
        DB = [1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577],
        ORDER = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];
      for (let last = 0; !last;) {
        last = bits(1);
        const kind = bits(2);
        if (kind === 0) {
          cur = 0; nb = 0;
          const n = b.charCodeAt(p) | (b.charCodeAt(p + 1) << 8);
          p += 4;
          for (let i = 0; i < n; i++) out.push(b.charCodeAt(p++));
          continue;
        }
        let lit, dist;
        if (kind === 1) {
          const l = [];
          for (let i = 0; i < 288; i++) l.push(i < 144 ? 8 : i < 256 ? 9 : i < 280 ? 7 : 8);
          lit = tree(l); dist = tree(new Array(30).fill(5));
        } else {
          const nl = bits(5) + 257, nd = bits(5) + 1, nc = bits(4) + 4, c = new Array(19).fill(0), l = [];
          for (let i = 0; i < nc; i++) c[ORDER[i]] = bits(3);
          const t = tree(c);
          while (l.length < nl + nd) {
            const s = next(t);
            if (s < 16) { l.push(s); continue; }
            const v = s === 16 ? l[l.length - 1] : 0;
            for (let n = s === 16 ? 3 + bits(2) : s === 17 ? 3 + bits(3) : 11 + bits(7); n > 0; n--) l.push(v);
          }
          lit = tree(l.slice(0, nl)); dist = tree(l.slice(nl));
        }
        for (let s; (s = next(lit)) !== 256;) {
          if (s < 256) { out.push(s); continue; }
          const n = LB[s - 257] + bits(LE[s - 257]), d = next(dist), back = DB[d] + bits(d < 4 ? 0 : (d >> 1) - 1);
          for (let i = 0; i < n; i++) out.push(out[out.length - back]);
        }
      }
      let s = '';
      for (let i = 0; i < out.length; i += 8192) s += String.fromCharCode.apply(null, out.slice(i, i + 8192));
      return s;
    };
    const opened = {};
    const text = (id) => {
      let from = N2 + 1;
      const sizes = DATA.slice(N1 + 1, N2).split(',');
      for (let b = 0; b < sizes.length; b++) {
        let end = DATA.indexOf('\n', from);
        if (end < 0) end = DATA.length;
        if (id < +sizes[b]) return (opened[b] || (opened[b] = inflate(atob(DATA.slice(from, end))).split('\n')))[id];
        id -= +sizes[b]; from = end + 1;
      }
      return '';
    };
    const rules = [];
    for (const id of ids) {
      try { for (const r of JSON.parse(text(id))) if (Array.isArray(r)) rules.push(r); } catch (e) {}
    }
    // "!": exceção feita para esta parte do site (tira a mesma regra, vinda do endereço de cima). Sozinha: tira todas.
    const not = rules.filter((r) => r[0] === '!');
    if (!not.length) return rules;
    if (not.some((r) => r.length === 1)) return;
    const out = not.map((r) => JSON.stringify(r.slice(1)));
    return rules.filter((r) => r[0] !== '!' && out.indexOf(JSON.stringify(r)) < 0);
  })();
  if (!rules || !rules.length) return;

  // Funções originais guardadas antes de qualquer troca (as regras podem mexer nelas).
  const apply = Reflect.apply;
  const defineProperty = Object.defineProperty;
  const getDesc = Object.getOwnPropertyDescriptor;
  const reTest = RegExp.prototype.test;
  const fnToStr = Function.prototype.toString;
  const nativeST = window.setTimeout;
  const nativeAEL = EventTarget.prototype.addEventListener;
  const nativeRemoveAttr = Element.prototype.removeAttribute;
  const nativeSetAttr = Element.prototype.setAttribute;
  const nativeGetAttr = Element.prototype.getAttribute;
  const nativeQSA = Document.prototype.querySelectorAll;
  const HSE = window.HTMLScriptElement;
  const MO = window.MutationObserver;
  const MAGIC = 'pluma' + Math.random().toString(36).slice(2);
  const nParse = JSON.parse, nStringify = JSON.stringify;

  const later = (fn, ms) => apply(nativeST, window, [fn, ms || 0]);
  const on = (target, type, fn, opt) => { try { apply(nativeAEL, target, [type, fn, opt]); } catch (e) {} };
  const test = (re, s) => apply(reTest, re, [s]);
  const qsa = (sel) => { try { return apply(nativeQSA, document, [sel]); } catch (e) { return []; } };
  const textOf = (x) => {
    try { return typeof x === 'function' ? apply(fnToStr, x, []) : String(x); } catch (e) { return ''; }
  };
  const isObj = (v) => v !== null && (typeof v === 'object' || typeof v === 'function');

  // Erros lançados de propósito pelas regras não aparecem no console.
  let swallowing = false;
  const abortErr = () => {
    if (!swallowing) {
      swallowing = true;
      on(window, 'error', (e) => {
        if (e && typeof e.message === 'string' && e.message.indexOf(MAGIC) >= 0) e.preventDefault();
      }, true);
    }
    return new ReferenceError(MAGIC);
  };

  // Padrão: "/regex/flags" ou texto literal. "" casa com tudo.
  const toRe = (s) => {
    if (s === undefined || s === '' || s === '*') return /^/;
    const m = /^\/(.+)\/([imsu]*)$/.exec(s);
    if (m) { try { return new RegExp(m[1], m[2]); } catch (e) { return /(?!)/; } }
    return new RegExp(String(s).replace(/[.*+?^${}()|[\]\\]/g, '\\$&'));
  };
  const needle = (s) => {
    let not = false;
    s = s || '';
    if (s.startsWith('!')) { not = true; s = s.slice(1); }
    const re = toRe(s);
    return (t) => test(re, t) !== not;
  };
  const exact = (s) => {
    if (!s) return () => true;
    if (/^\/.+\/[imsu]*$/.test(s)) { const re = toRe(s); return (t) => test(re, t); }
    return (t) => t === s;
  };

  // Troca uma função por um Proxy (para o site, continua parecendo nativa).
  const wrap = (owner, prop, handler) => {
    try {
      const orig = owner[prop];
      if (typeof orig !== 'function') return;
      owner[prop] = new Proxy(orig, { apply: handler });
    } catch (e) {}
  };

  // Segue "a.b.c" até o último nome, esperando os objetos do meio aparecerem se ainda não existem.
  // Armadilhas já montadas por nós (dono → propriedade → caminhos à espera). Várias regras sobre o mesmo objeto
  // ("ytInitialPlayerResponse.playerAds", "...adPlacements", "...adSlots") entram na mesma armadilha; antes, só a
  // primeira valia, e as outras desistiam ao achar a propriedade já trocada.
  const traps = new WeakMap();
  const trapChain = (owner, chain, onFinal) => {
    const pos = chain.indexOf('.');
    if (pos < 0) { onFinal(owner, chain); return; }
    const prop = chain.slice(0, pos), rest = chain.slice(pos + 1);
    let v;
    try { v = owner[prop]; } catch (e) { return; }
    if (isObj(v)) { trapChain(v, rest, onFinal); return; }
    let mine = traps.get(owner);
    const waiting = mine && mine.get(prop);
    if (waiting) { waiting.push([rest, onFinal]); return; }
    let d;
    try { d = getDesc(owner, prop); } catch (e) {}
    if (d && (d.get || d.set || d.configurable === false)) return;
    const list = [[rest, onFinal]];
    try {
      defineProperty(owner, prop, {
        configurable: true, enumerable: true,
        get() { return v; },
        set(a) { v = a; if (isObj(a)) for (const [r, f] of list.slice()) trapChain(a, r, f); },
      });
      if (!mine) traps.set(owner, mine = new Map());
      mine.set(prop, list);
    } catch (e) {}
  };

  // Segue "a.b.c" só por objetos que já existem (para regras que vigiam funções já presentes).
  const resolve = (chain) => {
    let owner = window;
    for (;;) {
      const pos = chain.indexOf('.');
      if (pos < 0) break;
      try { owner = owner[chain.slice(0, pos)]; } catch (e) { return null; }
      if (!isObj(owner)) return null;
      chain = chain.slice(pos + 1);
    }
    return [owner, chain];
  };

  // Intercepta leitura e escrita de owner[prop], chamando check() antes (check pode lançar o erro).
  const guardProp = (chain, check) => {
    const r = resolve(chain);
    if (!r) return;
    const [owner, prop] = r;
    let d;
    try { d = getDesc(owner, prop); } catch (e) {}
    if (d && d.configurable === false) return;
    let value;
    try { value = owner[prop]; } catch (e) {}
    try {
      defineProperty(owner, prop, {
        configurable: true, enumerable: d ? d.enumerable : true,
        get() { check(); return d && d.get ? apply(d.get, this, []) : value; },
        set(a) { check(); if (d && d.set) apply(d.set, this, [a]); else value = a; },
      });
    } catch (e) {}
  };

  // Quando rodar regras que mexem no documento.
  const whenReady = (run, behavior) => {
    behavior = behavior || '';
    const stay = behavior.indexOf('stay') >= 0;
    const complete = behavior.indexOf('complete') >= 0;
    const start = () => {
      run();
      if (!stay) return;
      let queued = false;
      const mo = new MO(() => {
        if (queued) return;
        queued = true;
        later(() => { queued = false; run(); }, 0);
      });
      try { mo.observe(document.documentElement || document, { childList: true, subtree: true, attributes: true }); } catch (e) {}
    };
    if (behavior.indexOf('asap') >= 0) { run(); }
    const rs = document.readyState;
    if (complete) { if (rs === 'complete') start(); else on(window, 'load', start, { once: true }); return; }
    if (rs === 'loading') on(document, 'DOMContentLoaded', start, { once: true });
    else start();
  };

  const scriptText = (el) => {
    const t = el.textContent;
    if (t && t.trim()) return t;
    const m = /^data:([^,]*),([\s\S]*)$/.exec((el.src || '').trim());
    if (!m) return '';
    try { return /;base64$/.test(m[1]) ? atob(m[2]) : decodeURIComponent(m[2]); } catch (e) { return ''; }
  };

  const constValue = (raw) => {
    switch (raw) {
      case 'undefined': return [undefined];
      case 'false': return [false];
      case 'true': return [true];
      case 'null': return [null];
      case "''": case '""': case 'emptyStr': return [''];
      case 'noopFunc': return [function () {}];
      case 'trueFunc': return [function () { return true; }];
      case 'falseFunc': return [function () { return false; }];
      case 'throwFunc': return [function () { throw abortErr(); }];
      case 'noopCallbackFunc': return [function () { return function () {}; }];
      case 'noopThisFunc': return [function () { return this; }];
      case '[]': case 'emptyArr': return [[]];
      case '{}': case 'emptyObj': return [{}];
      case 'yes': case 'no': return [raw];
    }
    if (/^-?\d+$/.test(raw)) { const n = parseInt(raw, 10); if (Math.abs(n) <= 0x7FFF) return [n]; }
    return null;
  };

  const SAFE_COOKIE = new Set(['true', 'false', 'yes', 'y', 'no', 'n', 'ok', 'on', 'off', 'accept', 'accepted',
    'reject', 'rejected', 'allow', 'allowed', 'deny', 'denied', 'essential', 'nonessential', 'checked',
    'unchecked', 'hide', 'show', 'necessary', 'required', 'approved', 'disapproved', 'dismiss', 'dismissed', '']);

  const fetchKeys = new Set(['url', 'method', 'mode', 'body', 'headers', 'credentials', 'cache', 'redirect',
    'referrer', 'referrerPolicy', 'integrity', 'keepalive', 'priority']);
  const conditions = (s) => {
    const out = [];
    for (const tok of (s || '').split(/\s+/)) {
      if (!tok) continue;
      const i = tok.indexOf(':');
      let k = 'url', v = tok;
      if (i > 0 && fetchKeys.has(tok.slice(0, i))) { k = tok.slice(0, i); v = tok.slice(i + 1); }
      out.push([k, toRe(v)]);
    }
    return out;
  };
  const matches = (conds, d) => conds.every(([k, re]) => d[k] !== undefined && test(re, String(d[k])));
  // Os dados de um pedido de fetch (endereço, método e o resto), para casar com "propsToMatch".
  const requestOf = (args) => {
    const d = {};
    try {
      const res = args[0], init = args[1];
      if (window.Request && res instanceof Request) {
        for (const k of fetchKeys) { try { d[k] = res[k]; } catch (e) {} }
      } else d.url = String(res);
      if (init && typeof init === 'object') for (const k of Object.keys(init)) d[k] = init[k];
    } catch (e) {}
    return d;
  };
  // Argumentos nomeados do uBlock no fim da regra: ..., 'propsToMatch', valor, ...
  const vararg = (extra, name) => {
    // (em qualquer posição: uma regra com um argumento posicional a mais não deixa o filtro de endereço de fora)
    for (let i = 0; i + 1 < extra.length; i++) if (extra[i] === name) return extra[i + 1];
    return '';
  };
  // Caminhos a tirar de um objeto ("a.b.c", "[]" e "*" valem qualquer chave). Devolve uma função que tira e diz
  // se tirou algo (null: regra sem caminho). needle: só mexe se todos esses caminhos existirem.
  const pruner = (rawPrune, rawNeedle) => {
    const paths = (s) => (s || '').split(/ +/).filter(Boolean).map((p) => p.split('.'));
    const prune = paths(rawPrune), need = paths(rawNeedle);
    if (!prune.length) return null;
    const wild = (k) => k === '[]' || k === '*';
    const has = (o, segs, i) => {
      if (!isObj(o)) return false;
      const k = segs[i];
      if (i === segs.length - 1) return wild(k) ? Object.keys(o).length > 0 : Object.prototype.hasOwnProperty.call(o, k);
      if (wild(k)) { for (const v of Object.values(o)) if (has(v, segs, i + 1)) return true; return false; }
      return has(o[k], segs, i + 1);
    };
    const del = (o, segs, i) => {
      if (!isObj(o)) return;
      const k = segs[i];
      if (i === segs.length - 1) {
        if (wild(k)) { if (Array.isArray(o)) o.length = 0; else for (const x of Object.keys(o)) delete o[x]; }
        else delete o[k];
        return;
      }
      if (wild(k)) { for (const v of Object.values(o)) del(v, segs, i + 1); return; }
      del(o[k], segs, i + 1);
    };
    return (o) => {
      try {
        if (!isObj(o)) return false;
        if (need.length && !need.every((p) => has(o, p, 0))) return false;
        let any = false;
        for (const p of prune) if (has(o, p, 0)) { del(o, p, 0); any = true; }
        return any;
      } catch (e) { return false; }
    };
  };

  const S = {
    'set-constant'(chain, raw, wrapAs) {
      if (!chain || raw === undefined) return;
      const cv = constValue(raw);
      if (!cv) return;
      let value = cv[0];
      if (wrapAs === 'asFunction') { const v = value; value = function () { return v; }; }
      else if (wrapAs === 'asCallback') { const v = value; value = function () { return function () { return v; }; }; }
      else if (wrapAs === 'asResolved') value = Promise.resolve(value);
      else if (wrapAs === 'asRejected') { value = Promise.reject(value); value.catch(() => {}); }
      // O site define um valor de outro tipo: desiste (é sinal de que a regra não serve mais e quebraria o site).
      const clash = (v) => v !== undefined && v !== null && value !== undefined && value !== null && typeof v !== typeof value;
      trapChain(window, chain, (owner, prop) => {
        let d;
        try { d = getDesc(owner, prop); } catch (e) {}
        if (d && d.configurable === false) return;
        if (d && 'value' in d && clash(d.value)) return;
        try {
          defineProperty(owner, prop, {
            configurable: true, enumerable: true,
            get() { return value; },
            set(a) {
              if (clash(a)) { try { defineProperty(owner, prop, { value: a, writable: true, configurable: true, enumerable: true }); } catch (e) {} }
            },
          });
        } catch (e) {}
      });
    },

    'abort-on-property-read'(chain) {
      if (!chain) return;
      trapChain(window, chain, (owner, prop) => {
        let d;
        try { d = getDesc(owner, prop); } catch (e) {}
        if (d && d.configurable === false) return;
        try { defineProperty(owner, prop, { configurable: true, get() { throw abortErr(); }, set() {} }); } catch (e) {}
      });
    },

    'abort-on-property-write'(chain) {
      if (!chain) return;
      trapChain(window, chain, (owner, prop) => {
        let d;
        try { d = getDesc(owner, prop); } catch (e) {}
        if (d && d.configurable === false) return;
        try { delete owner[prop]; } catch (e) {}
        try { defineProperty(owner, prop, { configurable: true, get() { return undefined; }, set() { throw abortErr(); } }); } catch (e) {}
      });
    },

    'abort-current-script'(chain, pattern, context) {
      if (!chain) return;
      const me = document.currentScript;
      const t = pattern ? needle(pattern) : null;
      const c = context ? needle(context) : null;
      guardProp(chain, () => {
        const e = document.currentScript;
        if (!(e instanceof HSE) || e === me) return;
        if (c && !c(e.src || '')) return;
        if (t && !t(scriptText(e))) return;
        throw abortErr();
      });
    },

    'abort-on-stack-trace'(chain, pattern) {
      if (!chain || !pattern) return;
      const t = needle(pattern);
      guardProp(chain, () => {
        let s = '';
        try { s = new Error().stack || ''; } catch (e) {}
        if (t(s)) throw abortErr();
      });
    },

    'no-setTimeout-if'(n, d) { timerDefuser('setTimeout', n, d); },
    'no-setInterval-if'(n, d) { timerDefuser('setInterval', n, d); },

    'adjust-setTimeout'(n, d, b) { booster('setTimeout', n, d, b); },
    'adjust-setInterval'(n, d, b) { booster('setInterval', n, d, b); },

    'no-requestAnimationFrame-if'(n) {
      if (!n) return;
      const t = needle(n);
      wrap(window, 'requestAnimationFrame', (target, self, args) => {
        if (t(textOf(args[0]))) args[0] = function () {};
        return apply(target, self, args);
      });
    },

    'addEventListener-defuser'(type, pattern) {
      if (!type && !pattern) return;
      const tt = exact(type), tp = needle(pattern);
      wrap(EventTarget.prototype, 'addEventListener', (target, self, args) => {
        let text = '';
        try {
          const h = args[1];
          text = typeof h === 'function' ? textOf(h) : (h && typeof h.handleEvent === 'function' ? textOf(h.handleEvent) : String(h));
        } catch (e) {}
        if (tt(String(args[0])) && tp(text)) return undefined;
        return apply(target, self, args);
      });
    },

    'no-window-open-if'(pattern) {
      const t = needle(pattern);
      wrap(window, 'open', (target, self, args) => {
        const url = args[0] === undefined ? '' : String(args[0]);
        if (!t(url)) return apply(target, self, args);
        const w = {
          closed: false, opener: window, name: '',
          focus() {}, blur() {}, postMessage() {}, close() { w.closed = true; },
          location: { href: 'about:blank', assign() {}, replace() {} },
          document: { write() {}, writeln() {}, open() {}, close() {} },
        };
        return w;
      });
    },

    'prevent-fetch'(props, body, type) {
      if (!props) return;
      const all = props === '*';
      const conds = all ? [] : conditions(props);
      wrap(window, 'fetch', (target, self, args) => {
        const d = requestOf(args);
        if (!all && !matches(conds, d)) return apply(target, self, args);
        const text = body === 'emptyObj' || body === '{}' ? '{}' : body === 'emptyArr' || body === '[]' ? '[]' : '';
        const r = new Response(text, { status: 200, statusText: 'OK' });
        const opaque = type === 'opaque' || (type !== 'basic' && type !== 'cors' && d.mode === 'no-cors');
        try {
          defineProperty(r, 'url', { value: d.url || '' });
          defineProperty(r, 'type', { value: opaque ? 'opaque' : (type === 'cors' ? 'cors' : 'basic') });
          if (opaque) {
            defineProperty(r, 'status', { value: 0 });
            defineProperty(r, 'ok', { value: false });
            defineProperty(r, 'statusText', { value: '' });
          }
        } catch (e) {}
        return Promise.resolve(r);
      });
    },

    'no-xhr-if'(props) {
      if (!props) return;
      const all = props === '*';
      const conds = all ? [] : conditions(props);
      const X = window.XMLHttpRequest;
      if (!X) return;
      const marked = new WeakMap();
      wrap(X.prototype, 'open', (target, xhr, args) => {
        const d = { method: String(args[0] || 'GET'), url: String(args[1] || '') };
        if (all || matches(conds, d)) marked.set(xhr, d); else marked.delete(xhr);
        return apply(target, xhr, args);
      });
      wrap(X.prototype, 'send', (target, xhr, args) => {
        const d = marked.get(xhr);
        if (!d) return apply(target, xhr, args);
        later(() => {
          try {
            defineProperty(xhr, 'readyState', { value: 4, configurable: true });
            defineProperty(xhr, 'status', { value: 200, configurable: true });
            defineProperty(xhr, 'statusText', { value: 'OK', configurable: true });
            defineProperty(xhr, 'response', { value: '', configurable: true });
            defineProperty(xhr, 'responseText', { value: '', configurable: true });
            defineProperty(xhr, 'responseURL', { value: d.url, configurable: true });
            for (const ev of ['readystatechange', 'load', 'loadend']) xhr.dispatchEvent(new Event(ev));
          } catch (e) {}
        }, 1);
      });
    },

    'json-prune'(rawPrune, rawNeedle) {
      const prune = pruner(rawPrune, rawNeedle);
      if (!prune) return;
      const fix = (o) => { prune(o); return o; };
      wrap(JSON, 'parse', (target, self, args) => fix(apply(target, self, args)));
      if (window.Response) wrap(Response.prototype, 'json', (target, self, args) => apply(target, self, args).then(fix));
    },

    // Como json-prune, mas só nas respostas de fetch que casam com "propsToMatch" (endereço, método...). A resposta
    // nova serve tanto para .json() quanto para .text() seguido de JSON.parse.
    'json-prune-fetch-response'(rawPrune, rawNeedle, ...extra) {
      const prune = pruner(rawPrune, rawNeedle);
      if (!prune || !window.fetch || !window.Response) return;
      const props = vararg(extra, 'propsToMatch');
      const conds = props ? conditions(props) : null;
      wrap(window, 'fetch', (target, self, args) => {
        const p = apply(target, self, args);
        if (conds && !matches(conds, requestOf(args))) return p;
        return p.then((res) => {
          let copy;
          try { copy = res.clone(); } catch (e) { return res; }
          return copy.text().then((text) => {
            let o;
            try { o = apply(nParse, JSON, [text]); } catch (e) { return res; }
            if (!prune(o)) return res; // nada a tirar: a resposta original, intacta
            const out = new Response(apply(nStringify, JSON, [o]), { status: res.status, statusText: res.statusText, headers: res.headers });
            for (const k of ['url', 'type', 'redirected']) { try { defineProperty(out, k, { value: res[k] }); } catch (e) {} }
            return out;
          }, () => res);
        });
      });
    },

    // O mesmo para XMLHttpRequest (response e responseText).
    'json-prune-xhr-response'(rawPrune, rawNeedle, ...extra) {
      const prune = pruner(rawPrune, rawNeedle);
      const X = window.XMLHttpRequest;
      if (!prune || !X) return;
      const props = vararg(extra, 'propsToMatch');
      const conds = props ? conditions(props) : null;
      const P = X.prototype;
      const dResp = getDesc(P, 'response'), dText = getDesc(P, 'responseText'), dState = getDesc(P, 'readyState');
      if (!dResp || !dResp.get || !dState || !dState.get) return;
      const marked = new WeakMap();
      wrap(P, 'open', (target, xhr, args) => {
        const d = { method: String(args[0] || 'GET'), url: String(args[1] || '') };
        if (!conds || matches(conds, d)) marked.set(xhr, {}); else marked.delete(xhr);
        return apply(target, xhr, args);
      });
      // Calcula uma vez, quando a resposta termina de chegar.
      const result = (xhr) => {
        const m = marked.get(xhr);
        if (!m) return null;
        if (m.done) return m;
        if (apply(dState.get, xhr, []) !== 4) return null;
        m.done = true;
        try {
          const type = xhr.responseType;
          const raw = apply(dResp.get, xhr, []);
          if (type === 'json') { if (isObj(raw) && prune(raw)) m.obj = raw; } // o motor monta um objeto novo a cada leitura
          else if (type === '' || type === 'text') {
            const o = apply(nParse, JSON, [raw]);
            if (prune(o)) m.text = apply(nStringify, JSON, [o]);
          }
        } catch (e) {}
        return m;
      };
      const getter = (orig) => function () {
        const m = result(this);
        if (m && m.obj !== undefined) return m.obj;
        return m && m.text !== undefined ? m.text : apply(orig, this, []);
      };
      try {
        defineProperty(P, 'response', { configurable: true, enumerable: dResp.enumerable, get: getter(dResp.get) });
        if (dText && dText.get) defineProperty(P, 'responseText', { configurable: true, enumerable: dText.enumerable, get: getter(dText.get) });
      } catch (e) {}
    },

    'set-cookie'(name, value, path) {
      if (!name || value === undefined) return;
      const v = String(value);
      if (!(SAFE_COOKIE.has(v.toLowerCase()) || (/^\d+$/.test(v) && +v <= 0x7FFF))) return;
      const n = encodeURIComponent(name);
      try {
        if (document.cookie.split(/;\s*/).indexOf(n + '=' + v) >= 0) return;
        let c = n + '=' + encodeURIComponent(v);
        if (path !== 'none') c += '; path=/';
        document.cookie = c;
      } catch (e) {}
    },

    'set-local-storage-item'(key, value) { storage('localStorage', key, value); },
    'set-session-storage-item'(key, value) { storage('sessionStorage', key, value); },

    'remove-attr'(attrs, selector, behavior) {
      const tokens = (attrs || '').split(/\s*\|\s*/).filter(Boolean);
      if (!tokens.length) return;
      const sel = selector || tokens.map((a) => '[' + a + ']').join(',');
      whenReady(() => {
        for (const el of qsa(sel)) for (const a of tokens) { try { apply(nativeRemoveAttr, el, [a]); } catch (e) {} }
      }, behavior);
    },

    'remove-class'(classes, selector, behavior) {
      const tokens = (classes || '').split(/\s*\|\s*/).filter(Boolean);
      if (!tokens.length) return;
      const sel = selector || tokens.map((c) => '.' + c).join(',');
      whenReady(() => {
        for (const el of qsa(sel)) { try { el.classList.remove(...tokens); } catch (e) {} }
      }, behavior);
    },

    'set-attr'(selector, attr, value) {
      if (!selector || !attr || /^on/i.test(attr)) return;
      value = value === undefined ? '' : String(value);
      let copy = null;
      if (/^\[.+\]$/.test(value)) copy = value.slice(1, -1);
      else if (!(value === '' || value === 'true' || value === 'false' || (/^\d+$/.test(value) && +value <= 0x7FFF))) return;
      whenReady(() => {
        for (const el of qsa(selector)) {
          try {
            const v = copy ? apply(nativeGetAttr, el, [copy]) : value;
            if (v === null || apply(nativeGetAttr, el, [attr]) === v) continue;
            apply(nativeSetAttr, el, [attr, v]);
          } catch (e) {}
        }
      }, 'stay');
    },

    'remove-node-text'(nodeName, pattern) {
      if (!nodeName || !pattern) return;
      const nn = exact(nodeName.toLowerCase()), t = needle(pattern);
      const handle = (node) => {
        try {
          if (node.nodeType === 1 && nn(node.nodeName.toLowerCase())) {
            if (t(node.textContent)) node.textContent = '';
          } else if (node.nodeType === 3 && node.parentNode && nn(node.parentNode.nodeName.toLowerCase())) {
            if (t(node.nodeValue)) node.nodeValue = '';
          }
        } catch (e) {}
      };
      const mo = new MO((records) => {
        for (const r of records) for (const n of r.addedNodes) handle(n);
      });
      try { mo.observe(document, { childList: true, subtree: true }); } catch (e) { return; }
      on(window, 'load', () => mo.disconnect(), { once: true });
    },

    'noeval-if'(n) {
      if (!n) return;
      const t = needle(n);
      wrap(window, 'eval', (target, self, args) => (t(String(args[0])) ? undefined : apply(target, self, args)));
    },

    'prevent-refresh'(delay) {
      whenReady(() => {
        const m = qsa('meta[http-equiv="refresh" i][content]')[0];
        if (!m) return;
        let s = parseInt(delay || m.getAttribute('content'), 10);
        if (isNaN(s)) s = 0;
        later(() => { try { window.stop(); } catch (e) {} }, Math.max(0, s * 1000 - 500));
      });
    },
  };

  const timerDefuser = (fnName, n, d) => {
    if (!n && !d) return;
    const t = needle(n);
    let dNot = false, dv = NaN;
    if (d) { if (d.startsWith('!')) { dNot = true; d = d.slice(1); } dv = parseInt(d, 10); }
    wrap(window, fnName, (target, self, args) => {
      const okText = n ? t(textOf(args[0])) : true;
      const okDelay = isNaN(dv) ? true : ((Number(args[1]) === dv) !== dNot);
      if (okText && okDelay) args[0] = function () {};
      return apply(target, self, args);
    });
  };

  const booster = (fnName, n, d, b) => {
    const any = !n || n === '*';
    const t = needle(any ? '' : n);
    const dv = d === '*' ? -1 : (parseInt(d, 10) || 1000);
    let bv = parseFloat(b);
    if (!(bv >= 0.001 && bv <= 50)) bv = 0.05;
    wrap(window, fnName, (target, self, args) => {
      if ((dv < 0 || Number(args[1]) === dv) && (any || t(textOf(args[0])))) args[1] = (Number(args[1]) || 0) * bv;
      return apply(target, self, args);
    });
  };

  const storage = (kind, key, value) => {
    if (!key || value === undefined) return;
    let st;
    try { st = window[kind]; } catch (e) { return; }
    if (!st) return;
    try {
      if (value === '$remove$') { st.removeItem(key); return; }
      const v = value === 'emptyArr' ? '[]' : value === 'emptyObj' ? '{}' : value === 'emptyStr' ? '' : String(value);
      const okv = ['undefined', 'false', 'true', 'null', '', '[]', '{}', 'yes', 'no', 'on', 'off'].indexOf(v) >= 0 ||
        (/^\d+$/.test(v) && +v <= 0x7FFF);
      if (okv) st.setItem(key, v);
    } catch (e) {}
  };

  for (const r of rules) {
    const fn = S[r[0]];
    if (!fn) continue;
    try { fn(...r.slice(1)); } catch (e) {}
  }
})();
