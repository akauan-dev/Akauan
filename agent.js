// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later
// Akauan: script injetado em cada página (roda antes dos scripts do site).
// Responsável por: bloqueio de AV1, bloqueio de vídeo automático, controle de
// velocidade de vídeo, filtro de palavras, elementos escondidos, embeds sob
// demanda, pré-busca e detecção de abas que consomem CPU em segundo plano.
(() => {
  'use strict';
  if (window.__pluma) return;
  // Páginas das próprias extensões (janelinha, opções): são delas, o Akauan não mexe (nem bloqueio, nem estilos).
  if (/^(chrome-)?extension:$/.test(location.protocol)) return;
  // Editor de PDF do Akauan (PDF.js, em https://pdf.akauan/): página do próprio Akauan, nada a bloquear ou mudar.
  if (location.hostname === 'pdf.akauan') return;

  const CFG = /*PLUMA_CONFIG*/{};

  const isTop = window.top === window;
  // Estado interno do script. Fica só aqui dentro: a página não alcança nada dele. (Até a 1.5.66 ele ficava em
  // window.__pluma, e qualquer site podia chamar as funções: desligar o filtro de palavras e os ocultamentos, ou
  // mandar um Pix inventado para a barra de conferência.) Em window fica só a marca "já rodou", sem nada dentro.
  const P = {};
  try { Object.defineProperty(window, '__pluma', { value: true, configurable: false }); } catch (e) { return; }
  // Código desta cópia do script: vai em toda mensagem ao Akauan, e o Akauan só aceita as que o trazem. A página
  // não o vê (o "chrome.webview" fica escondido dela logo abaixo).
  const nonce = (() => {
    try { const a = new Uint32Array(4); crypto.getRandomValues(a); return Array.from(a, (x) => x.toString(36)).join(''); }
    catch (e) { return Math.random().toString(36).slice(2) + Math.random().toString(36).slice(2); }
  })();

  // O Prime Video (e outros sites com aplicativo próprio para Windows) acham que estão dentro do
  // aplicativo deles quando enxergam o "chrome.webview" do motor, tentam conversar com ele e travam
  // (sem botões de play). A página deixa de enxergá-lo; só o Akauan continua usando, por aqui.
  const WV = (() => {
    try {
      const c = window.chrome, w = c && c.webview;
      if (!w) return null;
      const api = { post: w.postMessage.bind(w), on: w.addEventListener.bind(w), restore: () => {} };
      const d = Object.getOwnPropertyDescriptor(c, 'webview');
      if (!d || d.configurable) {
        Object.defineProperty(c, 'webview', { configurable: true, enumerable: false, get: () => undefined, set: () => {} });
        api.restore = () => {
          try { if (d) Object.defineProperty(c, 'webview', d); else delete c.webview; } catch (e) {}
        };
      } else {
        // Propriedade travada: troca o "window.chrome" por uma cópia sem ela.
        const wd = Object.getOwnPropertyDescriptor(window, 'chrome');
        if (wd && wd.configurable) {
          const copy = Object.create(Object.getPrototypeOf(c));
          for (const k of Object.getOwnPropertyNames(c)) {
            if (k !== 'webview') try { Object.defineProperty(copy, k, Object.getOwnPropertyDescriptor(c, k)); } catch (e) {}
          }
          Object.defineProperty(window, 'chrome', { configurable: true, enumerable: wd.enumerable, writable: true, value: copy });
          api.restore = () => { try { Object.defineProperty(window, 'chrome', wd); } catch (e) {} };
        }
      }
      return api;
    } catch (e) { return null; }
  })();
  // Página sendo montada de antemão (clique instantâneo, seção 7): ainda não é a página da aba. O que ela
  // mandaria ao Akauan espera até ela aparecer de fato, senão as respostas iriam para a página anterior.
  const prerendering = () => { try { return document.prerendering === true; } catch (e) { return false; } };
  const whenShown = (fn) => {
    if (prerendering()) document.addEventListener('prerenderingchange', fn, { once: true });
    else fn();
  };
  // Senha desta abertura do Akauan, posta no script (a página não consegue ler o código dele). Vai em toda mensagem e nunca
  // volta: um quadro em branco criado pela página, onde o motor não põe este script, tem o canal, mas não tem a senha.
  const KEY = CFG.key || '';
  let held = null;
  // A página recebeu o "chrome.webview" de volta (seção final): o Akauan passa a ignorar os avisos desta página.
  let exposed = false;
  // Guardados antes de qualquer script do site: ele não consegue trocar o código das mensagens nem a fila (um
  // "Object.prototype.nonce" ou um "Array.prototype.push" trocado pela página fariam as mensagens sumirem).
  const defProp = Object.defineProperty, bareObj = Object.create;
  // Descrição sem nada herdado, e "toJSON" vazio: com um "Object.prototype.toJSON" (ou "get") da página, ela leria o
  // código das mensagens na hora em que o motor as transforma em texto.
  const own = (m, k, v, shown) => { const d = bareObj(null); d.value = v; d.enumerable = shown; d.writable = true; d.configurable = true; defProp(m, k, d); };
  const post = (m) => {
    if (m && typeof m === 'object') { own(m, 'nonce', nonce, true); own(m, 'key', KEY, true); own(m, 'toJSON', undefined, false); }
    if (prerendering()) {
      if (!held) {
        held = { n: 0, q: Object.create(null) };
        whenShown(() => { const h = held; held = null; for (let i = 0; i < h.n; i++) post(h.q[i]); });
      }
      if (held.n < 500) held.q[held.n++] = m;
      return;
    }
    try { if (WV) WV.post(m); } catch (e) {}
  };

  // PDF aberto no leitor do motor: o Akauan liga o "Editar este PDF" no botão PDF. Nada do resto roda aqui
  // (vale também em site protegido: o PDF do banco ou do tribunal pode ser marcado).
  if (isTop && document.contentType === 'application/pdf') { post({ type: 'pdf' }); return; }

  const topHost = (() => {
    try {
      if (isTop) return location.hostname;
      const ao = location.ancestorOrigins;
      if (ao && ao.length) return new URL(ao[ao.length - 1]).hostname;
    } catch (e) {}
    return location.hostname;
  })();

  const hostIn = (host, list) => (list || []).some((d) => host === d || host.endsWith('.' + d));

  // Site protegido (banco, governo...): o Akauan não interfere em nada nesta página.
  if (hostIn(topHost, CFG.protectedSites)) return;

  // Limpeza de links, na chegada: parâmetros de rastreio (utm_, fbclid...) que vieram por um redirecionamento ou de
  // uma página do mesmo site. Sai do endereço antes de qualquer script do site rodar. Sem parâmetros, não custa nada.
  if (isTop && CFG.track && location.search.length > 1) try {
    const kept = location.search.slice(1).split('&').filter((p) => {
      let n = p.split('=')[0];
      try { n = decodeURIComponent(n); } catch (e) {}
      n = n.toLowerCase();
      return !(n.startsWith('utm_') || CFG.track.includes(n));
    }).join('&');
    if (kept.length < location.search.length - 1) history.replaceState(history.state, '', location.pathname + (kept ? '?' + kept : '') + location.hash);
  } catch (e) {}

  // ---------------------------------------------------------------------------
  // 0. Proteção contra golpes (roda também nos quadros internos).
  // 0d. Conferir Pix e boleto antes de pagar. Quando a página mostra (ou você copia) um Pix copia e cola ou a linha
  //     digitável de um boleto, o código vai para o Akauan, que lê o que está escrito nele (quem recebe, valor, tipo
  //     da chave, banco, vencimento) e mostra numa barra. Tudo neste computador. Custo: nada enquanto a página está
  //     parada; uma olhada nos campos da página ao carregar e depois de cliques seus (no máximo 12 por página).
  let payLook = null;
  if (CFG.payCheck) (() => {
    const PIX = /000201[^\n\r]{20,900}?6304[0-9A-Fa-f]{4}/y;
    const GUI = /br\.gov\.bcb\.pix/i;
    // O código Pix lido campo a campo (2 dígitos de tipo, 2 de tamanho, o valor) a partir de "at", até o campo 63
    // (o CRC). Null se a estrutura não fecha.
    const TWO = /^\d\d$/;
    const pixAt = (t, at) => {
      const end = Math.min(t.length, at + 1000);
      let i = at;
      while (i + 4 <= end) {
        const id = t.substr(i, 2), ls = t.substr(i + 2, 2);
        if (!TWO.test(id) || !TWO.test(ls)) return null;
        const len = +ls;
        if (id === '63') return len === 4 && /^[0-9A-Fa-f]{4}$/.test(t.substr(i + 4, 4)) ? t.slice(at, i + 8) : null;
        i += 4 + len;
      }
      return null;
    };
    // "000201" pode aparecer antes do código (número de pedido, CEP, código de produto). Antes, a leitura começava
    // no primeiro, pegava lixo junto e o Pix de verdade passava sem aviso. Agora tenta cada ocorrência: vale a primeira
    // cuja estrutura fecha; se nenhuma fechar (código adulterado), a primeira que parece um Pix, como antes.
    const pixIn = (t) => {
      let loose = null;
      for (let at = t.indexOf('000201'), n = 0; at >= 0 && n < 40; at = t.indexOf('000201', at + 1), n++) {
        const c = pixAt(t, at);
        if (c && GUI.test(c)) return c;
        if (!loose) { PIX.lastIndex = at; const m = PIX.exec(t); if (m && GUI.test(m[0])) loose = m[0]; }
      }
      return loose;
    };
    const BOL = /(?:^|[^\d.])(\d{5}[.\s]?\d{5}\s+\d{5}[.\s]?\d{6}\s+\d{5}[.\s]?\d{6}\s+\d\s+\d{14})(?!\d)/;
    const ARR = /(?:^|[^\d])((?:\d{11}[-\s]?\d\s+){3}\d{11}[-\s]?\d)(?!\d)/;
    const RAW = /(?:^|[^\d])(\d{47,48})(?!\d)/;
    const sent = new Set();
    const look = (t, how) => {
      if (typeof t !== 'string' || t.length < 44) return false;
      if (t.length > 300000) t = t.slice(0, 300000);
      let m, kind = '', code = '';
      if (t.indexOf('000201') >= 0 && GUI.test(t) && (code = pixIn(t))) kind = 'pix';
      else if ((m = BOL.exec(t)) || (m = ARR.exec(t))) { kind = 'boleto'; code = m[1]; }
      else if ((m = RAW.exec(t))) { kind = 'numero'; code = m[1]; }
      else return false;
      const id = how + code;
      if (sent.has(id)) return true;
      sent.add(id);
      if (sent.size <= 8) post({ type: 'pay', kind, code: code.slice(0, 1000), how });
      return true;
    };
    payLook = look;
    // Você copiou (Ctrl+C ou o botão "copiar código" da página).
    document.addEventListener('copy', () => {
      let t = '';
      try {
        const a = document.activeElement;
        if (a && (a.tagName === 'TEXTAREA' || a.tagName === 'INPUT') && typeof a.selectionStart === 'number') t = a.value.slice(a.selectionStart, a.selectionEnd);
      } catch (e) {}
      try { if (!t) t = String(getSelection()); } catch (e) {}
      look(t, 'copy');
    }, true);
    // A página mostra o código: campos (onde o copia e cola costuma ficar) e, em página de pagamento, o texto.
    // Texto da página sem scripts, estilos e desenhos (o textContent traria o código de todos eles junto).
    const NOTXT = { SCRIPT: 1, STYLE: 1, NOSCRIPT: 1, TEMPLATE: 1, SVG: 1, svg: 1 };
    const payText = (root) => {
      const w = document.createTreeWalker(root, NodeFilter.SHOW_ELEMENT | NodeFilter.SHOW_TEXT, {
        acceptNode: (n) => n.nodeType === 1 ? (NOTXT[n.nodeName] ? NodeFilter.FILTER_REJECT : NodeFilter.FILTER_SKIP) : NodeFilter.FILTER_ACCEPT,
      });
      let out = '', n;
      while ((n = w.nextNode())) {
        out += n.nodeValue; // (sem separador, como o textContent: o código pode vir picado em vários trechos)
        if (out.length > 300000) break;
      }
      return out;
    };
    // Sem "pixel", "pixabay" e "pixiv"; "order" e "pagar" só no começo de palavra ("border", "recorder", "apagar" não).
    // (Fronteira dos dois lados, como \b, perderia "pedidos", "orders", "qrcodepix" e "pagamentoPix".)
    const PAYING = /pix(?!el|abay|iv)|boleto|pagamento|(?<![a-z])pagar|payment|checkout|pedido|(?<![a-z])order|fatura|cobran|invoice|billing/i;
    const paying = () => PAYING.test(location.href + ' ' + document.title);
    let scans = 0, timer = 0, lastText = '';
    const scan = () => {
      timer = 0;
      scans++;
      try {
        const els = document.querySelectorAll('input,textarea');
        for (let i = 0; i < els.length && i < 300; i++) {
          const el = els[i];
          if (el.type === 'hidden') continue; // campo que você não vê não conta (um site poderia pôr ali um código de fachada)
          const v = el.value;
          if (!v || v.length < 44) continue;
          if (!el.getClientRects().length) continue; // escondido (display: none)
          if (look(v, 'page')) return;
        }
        if (paying() && document.body) {
          // Clique que não mudou o texto da página (o mais comum): os códigos dela já foram procurados.
          const t = payText(document.body);
          if (t === lastText) return;
          lastText = t.length <= 50000 ? t : ''; // (página enorme: não guarda uma cópia; procura de novo)
          look(t, 'page');
        }
      } catch (e) {}
    };
    // Na folga do navegador: a olhada nunca disputa um quadro com a rolagem ou com a animação do próprio clique.
    const run = () => (window.requestIdleCallback ? requestIdleCallback(scan, { timeout: 1000 }) : scan());
    const soon = (ms) => { if (!timer && scans < 12) timer = setTimeout(run, ms); };
    if (/^https?:$/.test(location.protocol)) {
      addEventListener('load', () => soon(1500), { once: true });
      addEventListener('click', (e) => { if (e.isTrusted) soon(1500); }, true);
    }
  })();

  // 0a. "Captcha" falso que manda colar um comando (o golpe ClickFix): a página diz "aperte Win+R e Ctrl+V para
  //     provar que é humano" e, no clique, já colocou um comando do Windows na sua área de transferência. Colado,
  //     ele baixa e instala o vírus. Aqui, texto com cara de comando (PowerShell, mshta, cmd /c...) não entra na
  //     área de transferência pela página: o Akauan avisa e deixa você copiar mesmo assim, se for de propósito.
  // (Os mesmos ganchos também avisam a conferência de Pix e boleto quando um botão "copiar" usa a área de
  //  transferência sem passar pelo Ctrl+C: por isso rodam se qualquer um dos dois estiver ligado.)
  const frameDoc = (() => { const d = window.HTMLIFrameElement && Object.getOwnPropertyDescriptor(HTMLIFrameElement.prototype, 'contentDocument'); return d && d.get; })();
  if (CFG.clipGuard || CFG.payCheck) (() => {
    // As funções do próprio navegador ficam guardadas antes de o site rodar: uma página de golpe que troque
    // RegExp.prototype.test, String.prototype.replace ou Blob.prototype.text não desliga a proteção.
    const rApply = Reflect.apply, rxTest = RegExp.prototype.test, rxExec = RegExp.prototype.exec, sCode = String.prototype.charCodeAt,
      sSlice = String.prototype.slice, sLower = String.prototype.toLowerCase, aFrom = Array.from, Str = String,
      Prom = Promise, pThen = Promise.prototype.then, pResolve = Promise.resolve, pReject = Promise.reject, Arr = Array,
      blobText = window.Blob && Blob.prototype.text, sHas = WeakSet.prototype.has, sAdd = WeakSet.prototype.add,
      descOf = Object.getOwnPropertyDescriptor, assign = Object.assign, ITER = Symbol.iterator;
    // Cada valor da página é lido uma vez só, e o motor recebe o que foi conferido: um objeto que responde "oi" à
    // conferência e o comando ao motor não engana. E o que está selecionado sai das funções originais, não das da página.
    const getter = (C, k) => { const d = C && descOf(C.prototype, k); return (d && d.get) || null; };
    const read = (g, o) => { try { return g && o ? rApply(g, o, []) : undefined; } catch (e) { return undefined; } };
    const RX = /(\b(powershell|pwsh|mshta|rundll32|regsvr32|certutil|bitsadmin|wscript|cscript|msiexec|conhost|osascript)\b|\bforfiles(\.exe)?\s+\/|\bpcalua(\.exe)?\s+-a\b|\bcmd(\.exe)?\s*\/[ckr]\b|%comspec%|\bwt(\.exe)?\s+(new-tab\b|nt\s|-[pdw]\s|cmd\b|powershell\b|pwsh\b)|^\s*\\\\[\w.$-]+\\|start-process|invoke-(webrequest|expression|restmethod)|\biex\s*[(\s$]|\b(iwr|irm)\s+\S|frombase64string|\s-e(nc|ncodedcommand)?\s+[a-z0-9+\/=]{20}|\b(curl|wget)\b[^|\n]*\|\s*(sh|bash|iex|zsh)\b|\bbash\s+-c\b|\/bin\/(ba)?sh\b)/i;
    const TEXTFMT = /^text(\/plain)?$/i;
    for (const x of [RX, TEXTFMT]) defProp(x, 'exec', { value: rxExec }); // o "test" chama o "exec", que a página pode trocar
    const risky = (t) => {
      if (!CFG.clipGuard || typeof t !== 'string' || t.length < 6) return false;
      // Sem os sinais que só disfarçam o comando ("pow^ershell") e com um espaço só. Letra a letra: o "replace" passa por
      // funções que a página alcança.
      let n = '', gap = false;
      for (let i = 0; i < t.length && i < 20000; i++) {
        const c = rApply(sCode, t, [i]);
        if (c === 94 || c === 96 || c === 34 || c === 39) continue; // ^ ` " '
        if (c <= 32 || c === 160 || (c >= 0x2000 && c <= 0x200a) || c === 0x2028 || c === 0x2029 || c === 0x202f || c === 0x205f || c === 0x3000 || c === 0xfeff) { gap = true; continue; }
        if (gap) { n += ' '; gap = false; }
        n += t[i];
      }
      return rApply(rxTest, RX, [n]);
    };
    let warned = 0;
    const warn = (t) => { P.clipBlocked = (P.clipBlocked || 0) + 1; if (++warned <= 5) post({ type: 'clip', text: rApply(sSlice, Str(t), [0, 8000]) }); };
    // Vale para esta página e para quadros em branco que ela crie (about:blank), onde o motor não põe o agente:
    // o golpe poderia copiar o comando por um quadro desses.
    const CLIP = window.Clipboard && Clipboard.prototype.writeText;
    const seen = new WeakSet();
    const first = (o) => { if (rApply(sHas, seen, [o])) return false; rApply(sAdd, seen, [o]); return true; };
    const guardWin = (w) => {
      let wipe = CLIP;
      try {
        const C = w.Clipboard && w.Clipboard.prototype;
        if (C && first(C)) {
          const wt = C.writeText, wr = C.write;
          if (wt) wipe = wt;
          if (wt) C.writeText = function (t) {
            const s = Str(t);
            if (risky(s)) { warn(s); return rApply(pResolve, Prom, []); }
            if (payLook) payLook(s, 'copy');
            return rApply(wt, this, arguments.length ? [s] : []);
          };
          const typesOf = getter(w.ClipboardItem, 'types'), typeOf = w.ClipboardItem && w.ClipboardItem.prototype.getType;
          if (wr && typesOf && typeOf && blobText) C.write = function (items) {
            const self = this;
            let list;
            try { list = rApply(aFrom, Arr, [items]); } catch (e) { return rApply(pReject, Prom, [e]); }
            const n = list.length;
            // A lista vai ao motor com um percurso próprio: o de todas as listas a página pode ter trocado.
            defProp(list, ITER, { value: () => { let i = 0; return { next: () => (i < n ? { value: list[i++], done: false } : { value: undefined, done: true }) }; } });
            const text = (it) => { const l = read(typesOf, it); if (l) for (let i = 0; i < l.length; i++) if (l[i] === 'text/plain') return true; return false; };
            const step = (i) => {
              while (i < n && !text(list[i])) i++;
              if (i >= n) return rApply(wr, self, [list]);
              return rApply(pThen, rApply(typeOf, list[i], ['text/plain']), [(b) => rApply(pThen, rApply(blobText, b, []), [(t) => {
                if (risky(t)) { warn(t); return undefined; }
                if (payLook) payLook(t, 'copy');
                return step(i + 1);
              }])]);
            };
            try { return step(0); } catch (e) { return rApply(pReject, Prom, [e]); }
          };
        }
        const D = w.DataTransfer && w.DataTransfer.prototype;
        const plainOk = (f, v) => {
          if (!rApply(rxTest, TEXTFMT, [f])) return true;
          if (risky(v)) { warn(v); return false; }
          if (payLook) payLook(v, 'copy');
          return true;
        };
        if (D && D.setData && first(D)) {
          const sd = D.setData;
          D.setData = function (fmt, val) {
            if (arguments.length < 2) return rApply(sd, this, arguments);
            const f = Str(fmt), v = Str(val);
            return plainOk(f, v) ? rApply(sd, this, [f, v]) : undefined;
          };
        }
        const IL = w.DataTransferItemList && w.DataTransferItemList.prototype;
        if (IL && IL.add && first(IL)) {
          const add = IL.add;
          IL.add = function (data, type) {
            if (arguments.length < 2) return rApply(add, this, arguments); // (um arquivo)
            const v = Str(data), f = Str(type);
            return plainOk(f, v) ? rApply(add, this, [v, f]) : null;
          };
        }
        const DP = w.Document && w.Document.prototype;
        if (DP && DP.execCommand && first(DP)) {
          const ec = DP.execCommand, active = getter(w.Document, 'activeElement'), inShadow = getter(w.ShadowRoot, 'activeElement'), shadow = getter(w.Element, 'shadowRoot');
          const sel = DP.getSelection, selText = w.Selection && w.Selection.prototype.toString;
          const boxes = [w.HTMLTextAreaElement, w.HTMLInputElement].map((B) => [getter(B, 'value'), getter(B, 'selectionStart'), getter(B, 'selectionEnd')]);
          // O que o "copiar" vai levar: o texto marcado na caixa em foco ou na página.
          const bad = (doc) => {
            let a = read(active, doc);
            for (let i = 0, x; i < 20 && (x = read(inShadow, read(shadow, a))); i++) a = x;
            for (let i = 0; i < 2; i++) {
              const v = read(boxes[i][0], a), from = read(boxes[i][1], a), to = read(boxes[i][2], a);
              const t = typeof v !== 'string' ? '' : typeof from === 'number' ? rApply(sSlice, v, [from, to]) : v;
              if (risky(t)) return t;
            }
            let t = '';
            try { t = Str(rApply(selText, rApply(sel, doc, []), [])); } catch (e) {}
            return risky(t) ? t : '';
          };
          DP.execCommand = function (cmd, ui, val) {
            if (!arguments.length) return rApply(ec, this, arguments);
            const c = Str(cmd), k = rApply(sLower, c, []), copy = k === 'copy' || k === 'cut';
            let t = copy ? bad(this) : '';
            if (t) { warn(t); return false; }
            const ok = rApply(ec, this, arguments.length > 2 ? [c, ui, val] : [c, ui]);
            // A página pode trocar a seleção no meio do próprio "copiar": aí o comando sai da área de transferência.
            if (copy && ok && (t = bad(this))) { warn(t); try { rApply(wipe, w.navigator.clipboard, ['']); } catch (e) {} return false; }
            return ok;
          };
        }
      } catch (e) {}
      try { guardWays(w); } catch (e) {}
    };
    // Os caminhos de uma janela para outra em branco: quadro, janela aberta por ela, e o quadro pego pelo número
    // ("window[0]"), que não passa por função nenhuma. Para copiar, porém, o quadro precisa receber o foco, e a janela de
    // cima é avisada na mesma hora ("blur"): aí os quadros dela são protegidos. Vale para janelas dentro de janelas.
    const guardWays = (w) => {
      const key = w.HTMLIFrameElement && w.HTMLIFrameElement.prototype;
      if (!key || !first(key)) return;
      for (const prop of ['contentWindow', 'contentDocument']) {
        const d = descOf(key, prop);
        if (!d || !d.get || !d.configurable) continue;
        const get = d.get;
        defProp(key, prop, assign({}, d, {
          get() {
            const v = rApply(get, this, []);
            try {
              const x = prop === 'contentWindow' ? v : v && v.defaultView;
              if (x && x.Clipboard) guardWin(x); // só passa daqui se for do mesmo site (senão a leitura dá erro)
            } catch (e) {}
            return v;
          },
        }));
      }
      // Janela em branco aberta pela página: é do mesmo site, e o golpe poderia copiar o comando por ela. (document.open
      // com três partes é o window.open com outro nome.)
      for (const [o, k] of [[w, 'open'], [w.Document.prototype, 'open']]) try {
        const d = descOf(o, k), f = d && d.value;
        if (typeof f !== 'function' || !d.configurable) continue;
        defProp(o, k, assign({}, d, { value: { open() {
          const x = rApply(f, this, arguments);
          try { if (x && x !== w && x.Clipboard) guardWin(x); } catch (e) {} // (de outro site: a leitura dá erro, e o agente está lá)
          return x;
        } }.open }));
      } catch (e) {}
      const kids = (x) => { for (let i = 0; i < x.length && i < 200; i++) try { if (x[i].Clipboard) { guardWin(x[i]); kids(x[i]); } } catch (e) {} };
      w.addEventListener('blur', (e) => { if (e.target === w) kids(w); }, true); // (só o da janela; o dos campos também passa por aqui)
    };
    guardWin(window);
  })();

  // 0b. Janela anônima: o Akauan fica sabendo se o seu clique foi num link (e para onde ele leva). Assim distingue
  //     "abrir este link em outra aba" da propaganda que abre por trás em qualquer clique (pop-under).
  if (CFG.private) {
    const told = (link) => {
      let href = '';
      try { href = link ? String(link.href) : ''; } catch (e) {}
      post({ type: 'click', link: !!link, href: href.slice(0, 2000) });
    };
    const linkOf = (el) => { try { return el && el.closest ? el.closest('a[href],area[href]') : null; } catch (e) { return null; } };
    addEventListener('pointerdown', (e) => { if (e.isTrusted) told(linkOf(e.target)); }, true);
    addEventListener('keydown', (e) => { if (e.isTrusted && e.key === 'Enter') told(linkOf(document.activeElement)); }, true);
  }

  // 0c. Janela anônima: página de "seu computador está infectado". Ela abre alertas sem parar (para você não
  //     conseguir sair) e prende o teclado na tela cheia. Depois de 2 alertas em 10 s, os seguintes não aparecem; e o
  //     site não pode prender o teclado (o Esc sempre tira da tela cheia).
  if (CFG.private && isTop) {
    const times = [];
    let quiet = false;
    const guard = (name, fallback) => {
      const orig = window[name];
      if (typeof orig !== 'function') return;
      window[name] = function () {
        const now = Date.now();
        while (times.length && now - times[0] > 10000) times.shift();
        if (!quiet && times.length >= 2) { quiet = true; post({ type: 'dialogs' }); }
        if (quiet) { P.dialogsBlocked = (P.dialogsBlocked || 0) + 1; return fallback; }
        times.push(now);
        return orig.apply(this, arguments);
      };
    };
    guard('alert', undefined);
    guard('confirm', false);
    guard('prompt', null);
    try {
      if (window.Keyboard && Keyboard.prototype.lock)
        Keyboard.prototype.lock = function () { return Promise.reject(new DOMException('O Akauan não deixa sites prenderem o teclado na janela anônima.', 'NotAllowedError')); };
    } catch (e) {}
  }

  // Executa assim que <html> existir (o script roda antes do documento ser montado).
  const whenRoot = (cb) => {
    if (document.documentElement) { cb(); return; }
    const mo = new MutationObserver(() => {
      if (document.documentElement) { mo.disconnect(); cb(); }
    });
    mo.observe(document, { childList: true });
  };

  const makeStyle = (id) => {
    const s = document.createElement('style');
    s.id = id;
    whenRoot(() => { (document.head || document.documentElement).appendChild(s); });
    return s;
  };

  // ---------------------------------------------------------------------------
  // 1. Bloqueio de AV1: o site passa a escolher VP9/H.264, decodificados pela GPU.
  // ---------------------------------------------------------------------------
  if (CFG.blockAv1) {
    const isAv1 = (t) => typeof t === 'string' && /av01|\bav1\b/i.test(t);
    const patchStatic = (C) => {
      try {
        if (C && typeof C.isTypeSupported === 'function') {
          const orig = C.isTypeSupported.bind(C);
          C.isTypeSupported = (t) => (isAv1(t) ? false : orig(t));
        }
      } catch (e) {}
    };
    patchStatic(window.MediaSource);
    patchStatic(window.ManagedMediaSource);
    try {
      const proto = HTMLMediaElement.prototype;
      const orig = proto.canPlayType;
      proto.canPlayType = function (t) { return isAv1(t) ? '' : orig.call(this, t); };
    } catch (e) {}
    try {
      const mc = navigator.mediaCapabilities;
      if (mc && typeof mc.decodingInfo === 'function') {
        const orig = mc.decodingInfo.bind(mc);
        mc.decodingInfo = (c) => {
          const t = c && c.video && c.video.contentType;
          if (isAv1(t)) return Promise.resolve({ supported: false, smooth: false, powerEfficient: false });
          return orig(c);
        };
      }
    } catch (e) {}
  }

  // ---------------------------------------------------------------------------
  // 2. Vídeos que começam sozinhos: pausa tudo que não veio de um gesto seu.
  // ---------------------------------------------------------------------------
  if (CFG.blockAutoplay && !hostIn(topHost, CFG.autoplayAllow)) {
    let lastGesture = -1e9;
    let lastX = -1, lastY = -1; // onde foi o último clique (conferido só quando um vídeo tenta tocar)
    const allowed = new WeakSet();
    const onGesture = (e) => {
      if (!e.isTrusted) return;
      lastGesture = performance.now();
      if (e.type === 'pointerdown' && typeof e.clientX === 'number') { lastX = e.clientX; lastY = e.clientY; }
    };
    ['pointerdown', 'keydown', 'touchstart'].forEach((t) => addEventListener(t, onGesture, true));
    document.addEventListener('play', (e) => {
      const v = e.target;
      if (!(v instanceof HTMLVideoElement)) return;
      if (v.srcObject) return; // câmera e chamadas de vídeo
      if (allowed.has(v)) return;
      if (performance.now() - lastGesture < 4000) { allowed.add(v); return; }
      // Você clicou em cima deste vídeo (ou do controle dele) antes: liberado. A posição do vídeo só é medida
      // aqui, quando ele tenta tocar, e não a cada clique na página (medir força o navegador a recalcular o layout).
      if (lastX >= 0) {
        const r = v.getBoundingClientRect();
        if (lastX >= r.left && lastX <= r.right && lastY >= r.top && lastY <= r.bottom) { allowed.add(v); return; }
      }
      v.pause();
    }, true);
  }

  // ---------------------------------------------------------------------------
  // 3. Controle de velocidade: S, D, R, Z, X.
  // ---------------------------------------------------------------------------
  // Compartimentos isolados (shadow DOM) anotados mais abaixo (só no documento principal). Declarados aqui
  // porque o controle de velocidade também procura vídeos neles, inclusive dentro de quadros.
  const shadows = [];
  let onShadow = null;
  const speed = { rate: typeof CFG.speed === 'number' ? CFG.speed : 1 };
  // Anúncio do YouTube sendo acelerado agora (seção 3b): o controle de velocidade não mexe nele.
  const yt = { boost: null };
  // Velocidade lida e trocada pelo caminho original do navegador: players como o do Prime Video
  // substituem "playbackRate" no próprio vídeo para travar a velocidade.
  const RATE = Object.getOwnPropertyDescriptor(HTMLMediaElement.prototype, 'playbackRate');
  const getRate = (v) => { try { return RATE.get.call(v); } catch (e) { return v.playbackRate; } };
  const putRate = (v, r) => { try { RATE.set.call(v, r); } catch (e) { try { v.playbackRate = r; } catch (e2) {} } };
  {
    let badge = null;
    let badgeTimer = 0;
    const show = (v, text) => {
      if (!badge) {
        badge = document.createElement('div');
        badge.style.cssText = 'position:fixed;z-index:2147483647;pointer-events:none;' +
          'background:rgba(0,0,0,.72);color:#fff;font:600 13px/1 system-ui,sans-serif;' +
          'padding:6px 9px;border-radius:6px;transition:opacity .2s;';
      }
      const host = document.fullscreenElement || document.documentElement;
      if (badge.parentNode !== host) host.appendChild(badge);
      const r = v.getBoundingClientRect();
      badge.style.left = Math.max(8, r.left + 10) + 'px';
      badge.style.top = Math.max(8, r.top + 10) + 'px';
      badge.textContent = text;
      badge.style.opacity = '1';
      clearTimeout(badgeTimer);
      badgeTimer = setTimeout(() => { badge.style.opacity = '0'; }, 900);
    };
    const pick = () => {
      const vs = Array.from(document.getElementsByTagName('video'));
      // Vídeos dentro de compartimentos isolados (shadow DOM), inclusive os fechados.
      try { for (const root of shadows) if (root.host && root.host.isConnected) vs.push.apply(vs, root.querySelectorAll('video')); } catch (e) {}
      if (!vs.length) return null;
      const playing = vs.find((v) => !v.paused && !v.ended && v.readyState > 2);
      if (playing) return playing;
      let best = null; let area = 0;
      for (const v of vs) {
        const r = v.getBoundingClientRect();
        if (r.width * r.height > area) { area = r.width * r.height; best = v; }
      }
      return best;
    };
    const typing = (e) => {
      const t = (e.composedPath && e.composedPath()[0]) || e.target;
      if (!t || t.nodeType !== 1) return false;
      if (t.isContentEditable) return true;
      const tag = t.tagName;
      // Barra de progresso, botões e caixas de marcar do player não são campos de texto.
      if (tag === 'INPUT') return !/^(range|button|checkbox|radio|submit|reset|image|color|file|hidden)$/i.test(t.type || '');
      return tag === 'TEXTAREA' || tag === 'SELECT';
    };
    const setRate = (v, r) => {
      r = Math.round(Math.min(16, Math.max(0.1, r)) * 10) / 10;
      speed.rate = r;
      fights = 0;
      try { show(v, r.toFixed(1).replace('.', ',') + '×'); } catch (e) {}
      lastOurs = Date.now();
      putRate(v, r);
      if (isTop) post({ type: 'speed', rate: r, nonce });
    };
    let fights = 0, fightStart = 0, lastOurs = 0;
    addEventListener('keydown', (e) => {
      if (e.ctrlKey || e.altKey || e.metaKey || !e.key || e.key.length !== 1) return;
      const k = e.key.toLowerCase();
      if ('sdrzx'.indexOf(k) < 0 || typing(e)) return;
      const v = pick();
      if (!v) return;
      // Logo depois de uma troca nossa, vale a nossa (o site pode ter acabado de desfazer).
      const cur = Date.now() - lastOurs < 3000 ? speed.rate : getRate(v);
      if (k === 's') setRate(v, cur - 0.1);
      else if (k === 'd') setRate(v, cur + 0.1);
      else if (k === 'r') setRate(v, 1);
      else if (k === 'z') { v.currentTime = Math.max(0, v.currentTime - 10); show(v, '−10 s'); }
      else if (k === 'x') { v.currentTime = v.currentTime + 10; show(v, '+10 s'); }
      e.preventDefault();
      e.stopImmediatePropagation();
    }, true);
    const apply = (e) => {
      const v = e.target;
      if (yt.boost && yt.boost.v === v) return;
      if (!(v instanceof HTMLVideoElement) || speed.rate === 1 || Math.abs(getRate(v) - speed.rate) <= 0.01) return;
      if (e.type === 'ratechange') {
        const now = Date.now();
        // Mudança feita por você no menu do próprio site: vale a sua escolha.
        if (now - lastOurs > 3000) { speed.rate = getRate(v); return; }
        // O site desfez a nossa troca na hora: reaplica, mas não briga para sempre (um anúncio, por
        // exemplo, pode exigir velocidade normal). Mais de 6 vezes em 5 s: desiste até a próxima tecla.
        if (now - fightStart > 5000) { fightStart = now; fights = 0; }
        if (++fights > 6) return;
      }
      lastOurs = Date.now();
      putRate(v, speed.rate);
    };
    document.addEventListener('play', apply, true);
    document.addEventListener('loadeddata', apply, true);
    document.addEventListener('ratechange', apply, true);
  }

  // ---------------------------------------------------------------------------
  // 3b. Anúncios do YouTube. Não vêm de um domínio de anúncios (as listas não os pegam): a ordem de
  // mostrar o anúncio chega junto com os dados do vídeo. Três camadas:
  //   1) tira os anúncios desses dados antes de o player lê-los;
  //   2) esconde os anúncios da página (lista de vídeos, coluna lateral, banner do topo);
  //   3) se um anúncio começar mesmo assim, aperta "Pular" ou o acelera ao máximo, sem som.
  // Vale também no player embutido em outros sites. Desliga com o bloqueio do site.
  // ---------------------------------------------------------------------------
  if (CFG.ytAds && /(^|\.)(youtube\.com|youtube-nocookie\.com)$/.test(location.hostname) && !hostIn(topHost, CFG.blockOff)) {
    const st = { pruned: 0, ads: 0, skipped: 0, popups: 0, toasts: 0, toastAt: '', scans: 0, errors: 0 };
    P.yt = st;
    const has = Object.prototype.hasOwnProperty;
    const apply = Reflect.apply;
    const AD_KEYS = ['adPlacements', 'playerAds', 'adSlots'];
    const MSG_KEYS = ['enforcementMessageViewModel', 'bkaEnforcementMessageViewModel'];

    // --- Camada 1: dados do vídeo ------------------------------------------------
    const strip = (o) => {
      if (!o || typeof o !== 'object') return false;
      let hit = false;
      for (const k of AD_KEYS) if (has.call(o, k)) { delete o[k]; hit = true; }
      // Aviso "bloqueadores de anúncios violam os Termos": chega nos mesmos dados.
      const aux = o.auxiliaryUi && o.auxiliaryUi.messageRenderers;
      if (aux && typeof aux === 'object') for (const k of MSG_KEYS) if (has.call(aux, k)) { delete aux[k]; hit = true; }
      return hit;
    };
    const isAdReel = (e) => {
      try { return !!e.command.reelWatchEndpoint.adClientParams.isAd; } catch (x) { return false; }
    };
    const cleanOne = (o) => {
      let hit = strip(o);
      if (o.playerResponse) hit = strip(o.playerResponse) || hit;
      // Shorts: o anúncio é um "vídeo" a mais na sequência.
      if (Array.isArray(o.entries) && o.entries.length && o.entries.length < 500) {
        const keep = o.entries.filter((e) => !isAdReel(e));
        if (keep.length !== o.entries.length) { o.entries = keep; hit = true; }
      }
      return hit;
    };
    // Custa poucas verificações por resposta; o YouTube lê muitos dados, e quase todos passam direto.
    const clean = (o) => {
      try {
        if (!o || typeof o !== 'object') return o;
        let hit = false;
        if (Array.isArray(o)) { if (o.length <= 8) for (const x of o) if (x && typeof x === 'object' && !Array.isArray(x)) hit = cleanOne(x) || hit; }
        else hit = cleanOne(o);
        if (hit) st.pruned++;
      } catch (e) { st.errors++; }
      return o;
    };
    // Troca uma função por um Proxy: para a página continua parecendo a original.
    const wrap = (owner, name, handler) => {
      try {
        const orig = owner[name];
        if (typeof orig !== 'function') return;
        owner[name] = new Proxy(orig, { apply: handler });
      } catch (e) {}
    };
    wrap(JSON, 'parse', (t, self, args) => clean(apply(t, self, args)));
    // Respostas do player lidas pelo fetch. No texto bruto, só renomeia as chaves (sem interpretar nada).
    const API = /\/youtubei\/v1\/(?:player|get_watch|reel\/)/;
    const RENAME = /"(adPlacements|playerAds|adSlots)"(\s*):/g;
    const rename = (s) => {
      if (typeof s !== 'string' || s.indexOf('"ad') < 0 && s.indexOf('"playerAds"') < 0) return s;
      const out = s.replace(RENAME, '"pluma_$1"$2:');
      if (out !== s) st.pruned++;
      return out;
    };
    if (window.Response) {
      const urlOf = (r) => { try { return r.url || ''; } catch (e) { return ''; } };
      const R = Response.prototype;
      wrap(R, 'json', (t, self, args) => {
        const p = apply(t, self, args);
        return API.test(urlOf(self)) ? p.then(clean) : p;
      });
      wrap(R, 'text', (t, self, args) => {
        const p = apply(t, self, args);
        return API.test(urlOf(self)) ? p.then(rename) : p;
      });
    }
    // Dados que já vêm dentro da página ("var ytInitialPlayerResponse = {...}").
    const trap = (name) => {
      try {
        const d = Object.getOwnPropertyDescriptor(window, name);
        if (d && !d.configurable) return;
        let val = d && 'value' in d ? clean(d.value) : undefined;
        Object.defineProperty(window, name, {
          configurable: true, enumerable: true,
          get: () => val,
          set: (v) => { val = clean(v); },
        });
      } catch (e) {}
    };
    trap('ytInitialPlayerResponse');
    trap('playerResponse');

    // --- Camada 2: anúncios da página ---------------------------------------------
    const ytStyle = makeStyle('pluma-youtube');
    ytStyle.textContent = [
      // lista de vídeos, busca, coluna lateral, Shorts
      'ytd-ad-slot-renderer', 'ytd-rich-item-renderer:has(> #content > ytd-ad-slot-renderer)',
      'ytd-in-feed-ad-layout-renderer', 'ytd-promoted-sparkles-web-renderer', 'ytd-promoted-sparkles-text-search-renderer',
      'ytd-promoted-video-renderer', 'ytd-compact-promoted-video-renderer', 'ytd-display-ad-renderer',
      'ytd-search-pyv-renderer', 'ytd-reel-video-renderer:has(ytd-ad-slot-renderer)',
      'ytd-brand-video-singleton-renderer', 'ytd-brand-video-shelf-renderer',
      // topo da página inicial e faixas
      '#masthead-ad', 'ytd-video-masthead-ad-v3-renderer', 'ytd-primetime-promo-renderer',
      'ytd-banner-promo-renderer', 'ytd-statement-banner-renderer',
      'ytd-rich-section-renderer:has(ytd-statement-banner-renderer)',
      // ao lado do vídeo
      '#player-ads', 'ytd-engagement-panel-section-list-renderer[target-id="engagement-panel-ads"]',
      'ytd-action-companion-ad-renderer', 'ytd-player-legacy-desktop-watch-ads-renderer', 'ytd-merch-shelf-renderer',
      // faixa por cima do vídeo
      '.ytp-ad-overlay-container', '.ytp-ad-image-overlay', '.ytp-ad-text-overlay',
      // celular (m.youtube.com)
      'ad-slot-renderer', 'ytm-promoted-sparkles-web-renderer', 'ytm-companion-ad-renderer', 'ytm-promoted-video-renderer',
      // aviso "bloqueadores violam os Termos"
      'ytd-enforcement-message-view-model', 'tp-yt-paper-dialog:has(ytd-enforcement-message-view-model)',
      // "Enfrentando interrupções?" (marcado mais abaixo, pelo texto)
      '[data-pluma-aviso]',
    ].join(',') + '{display:none!important}';

    // --- Camada 3: anúncio que começou mesmo assim --------------------------------
    const SKIP = '.ytp-skip-ad-button,.ytp-ad-skip-button,.ytp-ad-skip-button-modern,.ytp-ad-skip-button-slot button,button[id^="skip-button"]';
    const MAX = 16; // o máximo que o motor aceita
    const contentRate = new WeakMap();
    const isAd = (p) => p.classList.contains('ad-showing') || p.classList.contains('ad-interrupting');
    // O vídeo que está tocando dentro do player (o anúncio pode usar um segundo <video>).
    const videoOf = (p) => {
      const vs = p.getElementsByTagName('video');
      for (let i = 0; i < vs.length; i++) if (!vs[i].paused) return vs[i];
      return vs[0] || null;
    };
    const skip = (p) => {
      const b = p.querySelector(SKIP), cur = yt.boost;
      // Aperta uma vez por segundo, no máximo (se o clique não pegou, tenta de novo); conta uma vez por anúncio.
      if (b && b.offsetParent !== null && cur && Date.now() - (cur.clickedAt || 0) > 1000) {
        try { b.click(); } catch (e) {}
        if (!cur.clickedAt) st.skipped++;
        cur.clickedAt = Date.now();
      }
      const close = p.querySelector('.ytp-ad-overlay-close-button');
      if (close) try { close.click(); } catch (e) {}
    };
    const check = (p) => {
      const v = videoOf(p);
      if (!v) return;
      const b = yt.boost;
      if (isAd(p)) {
        if (!b || b.v !== v) {
          const same = b && b.p === p; // anúncio seguido de outro no mesmo player: guarda o estado de antes do primeiro
          yt.boost = { v, p, muted: same ? b.muted : v.muted, rate: same ? b.rate : contentRate.get(v) || 1, fights: 0 };
          st.ads++;
        }
        try { v.muted = true; } catch (e) {}
        if (getRate(v) < MAX) putRate(v, MAX);
        skip(p);
      } else if (b && b.p === p) {
        yt.boost = null;
        try { b.v.muted = b.muted; } catch (e) {}
        // Volta à velocidade de antes do anúncio (a sua, se usou S/D, ou a do menu do YouTube).
        putRate(b.v, speed.rate !== 1 ? speed.rate : b.rate);
      }
    };
    const watched = new WeakSet();
    const attach = (v) => {
      const p = v && v.closest && v.closest('.html5-video-player');
      if (!p || watched.has(p)) return;
      watched.add(p);
      // Só a classe do player: "ad-showing" entra e sai com o anúncio.
      new MutationObserver(() => check(p)).observe(p, { attributes: true, attributeFilter: ['class'] });
      check(p);
    };
    document.addEventListener('loadstart', (e) => { if (e.target instanceof HTMLVideoElement) attach(e.target); }, true);
    document.addEventListener('playing', (e) => {
      const v = e.target;
      if (!(v instanceof HTMLVideoElement)) return;
      attach(v);
      if (yt.boost && yt.boost.v === v) check(yt.boost.p);
    }, true);
    document.addEventListener('ratechange', (e) => {
      const v = e.target;
      if (!(v instanceof HTMLVideoElement)) return;
      const b = yt.boost;
      if (!b || b.v !== v) {
        const p = v.closest && v.closest('.html5-video-player');
        if (!p || !isAd(p)) contentRate.set(v, getRate(v));
        return;
      }
      // O player voltou o anúncio para 1×: acelera de novo (sem brigar para sempre).
      if (getRate(v) < MAX && ++b.fights <= 20) putRate(v, MAX);
    }, true);
    // O botão "Pular" aparece alguns segundos depois do começo.
    document.addEventListener('timeupdate', (e) => {
      const b = yt.boost;
      if (b && b.v === e.target) { if (isAd(b.p)) skip(b.p); else check(b.p); }
    }, true);
    // Aviso "Enfrentando interrupções?" (o YouTube segura o vídeo alguns segundos e culpa o bloqueador).
    // O atraso é do YouTube; o aviso some. Não depende de onde o YouTube o coloca: nos primeiros segundos
    // de cada vídeo (quando ele aparece), procura o texto na página, a cada 0,8 s, e esconde o quadro
    // flutuante que o contém. Fora dessa janela, nada roda. O mesmo quadro é reaproveitado para outros
    // avisos ("Salvo em Assistir mais tarde"): quando o texto muda, ele volta a aparecer.
    if (isTop) {
      const NAG_TOAST = /(interrup|interruz|unterbrech)[^?]{0,20}\?/i;
      const XP = ".//text()[contains(., 'nterrup') or contains(., 'NTERRUP') or contains(., 'nterruz') or contains(., 'nterbrech')]";
      const MARK = 'data-pluma-aviso';
      const where = (el) => {
        const out = [];
        for (let e = el, i = 0; e && e.nodeType === 1 && i < 4; e = e.parentElement, i++)
          out.unshift(e.localName + (e.id ? '#' + e.id : ''));
        return out.join(' > ');
      };
      const floating = (t) => {
        for (let e = t.parentElement, i = 0; e && e !== document.body && e !== document.documentElement && i < 25; e = e.parentElement, i++) {
          if (getComputedStyle(e).position === 'fixed') return e;
        }
        return null;
      };
      const unmarkWhenChanged = (el) => {
        const mo = new MutationObserver(() => {
          if (NAG_TOAST.test((el.textContent || '').slice(0, 300))) return;
          el.removeAttribute(MARK);
          mo.disconnect();
        });
        mo.observe(el, { childList: true, subtree: true, characterData: true });
      };
      const searchIn = (root) => {
        let snap;
        try { snap = document.evaluate(XP, root, null, XPathResult.ORDERED_NODE_SNAPSHOT_TYPE, null); } catch (e) { return; }
        for (let i = 0; i < snap.snapshotLength; i++) {
          const t = snap.snapshotItem(i);
          if (!NAG_TOAST.test(t.nodeValue || '')) continue;
          const box = floating(t);
          if (!box || box.hasAttribute(MARK)) continue;
          const txt = (box.textContent || '').trim();
          if (txt.length > 300) continue; // não é um aviso (miniplayer, menu...)
          box.setAttribute(MARK, '');
          st.toasts++;
          st.toastAt = where(box);
          unmarkWhenChanged(box);
        }
      };
      // Os avisos flutuantes ficam fora do conteúdo (lista de vídeos, comentários, player), que é a maior
      // parte da página: só as outras áreas são lidas (alguns centésimos de milissegundo por procura).
      const BIG = (e) => e.id === 'content' || e.localName === 'ytd-page-manager' || e.localName === 'ytd-watch-flexy' ||
        e.localName === 'script' || e.localName === 'style';
      const scanNag = () => {
        st.scans++;
        const body = document.body;
        if (!body) return;
        const app = document.querySelector('ytd-app');
        if (!app) { searchIn(body); return; } // outra versão do site: lê tudo
        for (const e of body.children) if (e !== app && !BIG(e)) searchIn(e);
        for (const e of app.children) if (!BIG(e)) searchIn(e);
        try { for (const r of shadows) if (r.host && r.host.isConnected && !r.host.closest('ytd-page-manager')) searchIn(r); } catch (e) {}
      };
      let until = 0, timer = 0;
      const tick = () => {
        timer = 0;
        try { scanNag(); } catch (e) { st.errors++; }
        if (Date.now() < until) timer = setTimeout(tick, 800);
      };
      const arm = () => {
        until = Date.now() + 20000;
        if (!timer) timer = setTimeout(tick, 300);
      };
      // Só o player principal: a prévia que toca ao passar o mouse nas miniaturas não traz esse aviso.
      document.addEventListener('loadstart', (e) => {
        const t = e.target;
        if (/^\/(watch|shorts\/|live\/)/.test(location.pathname) || (t && t.closest && t.closest('#movie_player'))) arm();
      }, true);
      document.addEventListener('yt-navigate-finish', arm);
      document.addEventListener('DOMContentLoaded', arm);
    }

    // O aviso contra bloqueadores pausa o vídeo: tira o aviso e o vídeo continua.
    if (isTop) {
      document.addEventListener('pause', (e) => {
        const v = e.target;
        if (!(v instanceof HTMLVideoElement)) return;
        setTimeout(() => {
          const m = document.querySelector('ytd-enforcement-message-view-model');
          if (!m || st.popups >= 5) return;
          st.popups++;
          const dlg = m.closest('tp-yt-paper-dialog');
          try { (dlg || m).remove(); } catch (x) {}
          for (const bd of document.querySelectorAll('tp-yt-iron-overlay-backdrop')) try { bd.remove(); } catch (x) {}
          try { const r = v.play(); if (r && r.catch) r.catch(() => {}); } catch (x) {}
        }, 300);
      }, true);
    }
  }

  // ---------------------------------------------------------------------------
  // 3c. Cartões (roda também nos quadros internos, onde ficam os campos dos intermediadores de pagamento). O motor não preenche cartões (no WebView2 isso vem desligado). Quando você clica num campo de
  // cartão, este quadro avisa o Akauan, que oferece o preenchimento numa barra dele (fora da página) e pede o
  // Windows Hello. Os dados só voltam para o quadro que avisou, com uma senha de uso único criada aqui (outro
  // documento que ocupe o mesmo lugar não a conhece), e só entram em campos visíveis. Também nota um cartão
  // novo digitado (número válido) para o Akauan oferecer guardar quando a compra for enviada.
  // Custo: um ouvinte de foco e uma procura rápida por campos marcados como cartão ao carregar.
  // ---------------------------------------------------------------------------
  if (CFG.cards && WV && location.protocol === 'https:' && window.isSecureContext) {
    // Funções do navegador guardadas antes de o site rodar: o site não consegue trocá-las para enganar o Akauan.
    const N = {
      rect: Element.prototype.getBoundingClientRect,
      style: window.getComputedStyle,
      inSet: Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set,
      inGet: Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').get,
      selSet: Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set,
      dispatch: EventTarget.prototype.dispatchEvent,
      qsa: Document.prototype.querySelectorAll,
      focus: HTMLElement.prototype.focus,
    };
    const ctok = (() => { const a = new Uint32Array(4); crypto.getRandomValues(a); return Array.from(a, (x) => x.toString(36)).join(''); })();
    const AC = { 'cc-number': 'number', 'cc-name': 'name', 'cc-given-name': 'given', 'cc-family-name': 'family',
      'cc-exp': 'exp', 'cc-exp-month': 'month', 'cc-exp-year': 'year', 'cc-csc': 'csc' };
    // Pelo nome, id, dica e rótulo do campo (português e inglês). A ordem importa: "mês da validade" é mês, não validade.
    const RX = [
      ['csc', /cvv|cvc|\bcsc\b|c[oó]d(igo)?[\s_.-]*(de[\s_.-]*)?seg|security[\s_.-]*code|card[\s_.-]*code|verification[\s_.-]*(code|value)/i],
      ['month', /(exp|valid|venc)\w*[\s_.\-[\]]*(m[eê]s|month|mm)\b|^\s*(m[eê]s|month|mm)\s*$/i],
      ['year', /(exp|valid|venc)\w*[\s_.\-[\]]*(ano|year|yy|aa|yyyy|aaaa)\b|^\s*(ano|year|yy|yyyy|aaaa)\s*$/i],
      ['number', /card[\s_.-]*(number|num|no\b)|cardnumber|\bcc[\s_.-]*(num|number|no)\b|n[uú]m(ero)?[\s_.-]*(do[\s_.-]*)?cart[aã]o|cart[aã]o[\s_.-]*(n[uú]m|number)|\bpan\b/i],
      ['exp', /valid|expir|vencim|\bvenc\b|exp[\s_.-]*(date|data)|^\s*exp\s*$|mm[\s_./-]*(aa|yy)/i],
      ['name', /(nome|name)[\s_.-]*(impresso[\s_.-]*)?(no|do|on|of)?[\s_.-]*(cart[aã]o|card|titular|holder)|titular|card[\s_.-]*holder|holder[\s_.-]*name|\bcc[\s_.-]*name/i],
    ];
    const textOf = (el) => {
      let t = [el.name, el.id, el.getAttribute('placeholder'), el.getAttribute('aria-label'), el.getAttribute('data-testid')].join(' ');
      try {
        if (el.labels && el.labels.length) t += ' ' + el.labels[0].textContent;
        else {
          const lb = el.getAttribute('aria-labelledby');
          const x = lb && document.getElementById(lb.split(' ')[0]);
          if (x) t += ' ' + x.textContent;
        }
      } catch (e) {}
      return t.replace(/\s+/g, ' ').slice(0, 300);
    };
    const acOf = (el) => {
      const ac = (el.getAttribute('autocomplete') || '').toLowerCase().split(/\s+/).filter((x) => x.indexOf('cc-') === 0)[0];
      return ac && AC[ac] ? AC[ac] : '';
    };
    const kindOf = (el) => {
      if (!el || el.nodeType !== 1) return '';
      const tag = el.tagName;
      if (tag === 'INPUT') { if (!/^(text|tel|number|password)$/.test(el.type)) return ''; }
      else if (tag !== 'SELECT') return '';
      const ac = acOf(el);
      if (ac) return ac;
      if (tag === 'SELECT') {
        // Mês e ano em listas: reconhece pelas opções (1 a 12; anos a partir deste).
        const o = el.options, n = o.length;
        if (n >= 12 && n <= 14) {
          let ok = 0;
          for (let i = 0; i < n; i++) { const v = parseInt(o[i].value, 10); if (v >= 1 && v <= 12) ok++; }
          if (ok >= 12) return 'month';
        }
        if (n >= 5 && n <= 40) {
          const y = new Date().getFullYear();
          let ok = 0;
          for (let i = 0; i < n; i++) { let v = parseInt(o[i].value, 10); if (v < 100) v += 2000; if (v >= y && v <= y + 30) ok++; }
          if (ok >= 5 && ok >= n - 2) return 'year';
        }
        return '';
      }
      const t = textOf(el);
      for (const [k, re] of RX) if (re.test(t)) return k;
      return '';
    };
    // Visível de verdade: campos escondidos, transparentes ou jogados para fora da tela são uma armadilha
    // conhecida (a página "pesca" o preenchimento automático sem você ver).
    const visible = (el) => {
      if (el.disabled || el.readOnly) return false;
      const r = N.rect.call(el);
      if (r.width < 6 || r.height < 6) return false;
      if (r.right <= 0 || r.left >= innerWidth || r.top + scrollY < -10) return false;
      // Todos os ancestrais: escondido por transparência somada, por recorte (clip-path) ou dentro de uma caixa
      // de tamanho zero com o excesso cortado (truque para o preenchimento automático entregar dados sem você ver).
      let alpha = 1;
      for (let p = el, i = 0; p && p.nodeType === 1 && i < 60; p = p.parentElement, i++) {
        const s = N.style.call(window, p);
        if (s.display === 'none' || s.visibility === 'hidden') return false;
        alpha *= parseFloat(s.opacity);
        if (!(alpha >= 0.15)) return false;
        if (s.clipPath && s.clipPath !== 'none' && /inset\(\s*(4[5-9]|[5-9]\d|100)%|circle\(\s*0/.test(s.clipPath)) return false;
        if (p !== el && /hidden|clip/.test(s.overflow + ' ' + s.overflowX + ' ' + s.overflowY)) {
          const pr = N.rect.call(p);
          if (pr.width < 6 || pr.height < 6) return false;
        }
      }
      return true;
    };
    // Campos de cartão deste quadro (do mesmo formulário, quando há um). Só valem se houver o número ou campos
    // marcados pelo próprio site como de cartão: sem isso, "validade" ou "titular" podem ser outra coisa.
    const fieldsOf = (root) => {
      const out = [];
      const els = N.qsa.call(document, 'input,select');
      for (let i = 0; i < els.length && i < 400; i++) {
        const el = els[i];
        if (root && root !== document && !root.contains(el)) continue;
        const k = kindOf(el);
        if (k && visible(el)) out.push([k, el]);
      }
      if (!out.some(([k, el]) => k === 'number' || acOf(el))) return [];
      // Pelo nome do campo, um de cada tipo (o primeiro); e "validade" junto de mês e ano é outra coisa
      // ("validade do contrato"). Os marcados pelo site como de cartão valem sempre.
      const has = (k) => out.some((x) => x[0] === k);
      const got = new Set(), res = [];
      for (const x of out) {
        if (!acOf(x[1])) {
          if (x[0] === 'exp' && has('month') && has('year')) continue;
          if (got.has(x[0])) continue;
        }
        got.add(x[0]);
        res.push(x);
      }
      return res;
    };
    const kindsOf = (list) => Array.from(new Set(list.map((x) => x[0])));
    let lastFocus = 0;
    const report = (ev, root) => {
      const list = fieldsOf(root);
      if (!list.length) return false;
      post({ type: 'card', ev, token: ctok, kinds: kindsOf(list), top: isTop });
      return true;
    };
    document.addEventListener('focusin', (e) => {
      const el = e.target;
      const k = kindOf(el);
      if (!k || k === 'csc') return;
      const now = Date.now();
      if (now - lastFocus < 3000) return;
      lastFocus = now;
      if (report('focus', el.form || document)) watchNew();
    }, true);
    // Quadros de pagamento com um campo cada (Stripe, Adyen...): os que você não clicou também se apresentam,
    // para receber a parte deles (só os marcados pelo site; procura rápida, uma vez).
    const announce = () => {
      try {
        if (N.qsa.call(document, 'input[autocomplete*="cc-"]').length && report('here', document)) watchNew();
      } catch (e) {}
    };
    whenShown(() => addEventListener('load', () => setTimeout(announce, 800), { once: true }));

    // Preencher: só com a senha deste quadro, só campos visíveis, nunca o código de segurança.
    const pad2 = (n) => String(n).padStart(2, '0');
    const setVal = (el, v) => {
      try { N.focus.call(el, { preventScroll: true }); } catch (e) {}
      if (el.tagName === 'SELECT') N.selSet.call(el, v); else N.inSet.call(el, v);
      N.dispatch.call(el, new Event('input', { bubbles: true }));
      N.dispatch.call(el, new Event('change', { bubbles: true }));
    };
    const option = (el, want) => {
      for (const o of el.options) {
        const v = parseInt(o.value, 10), t = parseInt(o.text, 10);
        if (want.indexOf(v) >= 0 || (isNaN(v) && want.indexOf(t) >= 0)) return o.value;
      }
      return null;
    };
    const fill = (d) => {
      const list = fieldsOf(null);
      let n = 0, csc = null;
      const mm = d.month | 0, yyyy = d.year | 0, yy = yyyy % 100;
      for (const [k, el] of list) {
        const ml = el.maxLength > 0 ? el.maxLength : 99;
        const ph = el.getAttribute('placeholder') || '';
        let v = null;
        if (k === 'number' && d.number) v = d.number.length <= ml ? d.number : null;
        else if (k === 'name' && d.name) v = d.name.slice(0, ml);
        else if (k === 'given' && d.name) v = d.name.split(' ')[0];
        else if (k === 'family' && d.name) v = d.name.split(' ').slice(1).join(' ');
        else if (k === 'month' && mm) v = el.tagName === 'SELECT' ? option(el, [mm]) : (ml === 1 ? String(mm) : pad2(mm));
        else if (k === 'year' && yyyy) v = el.tagName === 'SELECT' ? option(el, [yyyy, yy]) : (ml <= 2 || /^\s*(yy|aa)\s*$/i.test(ph) ? pad2(yy) : String(yyyy));
        else if (k === 'exp' && mm && yyyy) {
          const four = (ml >= 7 && ml < 99) || /aaaa|yyyy/i.test(ph);
          const sep = ml === 4 ? '' : (/\s\/\s/.test(ph) ? ' / ' : '/');
          v = pad2(mm) + sep + (four ? String(yyyy) : pad2(yy));
        } else if (k === 'csc' && !csc) csc = el;
        if (v != null) { setVal(el, v); n++; }
      }
      if (csc && d.focusCsc) setTimeout(() => { try { N.focus.call(csc); } catch (e) {} }, 60);
      return n;
    };
    WV.on('message', (ev) => {
      const d = ev.data;
      if (!d || d.type !== 'cardfill' || d.token !== ctok) return;
      let n = 0;
      try { n = fill(d); } catch (e) {}
      post({ type: 'card', ev: 'filled', token: ctok, n });
    });

    // Cartão novo digitado: guarda aqui o que você escreveu e conta ao Akauan (só número que passa no dígito
    // verificador). Ele oferece guardar quando a compra é enviada. O código de segurança nunca vai.
    const luhn = (s) => {
      if (s.length < 13 || s.length > 19) return false;
      let sum = 0, dbl = false;
      for (let i = s.length - 1; i >= 0; i--) {
        let x = s.charCodeAt(i) - 48;
        if (dbl) { x *= 2; if (x > 9) x -= 9; }
        sum += x; dbl = !dbl;
      }
      return sum % 10 === 0;
    };
    let watching = false, seenTimer = 0;
    const valOf = (el) => (el.tagName === 'SELECT' ? el.value : N.inGet.call(el)) || '';
    const collect = () => {
      const seen = {};
      for (const [k, el] of fieldsOf(null)) {
        const v = valOf(el).trim();
        if (!v) continue;
        if (k === 'number') { const dg = v.replace(/\D/g, ''); if (luhn(dg)) seen.number = dg; }
        else if (k === 'name') seen.name = v.slice(0, 60);
        else if (k === 'given') seen.name = (v + ' ' + (seen.name || '')).trim().slice(0, 60);
        else if (k === 'family') seen.name = ((seen.name || '') + ' ' + v).trim().slice(0, 60);
        else if (k === 'month') seen.month = parseInt(v, 10) || 0;
        else if (k === 'year') { const y = parseInt(v, 10) || 0; seen.year = y && y < 100 ? 2000 + y : y; }
        else if (k === 'exp') {
          const m = v.replace(/\s/g, '').match(/^(\d{1,2})\/?(\d{2}|\d{4})$/);
          if (m) { seen.month = +m[1]; seen.year = m[2].length === 2 ? 2000 + +m[2] : +m[2]; }
        }
      }
      if (!seen.number) return;
      post({ type: 'card', ev: 'seen', token: ctok, number: seen.number, name: seen.name || '', month: seen.month || 0, year: seen.year || 0 });
    };
    const watchNew = () => {
      if (watching) return;
      watching = true;
      document.addEventListener('change', (e) => {
        if (!kindOf(e.target) || e.isTrusted === false) return;
        clearTimeout(seenTimer);
        seenTimer = setTimeout(collect, 700);
      }, true);
    };
    // Compra enviada (formulário ou botão de pagar): é a hora de oferecer guardar o cartão novo.
    const PAY = /pagar|finaliz|conclu|confirm|comprar|efetuar|place\s*order|\bpay\b|submit|checkout/i;
    const submitted = () => post({ type: 'card', ev: 'submit', token: ctok });
    document.addEventListener('submit', (e) => { if (watching) submitted(); }, true);
    document.addEventListener('click', (e) => {
      if (!e.isTrusted) return;
      const b = e.target && e.target.closest && e.target.closest('button,input[type=submit],input[type=button],[role=button]');
      if (!b) return;
      const t = ((b.value || '') + ' ' + (b.textContent || '') + ' ' + (b.getAttribute('aria-label') || '')).slice(0, 120);
      if (PAY.test(t)) { if (watching) collect(); submitted(); }
    }, true);
    P.cardDiag = () => 'cartões: ligado · campos neste quadro: ' + fieldsOf(null).length + (isTop ? '' : ' (quadro interno)');
  }

  // Daqui para baixo, só no documento principal da aba.
  if (!isTop) return;

  // ---------------------------------------------------------------------------
  // 3e. Janela "Entre no site com o Google" (One Tap): o site a coloca na página e ela só fecha no X. Aqui fecha
  // também com um clique fora dela (o clique continua valendo para a página) ou com Esc. Usa a função oficial do
  // Google para dispensá-la; se o quadro continuar lá, ele sai. Custo: um ouvinte de clique.
  // ---------------------------------------------------------------------------
  {
    const dismissOneTap = () => {
      const box = document.getElementById('credential_picker_container');
      if (!box) return false;
      try { const id = window.google && window.google.accounts && window.google.accounts.id; if (id && id.cancel) id.cancel(); } catch (e) {}
      setTimeout(() => { const b = document.getElementById('credential_picker_container'); if (b) b.remove(); }, 150);
      return true;
    };
    document.addEventListener('mousedown', (e) => {
      const box = document.getElementById('credential_picker_container');
      if (box && !box.contains(e.target)) dismissOneTap();
    }, true);
    document.addEventListener('keydown', (e) => {
      if (e.key === 'Escape' && document.getElementById('credential_picker_container')) dismissOneTap();
    }, true);
  }

  // ---------------------------------------------------------------------------
  // 3d. YouTube mais leve: desliga o "modo ambiente" (o brilho colorido em volta do vídeo, que copia a imagem do
  // vídeo o tempo todo) e as animações dos botões. Esconder o brilho não basta (o YouTube continuaria fazendo a
  // conta): o Akauan desliga as chaves internas que ligam o efeito, antes de o YouTube montar a página do vídeo.
  // Se o YouTube mudar o nome dessas chaves, o efeito só volta; nada quebra. O CSS cobre o que escapar.
  // ---------------------------------------------------------------------------
  if (CFG.ytLite && /(^|\.)youtube\.com$/.test(location.hostname)) {
    const OFF = ['kevlar_watch_cinematics', 'kevlar_watch_cinematics_invisible', 'kevlar_measure_ambient_mode_idle',
      'web_cinematic_theater_mode', 'web_cinematic_fullscreen', 'web_cinematic_masthead', 'enable_cinematic_blur_desktop_loading',
      'web_animated_actions', 'web_animated_like', 'web_animated_like_lazy_load', 'smartimation_background'];
    const lite = { applied: 0, seen: false };
    P.ytLite = lite;
    const apply = () => {
      try {
        const sets = [window.yt && window.yt.config_ && window.yt.config_.EXPERIMENT_FLAGS,
          window.ytcfg && window.ytcfg.data_ && window.ytcfg.data_.EXPERIMENT_FLAGS];
        for (const f of sets) {
          if (!f || typeof f !== 'object') continue;
          lite.seen = true;
          for (const k of OFF) if (f[k] !== false) { f[k] = false; lite.applied++; }
        }
      } catch (e) {}
    };
    // As chaves chegam num script da página logo no começo; o aplicativo do YouTube as lê um pouco depois. Confere
    // algumas vezes no começo (sem observar a página inteira, que no YouTube muda o tempo todo) e a cada troca de vídeo.
    let tries = 0;
    // (Para assim que achou as chaves e passou meio segundo: depois disso, só as trocas de vídeo.)
    const early = setInterval(() => { apply(); if (++tries >= 60 || (lite.seen && tries >= 10)) clearInterval(early); }, 50);
    document.addEventListener('DOMContentLoaded', apply, { once: true });
    addEventListener('yt-navigate-start', apply, true);
    addEventListener('yt-page-data-updated', apply, true);
    makeStyle('pluma-youtube-leve').textContent = '#cinematics.ytd-watch-flexy, #cinematics-container { display: none !important; }';
  }

  // Compartimentos isolados (shadow DOM) criados pela página: alguns avisos de bloqueador se escondem
  // dentro deles, onde nem as regras de estilo nem as buscas normais alcançam. Só anota onde estão.
  try {
    const origAttach = Element.prototype.attachShadow;
    if (origAttach) {
      Element.prototype.attachShadow = function (init) {
        const root = origAttach.call(this, init);
        // Site de uma página só (YouTube) cria e descarta compartimentos o tempo todo: os que já saíram da página
        // são esquecidos (senão a lista enchia, segurava memória e os novos deixavam de ser vistos).
        if (shadows.length >= 500) {
          for (let i = shadows.length - 1; i >= 0; i--) { const h = shadows[i].host; if (!h || !h.isConnected) shadows.splice(i, 1); }
          if (shadows.length >= 500) shadows.splice(0, 100); // todos ainda na página: saem os mais antigos
        }
        shadows.push(root);
        if (onShadow) onShadow();
        return root;
      };
    }
  } catch (e) {}

  // Um único observador de mudanças para a página inteira. Antes eram até quatro, e o motor entregava
  // uma cópia de cada mudança da página para cada um. Cada seção registra aqui o que quer receber.
  // Cada parte do script roda isolada: se uma der erro num site, as outras continuam funcionando.
  P.errors = [];
  const note = (name, e) => { if (P.errors.length < 20) P.errors.push(name + ': ' + (e && e.message ? e.message : e)); };
  const guard = (name, fn) => { try { fn(); } catch (e) { note(name, e); } };
  // "root": pedaço novo da página (quem já está dentro de outro pedaço novo do mesmo lote não vem: o de fora já o contém).
  // "node": cada elemento novo. "text": texto trocado. "batch": uma vez por lote.
  // "load": uma vez por lote enquanto o motor monta a página, no lugar dos outros. Ele avisa cada elemento separado
  // (milhares), e tratar um a um custava mais que o resto do script: ali cada seção olha só o que chegou desde a última vez.
  const W = { root: [], node: [], text: [], batch: [], load: [], opts: { childList: true, subtree: true } };
  const watch = (kind, fn) => {
    W[kind].push((x, y) => { try { fn(x, y); } catch (e) { note('observador ' + kind, e); } });
    if (kind === 'text') W.opts.characterData = true;
  };

  // Folhas de estilo controladas pelo navegador (podem ser desligadas em "Mostrar conteúdo oculto").
  const HID = 'data-pluma-oculto';
  const wordStyle = makeStyle('pluma-palavras');
  // Animação parada: espaço de anúncio que ficou "carregando" para sempre (o brilho da caixa cinza
  // roda sem parar e gasta CPU, mesmo longe da tela).
  const STILL = 'data-pluma-parado';
  wordStyle.textContent = '[' + HID + ']{display:none!important}' +
    '[' + STILL + '],[' + STILL + ']::before,[' + STILL + ']::after' +
    '{animation:none!important;transition:none!important}';
  const cosmeticStyle = makeStyle('pluma-cosmetico');
  const userStyle = makeStyle('pluma-escondidos');
  const genericStyle = makeStyle('pluma-generico');
  const allStyles = [wordStyle, cosmeticStyle, userStyle, genericStyle];

  P.toggleShow = () => {
    const on = !wordStyle.disabled;
    allStyles.forEach((s) => { s.disabled = on; });
    return on;
  };

  // ---------------------------------------------------------------------------
  // 4. Filtro de palavras: esconde o bloco inteiro (card, manchete, parágrafo).
  // ---------------------------------------------------------------------------
  const norm = (s) => s.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
  const words = (CFG.words || []).filter((w) => w && w.w);
  guard('palavras', () => {
  if (words.length) {
    const esc = (s) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
    // Expressão que já aceita acentos ("cancer" acha "câncer" e vice-versa), para não precisar
    // normalizar cada texto da página (a normalização era a parte mais cara do filtro).
    const MARKS = '[\\u0300-\\u036f]*';
    const VAR = { a: '[aàáâãäå]', e: '[eèéêë]', i: '[iìíîï]', o: '[oòóôõö]', u: '[uùúûü]', c: '[cç]', n: '[nñ]', y: '[yýÿ]' };
    const LETTER = 'a-z0-9\\u00e0-\\u00ff';
    const pattern = (word) => norm(word.trim()).split(/\s+/).map((piece) =>
      Array.from(piece).map((ch) => (VAR[ch] || esc(ch)) + (/[a-z]/.test(ch) ? MARKS : '')).join('')
    ).join('\\s+');
    const parts = words.map((w) => pattern(w.w) + (w.prefix ? '' : '(?![' + LETTER + '])'));
    // "i": maiúsculas valem direto (Á, À, Ç inclusive), sem copiar cada texto da página em minúsculas.
    const RX = new RegExp('(?:^|[^' + LETTER + '])(?:' + parts.join('|') + ')', 'i');
    const has = (t) => RX.test(t);
    const SKIP = { SCRIPT: 1, STYLE: 1, NOSCRIPT: 1, TEXTAREA: 1, INPUT: 1, SELECT: 1, TEMPLATE: 1, OPTION: 1 };
    const AVOID = '[' + HID + '],[contenteditable=""],[contenteditable="true"],[contenteditable="plaintext-only"],textarea,script,style,noscript,template';

    const textLen = (el) => (el.textContent || '').length;
    const isBlock = (el) => {
      const d = getComputedStyle(el).display;
      return d !== 'inline' && d !== 'contents' && d !== 'none';
    };
    const stop = (el) => !el || el === document.body || el === document.documentElement;

    const containerFor = (el) => {
      // 1) Card de notícia ou item de lista.
      const card = el.closest('article, li, [role="article"], [role="listitem"]');
      if (card && !stop(card) && textLen(card) <= 2000) return card;
      // 2) Bloco de texto (manchete, parágrafo, link).
      let block = el.closest('p, h1, h2, h3, h4, h5, h6, blockquote, figcaption, td, dd, dt, a');
      if (!block) {
        block = el;
        while (!stop(block) && !isBlock(block)) block = block.parentElement;
      }
      if (stop(block)) return null;
      // 3) Manchete ou link: sobe até o card que o contém (foto, resumo).
      if (/^(H[1-6]|A)$/.test(block.tagName)) {
        let cur = block;
        for (let i = 0; i < 6; i++) {
          const p = cur.parentElement;
          if (stop(p) || textLen(p) > 600) break;
          if (p.querySelectorAll('h1,h2,h3,h4,h5,h6').length > 1) break;
          if (p.querySelectorAll('a[href]').length > 4) break;
          cur = p;
        }
        return cur;
      }
      return block;
    };

    const checkText = (n) => {
      const v = n.nodeValue;
      if (!v || v.length < 3 || !has(v)) return;
      const el = n.parentElement;
      if (!el || el.closest(AVOID)) return;
      const c = containerFor(el);
      if (c) c.setAttribute(HID, '');
    };

    const scan = (node) => {
      if (node.nodeType === 3) { checkText(node); return; }
      if (node.nodeType !== 1 || SKIP[node.tagName] || node.hasAttribute(HID)) return;
      const t = node.textContent;
      if (!t || t.length < 3 || !has(t)) return;
      const w = document.createTreeWalker(node, NodeFilter.SHOW_TEXT);
      let n;
      while ((n = w.nextNode())) checkText(n);
    };

    // Roda antes de cada pintura da tela: o bloco some antes de você ver.
    watch('text', checkText);
    watch('root', scan);
    // Montagem: segue do último texto visto (a página cresce do começo para o fim). O último é conferido de novo, porque
    // pode ter chegado pela metade. No fim, a página inteira de uma vez: pega o que um script pôs no meio.
    let walk = null, last = null;
    const fresh = (n) => {
      const v = n.nodeValue;
      if (v && v.length > 2 && !(v.length > 300 && n.parentNode && SKIP[n.parentNode.nodeName])) checkText(n);
    };
    watch('load', (done) => {
      if (done) { walk = last = null; if (document.body) scan(document.body); return; }
      if (last && !last.isConnected) walk = null;
      if (!walk) { walk = document.createTreeWalker(document, NodeFilter.SHOW_TEXT); last = null; }
      if (last) fresh(last);
      for (let n; (n = walk.nextNode());) { last = n; fresh(n); }
    });
  }
  });

  // ---------------------------------------------------------------------------
  // 5. Esconder elemento (botão direito ou modo de seleção).
  // ---------------------------------------------------------------------------
  const cssEsc = (s) => (window.CSS && CSS.escape ? CSS.escape(s) : s);
  const stableClass = (c) =>
    c.length < 40 && !/\d{3,}/.test(c) && !/^(css|sc|jsx|tw|svelte|emotion)-/i.test(c) && !/__[A-Za-z0-9]{4,}$/.test(c);
  const partFor = (el) => {
    if (el.id && el.id.length < 50 && !/\d{3,}/.test(el.id)) return '#' + cssEsc(el.id);
    let s = el.tagName.toLowerCase();
    const cls = Array.from(el.classList).filter(stableClass).slice(0, 3);
    if (cls.length) s += cls.map((c) => '.' + cssEsc(c)).join('');
    return s;
  };
  const selectorFor = (el) => {
    const parts = [];
    let cur = el;
    while (cur && cur.nodeType === 1 && cur !== document.body && cur !== document.documentElement && parts.length < 7) {
      let p = partFor(cur);
      const parent = cur.parentElement;
      if (parent && !p.startsWith('#')) {
        const same = Array.from(parent.children).filter((c) => { try { return c.matches(p); } catch (e) { return false; } });
        if (same.length > 1) {
          const idx = Array.from(parent.children).filter((c) => c.tagName === cur.tagName).indexOf(cur) + 1;
          p += ':nth-of-type(' + idx + ')';
        }
      }
      parts.unshift(p);
      const sel = parts.join(' > ');
      try { if (document.querySelectorAll(sel).length === 1) return sel; } catch (e) {}
      if (p.startsWith('#')) break;
      cur = parent;
    }
    return parts.length ? parts.join(' > ') : null;
  };
  const hideElement = (el) => {
    if (!el || el.nodeType !== 1 || el === document.body || el === document.documentElement) return;
    const sel = selectorFor(el);
    if (!sel) return;
    userStyle.textContent += sel + '{display:none!important}\n';
    post({ type: 'hide', selector: sel, nonce });
  };

  let lastContext = null;
  addEventListener('contextmenu', (e) => {
    lastContext = (e.composedPath && e.composedPath()[0]) || e.target;
  }, true);
  P.hideLastContext = () => {
    let el = lastContext;
    while (el && el.nodeType !== 1) el = el.parentNode;
    hideElement(el);
  };

  P.startPicker = () => {
    if (P._picking) return;
    P._picking = true;
    const box = document.createElement('div');
    box.style.cssText = 'position:fixed;z-index:2147483647;pointer-events:none;' +
      'background:rgba(90,160,255,.22);outline:2px solid #5aa0ff;border-radius:2px;';
    const tip = document.createElement('div');
    tip.style.cssText = 'position:fixed;z-index:2147483647;left:50%;top:12px;transform:translateX(-50%);' +
      'background:#222;color:#fff;font:13px system-ui,sans-serif;padding:7px 12px;border-radius:6px;pointer-events:none;';
    tip.textContent = 'Clique no que quer esconder · ↑ seleciona o bloco maior · Esc cancela';
    document.documentElement.appendChild(box);
    document.documentElement.appendChild(tip);
    let cur = null;
    const draw = () => {
      if (!cur) { box.style.display = 'none'; return; }
      const r = cur.getBoundingClientRect();
      Object.assign(box.style, { display: 'block', left: r.left + 'px', top: r.top + 'px', width: r.width + 'px', height: r.height + 'px' });
    };
    const move = (e) => {
      const el = document.elementFromPoint(e.clientX, e.clientY);
      if (el && el !== document.documentElement && el !== document.body) { cur = el; draw(); }
    };
    const end = () => {
      P._picking = false;
      box.remove(); tip.remove();
      removeEventListener('mousemove', move, true);
      removeEventListener('click', click, true);
      removeEventListener('mousedown', block, true);
      removeEventListener('mouseup', block, true);
      removeEventListener('keydown', key, true);
    };
    const block = (e) => { e.preventDefault(); e.stopImmediatePropagation(); };
    const click = (e) => { block(e); if (cur) hideElement(cur); end(); };
    const key = (e) => {
      if (e.key === 'Escape') { block(e); end(); }
      else if (e.key === 'ArrowUp' && cur && cur.parentElement && cur.parentElement !== document.body) {
        block(e); cur = cur.parentElement; draw();
      }
    };
    addEventListener('mousemove', move, true);
    addEventListener('click', click, true);
    addEventListener('mousedown', block, true);
    addEventListener('mouseup', block, true);
    addEventListener('keydown', key, true);
  };

  // ---------------------------------------------------------------------------
  // 6. Embeds sob demanda (YouTube, redes sociais, mapas embutidos em páginas).
  // ---------------------------------------------------------------------------
  guard('embeds', () => {
  if (CFG.embeds && !hostIn(location.hostname, CFG.embedHosts)) {
    const EMBED = /^https?:\/\/(?:www\.)?(?:youtube(?:-nocookie)?\.com\/embed\/|player\.vimeo\.com\/|platform\.twitter\.com\/embed|instagram\.com\/(?:p|reel)\/[^/]+\/embed|facebook\.com\/plugins\/|tiktok\.com\/embed|open\.spotify\.com\/embed|w\.soundcloud\.com\/player|google\.com\/maps\/embed|maps\.google\.com\/maps)/i;
    const facade = (ifr) => {
      if (ifr.__plumaDone || !ifr.isConnected) return;
      const src = ifr.getAttribute('src') || '';
      if (!EMBED.test(src)) return;
      ifr.__plumaDone = true;
      let host = '';
      try { host = new URL(src).hostname.replace(/^www\./, ''); } catch (e) {}
      const box = document.createElement('div');
      box.className = ifr.className;
      box.style.cssText = ifr.style.cssText;
      const w = ifr.getAttribute('width');
      const h = ifr.getAttribute('height');
      if (!box.style.width) box.style.width = w ? (/^\d+$/.test(w) ? w + 'px' : w) : '100%';
      if (!box.style.height) box.style.height = h ? (/^\d+$/.test(h) ? h + 'px' : h) : '220px';
      box.style.maxWidth = '100%';
      box.style.display = 'flex';
      box.style.alignItems = 'center';
      box.style.justifyContent = 'center';
      box.style.background = '#1c1c1e';
      box.style.color = '#e6e6e6';
      box.style.font = '14px system-ui,sans-serif';
      box.style.cursor = 'pointer';
      box.style.borderRadius = '8px';
      box.style.boxSizing = 'border-box';
      box.textContent = '▶  Carregar conteúdo de ' + (host || 'outro site');
      box.title = src;
      box.addEventListener('click', (e) => {
        e.preventDefault(); e.stopPropagation();
        box.replaceWith(ifr);
      });
      ifr.replaceWith(box);
    };
    // Troca do src de um iframe que já está na página (carregamento preguiçoso): observada só nos iframes. Antes, o
    // observador da página inteira acordava a cada imagem que trocava o src durante a rolagem, só para conferir.
    const srcObs = new MutationObserver((muts) => { for (let i = 0; i < muts.length; i++) facade(muts[i].target); });
    const track = (ifr) => {
      if (ifr.__plumaSrc) return;
      ifr.__plumaSrc = true;
      try { srcObs.observe(ifr, { attributes: true, attributeFilter: ['src'] }); } catch (e) {}
    };
    const one = (ifr) => { track(ifr); facade(ifr); };
    const scanEmbeds = (node) => {
      if (node.nodeType !== 1) return;
      if (node.tagName === 'IFRAME') { one(node); return; }
      if (!node.firstElementChild) return;
      // (getElementsByTagName: sem interpretar seletor; copiada porque o facade tira o iframe da página.)
      const list = node.getElementsByTagName('iframe');
      if (list.length) Array.prototype.slice.call(list).forEach(one);
    };
    watch('root', scanEmbeds);
    const all = document.getElementsByTagName('iframe'); // (lista viva: perguntar o tamanho não custa nada)
    watch('load', () => { for (let i = 0; i < all.length; i++) if (!all[i].__plumaSrc) { Array.prototype.slice.call(all, i).forEach((f) => { if (!f.__plumaSrc) one(f); }); break; } });
  }
  });

  // ---------------------------------------------------------------------------
  // 7. Pré-busca ao passar o mouse sobre links do mesmo site.
  // ---------------------------------------------------------------------------
  if (CFG.prefetch && /^https?:$/.test(location.protocol)) {
    const SPA = /(^|\.)(youtube\.com|whatsapp\.com|google\.com|x\.com|twitter\.com|facebook\.com|instagram\.com|threads\.(net|com)|linkedin\.com|reddit\.com|github\.com|netflix\.com|primevideo\.com|spotify\.com|discord\.com|notion\.so|live\.com|office\.com|microsoft\.com|tiktok\.com|globoplay\.globo\.com|max\.com|disneyplus\.com|twitch\.tv)$/;
    // O endereço só entra na lista do motor quando o mouse para no link. Antes, as regras ("todo link do site, menos os de
    // sair, apagar...") ficavam na página, e o motor conferia cada link com cada condição já na montagem, e de novo a cada
    // mudança: 18 ms por página de notícias, usados ou não.
    const AVOID = /logout|logoff|sign-?out|sair|excluir|delete|remove|unsubscribe|cancel|desconectar|apagar/i;
    const here = (u) => { const i = u.indexOf('#'); return i < 0 ? u : u.slice(0, i); };
    // O endereço do link, se vale a pena adiantar: do mesmo site, sem ser o desta página nem um que faça alguma coisa.
    const worth = (a) => {
      const h = a.getAttribute('href');
      if (!h || h[0] === '#' || a.origin !== location.origin || AVOID.test(h) || a.target === '_blank' || a.hasAttribute('download') || /\bnofollow\b/i.test(a.rel || '')) return '';
      return here(a.href) === here(location.href) ? '' : a.href;
    };
    // Pedidos ainda valendo, por tipo. O motor esquece a página adiantada depois de uns minutos.
    const asked = { prefetch: new Map(), prerender: new Map() };
    let barred = false, watching = false; // a política do site (CSP) recusa: uma tentativa por página, e chega
    const ask = (kind, url, keep) => {
      if (barred) return;
      if (!watching) { watching = true; addEventListener('securitypolicyviolation', (e) => { if (e.blockedURI === 'inline' && /^script-src/.test(e.effectiveDirective)) barred = true; }, true); }
      const m = asked[kind], old = m.get(url), now = performance.now();
      if (old && now - old.at < 240000 && old.el.isConnected) return;
      if (old) { old.el.remove(); m.delete(url); }
      const el = document.createElement('script');
      el.type = 'speculationrules';
      el.textContent = JSON.stringify({ [kind]: [{ source: 'list', urls: [url] }] });
      (document.head || document.documentElement).appendChild(el);
      m.set(url, { el, at: now });
      if (m.size > keep) { const k = m.keys().next().value; m.get(k).el.remove(); m.delete(k); }
    };
    // Sites que trocam de "página" sem recarregar (YouTube, WhatsApp Web, Gmail...) cuidam do clique sozinhos, e a página
    // montada seria jogada fora: ficam só com a pré-busca. Os que não estão na lista se revelam na primeira troca.
    let build = isTop && CFG.prerender !== false && !SPA.test(location.hostname);
    const linkAt = (e) => {
      let t = e.target;
      if (t && t.shadowRoot) t = e.composedPath()[0];
      return t && t.closest ? t.closest('a[href],area[href]') : null;
    };
    let over = null, timer = 0;
    const start = () => {
      if (!(HTMLScriptElement.supports && HTMLScriptElement.supports('speculationrules'))) return;
      const opt = { capture: true, passive: true };
      // Mouse parado sobre o link: baixa a página.
      addEventListener('mouseover', (e) => {
        const a = linkAt(e);
        if (a === over) return;
        over = a;
        if (timer) { clearTimeout(timer); timer = 0; }
        if (a && e.isTrusted) timer = setTimeout(() => { timer = 0; try { const u = over === a && worth(a); if (u) ask('prefetch', u, 6); } catch (x) {} }, 150);
      }, opt);
      // Botão do mouse apertado: monta a página inteira enquanto o dedo ainda não soltou (100 a 200 ms). Ao soltar, ela
      // aparece pronta. Só começa quando você já está clicando: nada é montado à toa.
      addEventListener('pointerdown', (e) => {
        if (!e.isTrusted || e.button !== 0 || e.ctrlKey || e.shiftKey || e.metaKey || e.altKey) return;
        try { const a = linkAt(e), u = a && worth(a); if (u) { if (build) ask('prerender', u, 2); else ask('prefetch', u, 6); } } catch (x) {}
      }, opt);
      try {
        if (build && window.navigation) navigation.addEventListener('navigate', (e) => {
          if (e.destination && e.destination.sameDocument && !e.hashChange) { build = false; asked.prerender.forEach((x) => x.el.remove()); asked.prerender.clear(); }
        });
      } catch (e) {}
    };
    start();
  }

  // ---------------------------------------------------------------------------
  // 8. Aba em segundo plano gastando CPU: avisa o navegador para congelá-la.
  // ---------------------------------------------------------------------------
  if (isTop) try {
    let busy = [];
    new PerformanceObserver((list) => {
      if (document.visibilityState !== 'hidden') { busy = []; return; }
      const now = performance.now();
      for (const e of list.getEntries()) busy.push([e.startTime, e.duration]);
      busy = busy.filter((b) => now - b[0] < 30000);
      let total = 0;
      for (const b of busy) total += b[1];
      if (total > 3000) { busy = []; post({ type: 'heavy' }); }
    }).observe({ type: 'longtask', buffered: false });
  } catch (e) {}

  // ---------------------------------------------------------------------------
  // 9. Regras genéricas de ocultação (as do uBlock), sob demanda: a página informa
  //    as classes e ids que tem, e o navegador devolve só as regras que se aplicam.
  // ---------------------------------------------------------------------------
  const seenTokens = new Set();
  let pendingRoots = [];
  let tokenTimer = 0;
  let tokensOn = /^https?:$/.test(location.protocol);
  let missedWhileHidden = false;

  // O mesmo class="..." se repete em centenas de elementos (cards, itens de lista): cada texto de classe só é
  // quebrado em partes uma vez (numa página de 40 mil elementos, 28 ms viram 6 ms).
  const seenClassAttr = new Set();
  // Classes e ids com nome de janela ("modal", "popup"...), para a seção 11 procurar direto por eles: a procura por
  // pedaço de nome em todos os elementos custava dez vezes mais. "onBox": avisa quando aparece um nome novo.
  const BOX_HINT = /modal|dialog|adblock|overlay|popup|lightbox|fc-ab-root/i;
  const boxNames = new Set();
  let boxNew = [], onBox = null;
  const boxName = (t) => { const q = t[0] + (window.CSS && CSS.escape ? CSS.escape(t.slice(1)) : t.slice(1)); if (boxNames.size < 400 && !boxNames.has(q)) { boxNames.add(q); boxNew.push(q); } };
  // A seção 10 (caixas de anúncio "carregando" para sempre) só procura na página se alguma classe tiver um destes
  // nomes: na maioria dos sites, nenhuma tem, e a procura (que lê todos os elementos) nem roda.
  const SKEL = /skeleton|placeholder|shimmer/i;
  let skelSeen = false;
  const collect = (el, out) => {
    const id = el.id;
    if (id) { const t = '#' + id; if (!seenTokens.has(t)) { seenTokens.add(t); out.push(t); if (BOX_HINT.test(t)) boxName(t); } }
    const c = el.getAttribute('class');
    if (c) {
      if (seenClassAttr.has(c)) return;
      if (seenClassAttr.size > 20000) seenClassAttr.clear();
      seenClassAttr.add(c);
      if (!skelSeen && SKEL.test(c)) skelSeen = true;
      for (const n of c.split(/\s+/)) {
        if (!n) continue;
        const t = '.' + n;
        if (!seenTokens.has(t)) { seenTokens.add(t); out.push(t); if (BOX_HINT.test(t)) boxName(t); }
      }
    }
  };
  // Montagem: a lista de elementos só cresce no fim, e cada passada continua de onde a anterior parou.
  let upTo = 0, upEl = null, rounds = 0;
  const flushTokens = () => {
    if (tokenTimer) clearTimeout(tokenTimer);
    tokenTimer = 0;
    const out = [];
    let roots = pendingRoots;
    pendingRoots = [];
    // Enquanto a página carrega, chegam o pai e depois cada filho: varrer todos repetiria o mesmo trecho
    // muitas vezes. Fica só quem não está dentro de outro da fila.
    if (roots.indexOf(document.documentElement) >= 0 || (document.body && roots.indexOf(document.body) >= 0)) {
      roots = [document.documentElement];
    } else if (roots.length > 1) {
      const inQueue = new Set(roots);
      roots = roots.filter((r) => { for (let p = r.parentNode; p; p = p.parentNode) if (inQueue.has(p)) return false; return true; });
    }
    for (const r of roots) {
      if (r.nodeType !== 1 || !r.isConnected) continue;
      collect(r, out);
      if (r.firstElementChild) {
        const list = r.querySelectorAll('[id],[class]'), n = list.length, whole = r === document.documentElement;
        for (let i = whole && upTo && n >= upTo && list[upTo - 1] === upEl ? upTo : 0; i < n; i++) collect(list[i], out);
        if (whole && document.readyState === 'loading') { upTo = n; upEl = n ? list[n - 1] : null; } else if (whole) { upTo = 0; upEl = null; }
      }
    }
    if (seenTokens.size > 50000) { seenTokens.clear(); seenClassAttr.clear(); }
    // (Quadro interno: o Akauan só responde à página principal. A coleta serve às seções 10 e 11, sem ir até ele.)
    if (isTop) for (let i = 0; i < out.length; i += 2000) post('t ' + nonce + ' ' + out.slice(i, i + 2000).join(' '));
    if (boxNew.length) { const l = boxNew; boxNew = []; if (onBox) onBox(l.join(',')); }
  };
  const queueRoot = (n) => {
    if (!tokensOn) return;
    // Aba em segundo plano: não junta nada agora; ao voltar, confere a página inteira de uma vez.
    if (document.visibilityState === 'hidden') { missedWhileHidden = true; return; }
    // Muita coisa de uma vez: vale mais conferir a página inteira do que guardar e depois desembaraçar a fila.
    if (n === document.documentElement || pendingRoots.length >= 256) pendingRoots = [document.documentElement];
    else if (pendingRoots[0] !== document.documentElement) pendingRoots.push(n);
    // Enquanto a página carrega, responde rápido (e vai espaçando, se ela demora); depois, junta em lotes maiores.
    if (!tokenTimer) tokenTimer = setTimeout(flushTokens, document.readyState === 'complete' ? 400 : Math.min(60 + 30 * rounds++, 300));
  };
  if (tokensOn) {
    // Elemento sem id, sem classe e sem filhos (span, a, path...) não traz nada para as regras: nem entra na fila.
    watch('root', (n) => { if (tokensOn && n.nodeType === 1 && (n.firstElementChild || n.id || n.hasAttribute('class'))) queueRoot(n); });
    watch('load', () => queueRoot(document.documentElement));
    document.addEventListener('visibilitychange', () => {
      if (document.visibilityState !== 'hidden' && missedWhileHidden) {
        missedWhileHidden = false;
        queueRoot(document.documentElement);
      }
    });
  }
  const stopTokens = () => {
    tokensOn = false;
    pendingRoots = [];
  };
  // Cada regra entra uma vez só. A mesma classe volta a ser perguntada quando a lista de classes já vistas é
  // zerada (página enorme) ou quando as listas mudam, e a resposta repetida virava uma cópia a mais da regra.
  const genericRules = [];
  const genericSeen = new Set();
  let genericOk = 0; // regras que deveriam estar na folha (menos as de seletor que o navegador não entende)
  const addGenericCss = (css) => {
    const sheet = genericStyle.sheet;
    for (const rule of css.split('\n')) {
      if (!rule || genericSeen.has(rule)) continue;
      genericSeen.add(rule);
      genericRules.push(rule);
      try {
        if (sheet) sheet.insertRule(rule, sheet.cssRules.length);
        else genericStyle.textContent += rule + '\n';
        genericOk++;
      } catch (e) { /* seletor que este navegador não entende: ignora só ele */ }
    }
  };

  // ---------------------------------------------------------------------------
  // 10. Espaço de anúncio que ficou vazio: o anúncio foi bloqueado e sobrou o
  //     "esqueleto" cinza que o site desenha enquanto espera. Se ele continua lá
  //     depois de alguns segundos, dentro de um bloco de publicidade, some.
  // ---------------------------------------------------------------------------
  guard('esqueletos', () => {
  {
    const AD_RX = /(^|[^a-z0-9])(ads?|adv|advert\w*|adslot|adunit|ad-slot|ad-unit|dfp|gpt|banners?|publicidade|publicidad|anuncios?|sponsor(ed)?|patrocinad[oa]s?)([^a-z0-9]|$)/i;
    const LABEL_RX = /^\s*(publicidade|an[uú]ncios?|advertisement|advertising|ads?|patrocinado|publicidad)?\s*$/i;
    const MEDIA = 'img,video,picture,canvas,object,embed';
    const firstSeen = new WeakMap();
    const SETTLE = 3000;
    const attrs = (el) => (el.id || '') + ' ' + (el.getAttribute('class') || '');
    const inAdBlock = (el) => {
      for (let i = 0; el && i < 8 && el !== document.body; i++, el = el.parentElement) if (AD_RX.test(attrs(el))) return true;
      return false;
    };
    const collapse = (start) => {
      let target = null;
      for (let el = start; el && el !== document.body && el !== document.documentElement; el = el.parentElement) {
        if (!LABEL_RX.test(el.textContent || '') || el.querySelector(MEDIA)) break;
        target = el;
      }
      if (target) target.setAttribute(HID, '');
    };
    let pass = 0;
    let domChanged = true;       // a página ganhou elementos desde a última busca?
    let hadAds = false;          // a última busca achou espaços de anúncio "carregando"?
    if (/^https?:$/.test(location.protocol)) {
      watch('batch', () => {
        domChanged = true;
        // Site que recria espaços de anúncio sozinho (sem você rolar): confere de novo, sem pressa.
        if (hadAds) schedule(4000);
      });
    }
    const scanSkeletons = () => {
      pass = 0;
      if (tokensOn && !skelSeen) { domChanged = false; return; } // nenhuma classe desse tipo na página
      domChanged = false;
      hadAds = false;
      const now = performance.now();
      const list = document.querySelectorAll('[class*="skeleton" i],[class*="placeholder" i],[class*="shimmer" i]');
      let waiting = false;
      for (let i = 0; i < list.length; i++) {
        const el = list[i];
        if (el.hasAttribute(STILL) || el.closest('[' + HID + ']') || !inAdBlock(el)) continue;
        // Vale para a página inteira, não só perto da tela: o anúncio foi bloqueado e não vai chegar,
        // e a caixa animada lá embaixo gasta CPU do mesmo jeito.
        const t = firstSeen.get(el);
        if (t === undefined) { firstSeen.set(el, now); waiting = true; hadAds = true; continue; }
        if (now - t < SETTLE) { waiting = true; hadAds = true; continue; }
        if (el.querySelector(MEDIA)) continue; // o anúncio (ou conteúdo) chegou: nada a fazer, e não conta como pendente
        hadAds = true;
        if (LABEL_RX.test(el.textContent || '')) collapse(el);
        // Se não deu para sumir com o bloco (tem outro texto junto), ao menos para a animação.
        if (!el.closest('[' + HID + ']')) {
          el.setAttribute(STILL, '');
          el.querySelectorAll('*').forEach((c) => c.setAttribute(STILL, '')); // o brilho às vezes fica num filho
        }
      }
      if (waiting) schedule(SETTLE + 200);
    };
    const schedule = (ms) => { if (!pass) pass = setTimeout(scanSkeletons, ms); };
    if (/^https?:$/.test(location.protocol)) {
      addEventListener('load', () => schedule(500), { once: true });
      addEventListener('scroll', () => { if (domChanged) schedule(700); }, { passive: true });
    }
  }
  });

  // ---------------------------------------------------------------------------
  // 11. Aviso de "você está usando um bloqueador": some, e a rolagem da página volta.
  //     Só age quando o texto está numa janela flutuante (diálogo, modal, sobreposição):
  //     uma notícia que fala de bloqueadores nunca é escondida.
  // ---------------------------------------------------------------------------
  let antiOn = /^https?:$/.test(location.protocol);
  guard('avisos', () => {
  {
    const NAG = new RegExp([
      'bloqueador(es)?\\s+de\\s+(an[uú]ncios|publicidade|propaganda)',
      '(usando|utilizando|detectamos|identificamos)\\s+(um\\s+|o\\s+|seu\\s+|algum\\s+)?(bloqueador|ad\\s?block)',
      'desativ\\w*\\s+(o\\s+|seu\\s+)?(bloqueador|ad\\s?block)',
      'permitir\\s+an[uú]ncios', 'exibir\\s+an[uú]ncios\\s+para\\s+voc', 'libere\\s+os\\s+an[uú]ncios',
      'ad\\s?block(er)?\\s+(detected|detectado)', '(disable|turn\\s+off|pause)\\s+(your\\s+)?ad\\s?block',
      'using\\s+an?\\s+ad\\s?block', 'allow\\s+ads',
      // "Proteção contra erros" do aviso do Google: "ad or script blocking software is interfering with this page".
      'ad\\s+or\\s+script\\s+blocking', 'blocking\\s+software\\s+is\\s+interfering',
      'bloqueio\\s+de\\s+an[uú]ncios\\s+ou\\s+(de\\s+)?scripts?', 'interferindo\\s+n?(esta|a)\\s+p[aá]gina',
    ].join('|'), 'i');
    // Faixa ou caixa presa na tela sem nome de "modal" (o aviso acima usa nomes aleatórios a cada vez).
    const PINNED = '[style*="fixed"],[style*="sticky"]';
    const BOX = '[role="dialog"],[role="alertdialog"],[aria-modal="true"],dialog,[class*="modal" i],[id*="modal" i],' +
      '[class*="dialog" i],[class*="adblock" i],[id*="adblock" i],[class*="overlay" i],[id*="overlay" i],' +
      '[class*="popup" i],[id*="popup" i],[class*="lightbox" i],[class*="fc-ab-root"]';
    const FC = '.fc-ab-root';   // aviso de bloqueador do Google
    const ROLE = '[role="dialog"],[role="alertdialog"],[aria-modal="true"],dialog'; // o começo de BOX, sem os nomes
    // Pedaço do texto que toda frase do aviso (NAG, acima) tem. Elemento novo direto na página sem nenhum destes no
    // texto não pode ser o aviso, e não chega a pedir o estilo calculado (que obriga o navegador a refazer o estilo
    // da página, no meio da montagem). Folga de propósito: dar a mais só custa a conferência completa, como antes.
    const NAG_HINT = /bloque|block|an[uú]ncio|allow|interfer/i;
    const NOBOX = { SCRIPT: 1, STYLE: 1, LINK: 1, META: 1, NOSCRIPT: 1, TEMPLATE: 1, BR: 1, IMG: 1 }; // sem texto à vista: nunca são o aviso
    const bodyChild = (n) => {
      if (NOBOX[n.nodeName]) return;
      const t = n.textContent;
      if ((t && NAG_HINT.test(t)) || n.matches(FC) || (n.firstElementChild && n.querySelector(FC))) scanNag(n);
    };
    // Texto que aparece de fato: ignora estilos e scripts (que podem ser longos) e para em 6000 caracteres.
    const SKIPTXT = { STYLE: 1, SCRIPT: 1, NOSCRIPT: 1, TEMPLATE: 1 };
    const visText = (root) => {
      const w = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
      let out = '', n;
      while ((n = w.nextNode())) {
        const p = n.parentNode;
        if (p && SKIPTXT[p.nodeName]) continue;
        out += n.nodeValue + ' ';
        if (out.length > 6000) return null; // bloco grande demais para ser um aviso
      }
      return out;
    };
    const isNag = (el) => { const t = visText(el); return !!t && NAG.test(t); };
    // Sobe pelos invólucros do mesmo diálogo (fundo escuro, moldura, caixa).
    const outerBox = (box) => {
      // Só sobe enquanto o invólucro não tem muito mais texto que o aviso (senão seria parte do site).
      const base = (box.textContent || '').length + 400;
      for (let p = box.parentElement; p && p !== document.body && p !== document.documentElement; p = p.parentElement) {
        if ((p.textContent || '').length > base) break;
        if (p.matches(BOX)) box = p;
      }
      return box;
    };
    let unlocked = false;
    const unlock = () => {
      const fix = () => {
        // Fundo escuro separado da caixa: fixo, cobrindo a tela, quase sem texto.
        const kids = document.body ? document.body.children : [];
        for (let i = 0; i < kids.length; i++) {
          const c = kids[i];
          if (c.hasAttribute(HID) || c.tagName === 'IFRAME' || (c.textContent || '').trim().length > 20) continue;
          if (getComputedStyle(c).position !== 'fixed') continue;
          const r = c.getBoundingClientRect();
          if (r.width >= innerWidth * 0.9 && r.height >= innerHeight * 0.9) c.setAttribute(HID, '');
        }
        // Rolagem travada pelo aviso: destrava.
        if (!unlocked) {
          const locked = (el) => el && /hidden|clip/.test(getComputedStyle(el).overflowY);
          if (locked(document.documentElement) || locked(document.body)) {
            unlocked = true;
            wordStyle.textContent += 'html,body{overflow-y:auto!important}';
          }
        }
      };
      fix();
      setTimeout(fix, 300);  // o site às vezes trava a rolagem um instante depois de mostrar o aviso
      setTimeout(fix, 1500);
    };
    const hide = (el) => {
      if (!el || el.hasAttribute(HID)) return;
      el.setAttribute(HID, '');
      // Vence até estilo do próprio site com !important.
      try { el.style.setProperty('display', 'none', 'important'); } catch (e) {}
      // O aviso do Google sai da página de vez (se voltar, é retirado de novo).
      if (el.matches && el.matches(FC)) { try { el.remove(); } catch (e) {} }
      unlock();
    };
    // Janelas com nome novo na página (a coleta de classes acabou de ver): confere na hora.
    onBox = (names) => {
      if (!antiOn) return;
      const l = document.querySelectorAll(names);
      for (let i = 0; i < l.length && i < 200; i++) if (isNag(l[i])) { hide(l[i].matches(FC) ? l[i] : outerBox(l[i])); return; }
    };
    // Procura aviso dentro de "root" (página, pedaço novo ou compartimento isolado). Devolve true se achou.
    // "byName": procura pelos nomes já coletados, em vez de por pedaço de nome em cada elemento.
    const scanNag = (root, byName) => {
      if (!antiOn || !root) return false;
      if (root.nodeType === 1 && root.matches(FC)) { hide(root); return true; }
      const fc = root.querySelector ? root.querySelector(FC) : null;
      if (fc) { hide(fc); return true; }
      const list = root.nodeType === 1 && root.matches(BOX) ? [root] : [];
      if (root.querySelectorAll) list.push.apply(list, root.querySelectorAll(!byName || !tokensOn ? BOX : boxNames.size ? ROLE + ',' + [...boxNames].join(',') : ROLE));
      for (let i = 0; i < list.length; i++) {
        if (!isNag(list[i])) continue;
        hide(outerBox(list[i]));
        return true;
      }
      // Presa na tela: filhos diretos da página e elementos com posição fixa no próprio estilo.
      const pinned = [];
      if (root === document.body) pinned.push.apply(pinned, root.children);
      else if (root.nodeType === 1 && root.parentNode === document.body) pinned.push(root);
      if (root.querySelectorAll) pinned.push.apply(pinned, root.querySelectorAll(PINNED));
      for (let i = 0; i < pinned.length; i++) {
        const el = pinned[i];
        if (el.hasAttribute(HID) || !/fixed|sticky/.test(getComputedStyle(el).position)) continue;
        const t = visText(el);
        if (!t || t.length > 1500 || !NAG.test(t)) continue; // texto curto: é um aviso, não um pedaço do site
        hide(el);
        return true;
      }
      return false;
    };
    // Aviso desenhado dentro de compartimento isolado: esconde o elemento da página que o contém.
    const scanShadows = () => {
      for (let i = 0; i < shadows.length; i++) {
        const root = shadows[i], host = root.host;
        if (!host || !host.isConnected || host.closest('[' + HID + ']')) continue;
        if (root.querySelector(FC) || (root.querySelector(BOX) && isNag(root)) || (root.childElementCount && isNag(root) && /fixed|absolute/.test(getComputedStyle(host).position)))
          hide(host.parentElement && host.parentElement !== document.body ? outerBox(host) : host);
      }
    };
    // Aviso dentro de um quadro (iframe) do próprio site que cobre a tela.
    const scanFrames = () => {
      const frames = document.getElementsByTagName('iframe');
      for (let i = 0; i < frames.length; i++) {
        const f = frames[i];
        // Primeiro o tamanho: roda na folga, com a página já montada, e medir não custa quase nada. Olhar dentro de um
        // quadro do mesmo site obriga o motor a preparar JavaScript nele (mais de 1 ms por quadro, quase sempre à toa).
        const r = f.getBoundingClientRect();
        if (r.width * r.height < innerWidth * innerHeight * 0.25) continue;
        let doc = null;
        try { doc = frameDoc ? frameDoc.call(f) : f.contentDocument; } catch (e) {}
        if (!doc || !doc.body || f.closest('[' + HID + ']')) continue;
        if (doc.querySelector(FC) || isNag(doc.body)) hide(f);
      }
    };
    // Véu escuro que sobrou sozinho: a janela que ele escurecia sumiu (aviso escondido pelo Akauan ou pelas regras
    // das listas), mas o fundo continua cobrindo a página. Procura só perto da raiz (até 4 níveis, onde os sites
    // põem essas camadas) e só esconde camada fixa, cobrindo a tela, escurecida ou desfocada, sem nada visível
    // dentro, e sem uma janela de verdade aberta por cima (aí o véu é dela e fica).
    let centerHit; // o que está no meio da tela (uma consulta por varredura, só se algum candidato chegar lá)
    // (Do mais barato ao mais caro: primeiro o que vem do estilo já calculado; o tamanho na tela e o texto à
    //  vista obrigam o navegador a montar a página, e só são pedidos a quem passou pelo resto.)
    const isVeil = (el) => {
      const cs = getComputedStyle(el);
      if (cs.position !== 'fixed' || cs.display === 'none' || cs.visibility === 'hidden' || parseFloat(cs.opacity) === 0) return false;
      const m = /rgba?\(([^)]+)\)/.exec(cs.backgroundColor || '');
      const parts = m ? m[1].split(',') : [];
      const alpha = parts.length > 3 ? parseFloat(parts[3]) : parts.length ? 1 : 0;
      const blur = cs.backdropFilter && cs.backdropFilter !== 'none';
      if (!blur && !(alpha >= 0.15 && alpha < 0.97)) return false; // transparente demais, ou tela sólida (não é véu)
      const r = el.getBoundingClientRect();
      if (r.width < innerWidth * 0.9 || r.height < innerHeight * 0.8) return false;
      if (el.getElementsByTagName('*').length > 40) return false;  // é uma estrutura, não uma camada
      // Tem conteúdo à vista? Sem texto nenhum, nem precisa perguntar o que aparece.
      if (/\S/.test(el.textContent || '') && (el.innerText || '').trim().length > 0) return false;
      // Janela de verdade aberta por cima? O que está no meio da tela fica dentro de outra camada fixa.
      if (centerHit === undefined) centerHit = document.elementFromPoint(innerWidth / 2, innerHeight / 2);
      const hit = centerHit;
      if (hit && hit !== el && !el.contains(hit)) {
        for (let p = hit; p && p !== document.body; p = p.parentElement)
          if (p !== el && getComputedStyle(p).position === 'fixed') return false;
      }
      return true;
    };
    const sweepVeils = () => {
      if (!document.body) return;
      const seen = [];
      let level = [document.body];
      for (let d = 0; d < 4 && level.length && seen.length < 600; d++) {
        const next = [];
        for (const p of level)
          for (const c of p.children) {
            if (c.hasAttribute(HID) || SKIPTXT[c.nodeName] || c.tagName === 'IFRAME') continue;
            seen.push(c);
            next.push(c);
          }
        level = next;
      }
      let found = false;
      centerHit = undefined;
      for (const el of seen) {
        if (!isVeil(el)) continue;
        centerHit = undefined; // um véu escondido muda o que está no meio da tela
        el.setAttribute(HID, '');
        try { el.style.setProperty('display', 'none', 'important'); } catch (e) {}
        found = true;
      }
      if (found) unlock(); // a rolagem costuma vir travada junto
    };
    // "quick": pelos nomes já coletados. Um nome que o site trocou depois, no mesmo elemento, só a outra acha: elas se alternam.
    const sweep = (quick, building) => {
      if (!antiOn || !document.body) return;
      if (quick && tokensOn && pendingRoots.length) flushTokens();
      scanNag(document.body, quick);
      scanShadows();
      if (building) return; // (nenhum aviso apareceu ainda: não há véu que tenha sobrado, e os quadros estão vazios)
      scanFrames();
      sweepVeils();
    };
    if (antiOn) {
      // As varreduras atrasadas só rodam se a página ganhou conteúdo desde a última (elementos ou texto
      // fora de estilos e scripts) e se a aba está à vista; aba escondida confere quando voltar.
      let nagDirty = false, nagPending = false, turn = 0;
      // Na folga do navegador (nunca disputando um quadro com a rolagem ou o vídeo); no máximo 1 s depois.
      const idle = (fn) => (window.requestIdleCallback ? requestIdleCallback(fn, { timeout: 1000 }) : setTimeout(fn, 0));
      const lazySweep = () => {
        if (document.visibilityState === 'hidden') { nagPending = true; return; }
        if (!nagDirty) return;
        nagDirty = false;
        const quick = turn++ % 2 === 1;
        idle(() => sweep(quick));
      };
      document.addEventListener('visibilitychange', () => {
        if (nagPending && document.visibilityState === 'visible') { nagPending = false; lazySweep(); }
      });
      const fullSweep = (building) => { nagDirty = false; sweep(true, building); };
      let frameTimer = 0;
      // Aviso colocado direto na página (caso mais comum): confere na hora, antes de aparecer.
      watch('load', () => { nagDirty = true; });
      watch('node', (n, p) => {
        if (n.nodeType === 3) { if (!nagDirty && p && !SKIPTXT[p.nodeName]) nagDirty = true; return; }
        if (n.nodeType !== 1) return;
        nagDirty = true;
        if (!antiOn) return;
        // Quadro novo (antes do teste de filho direto da página, que é onde ele costuma entrar): uma conferência dos
        // quadros pouco depois, uma só para todos os que chegarem juntos (páginas de anúncio inserem dezenas).
        if (n.tagName === 'IFRAME') { if (!frameTimer) frameTimer = setTimeout(() => idle(() => { frameTimer = 0; if (antiOn) scanFrames(); }), 800); return; }
        if (p === document.body) { bodyChild(n); return; }
        // Os seletores do aviso só podem valer se o nome da classe ou do id tiver uma destas palavras, ou se o
        // elemento for um diálogo: uma expressão só descarta quase todo elemento, sem o avaliador de seletores.
        const cls = n.getAttribute('class'); // (classe e id testados à parte: sem montar um texto por elemento)
        if (((cls && BOX_HINT.test(cls)) || (n.id && BOX_HINT.test(n.id)) || n.tagName === 'DIALOG' || n.hasAttribute('role') || n.hasAttribute('aria-modal')) &&
            (n.matches(BOX) || n.matches(FC))) scanNag(n);
      });
      let shadowTimer = 0;
      onShadow = () => { if (!shadowTimer) shadowTimer = setTimeout(() => { shadowTimer = 0; scanShadows(); }, 400); };
      // Aviso que já estava escondido na página e o site só "liga" depois, ou que demora a aparecer.
      document.addEventListener('DOMContentLoaded', () => fullSweep(true), { once: true });
      // Na carga completa, a página já está à vista: a varredura espera a folga do navegador (a da montagem, acima,
      // continua na hora).
      addEventListener('load', () => { idle(() => fullSweep(false)); [2000, 6000, 12000, 20000, 30000].forEach((ms) => setTimeout(lazySweep, ms)); }, { once: true });
    }
  }
  });

  // ---------------------------------------------------------------------------
  // 11b. Idioma da página (o que ela declara no <html lang>): o Akauan mostra o "Traduzir" quando não é português.
  // Uma leitura de atributo por página.
  // ---------------------------------------------------------------------------
  if (isTop && /^https?:$/.test(location.protocol)) {
    whenShown(() => {
      const send = () => {
        const l = (document.documentElement && document.documentElement.getAttribute('lang') || '').trim();
        post({ type: 'lang', lang: l.slice(0, 20) });
      };
      if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', send, { once: true });
      else send();
    });
  }

  // ---------------------------------------------------------------------------
  // 12. Compras: na página de um produto, conta ao Akauan qual é o produto (pelos dados que a própria loja
  // publica para o Google), para o "Comparar preço". Só na página principal, duas olhadas rápidas depois de
  // carregar (e de novo quando o site troca de página sem recarregar). Nada fica observando a página, e nada
  // sai do computador sem um clique.
  // ---------------------------------------------------------------------------
  if (isTop && CFG.shop !== false && /^https?:$/.test(location.protocol)) {
    const SITE_TITLE = [
      [/(^|\.)amazon\.com(\.br)?$/, '#productTitle'],
    ];
    const gtinOf = (v) => { const g = String(v || '').replace(/\D/g, ''); return /^\d{8,14}$/.test(g) ? g : ''; };
    // Preço (para a memória de preços). "br": texto da tela, onde "1.899" é mil oitocentos e noventa e nove.
    const num = (v, br) => {
      if (typeof v === 'number') return isFinite(v) && v > 0 ? Math.round(v * 100) / 100 : 0;
      let t = String(v == null ? '' : v).replace(/[^\d.,]/g, '');
      if (!t) return 0;
      const c = t.lastIndexOf(','), d = t.lastIndexOf('.');
      if (c > d) t = t.replace(/\./g, '').replace(',', '.');        // 1.899,90
      else if (c >= 0) t = t.replace(/,/g, '');                      // 1,899.90
      else if (br && /^\d{1,3}(\.\d{3})+$/.test(t)) t = t.replace(/\./g, ''); // 1.899
      const n = parseFloat(t);
      return isFinite(n) && n > 0 ? Math.round(n * 100) / 100 : 0;
    };
    const offerPrice = (o) => {
      const list = Array.isArray(o.offers) ? o.offers : o.offers ? [o.offers] : [];
      for (let i = 0; i < list.length && i < 10; i++) {
        const f = list[i];
        if (!f || typeof f !== 'object') continue;
        let spec = f.priceSpecification;
        if (Array.isArray(spec)) spec = spec[0];
        const p = num(f.price != null ? f.price : f.lowPrice != null ? f.lowPrice : spec && spec.price, false);
        if (p) return { price: p, currency: String(f.priceCurrency || (spec && spec.priceCurrency) || '').toUpperCase().slice(0, 3) };
      }
      return null;
    };
    const SITE_PRICE = [
      [/(^|\.)amazon\.com(\.br)?$/, ['#corePrice_feature_div .a-price .a-offscreen', '#corePriceDisplay_desktop_feature_div .a-price .a-offscreen',
        '#apex_desktop .a-price .a-offscreen', '#priceblock_dealprice', '#priceblock_ourprice']],
    ];
    const pagePrice = () => {
      for (const [re, sels] of SITE_PRICE) {
        if (!re.test(location.hostname)) continue;
        for (const sel of sels) {
          const el = document.querySelector(sel);
          const tx = el ? el.textContent || '' : '';
          const p = num(tx, true);
          if (p) return { price: p, currency: /R\$/.test(tx) ? 'BRL' : /US\$|^\s*\$/.test(tx) ? 'USD' : '' };
        }
      }
      const md = document.querySelector('[itemtype$="schema.org/Product"] [itemprop="price"],[itemtype$="schema.org/Offer"] [itemprop="price"]');
      if (md) {
        const p = num(md.getAttribute('content') || md.textContent, !md.getAttribute('content'));
        const cur = document.querySelector('[itemprop="priceCurrency"]');
        if (p) return { price: p, currency: cur ? String(cur.getAttribute('content') || cur.textContent || '').trim().toUpperCase().slice(0, 3) : '' };
      }
      const mp = document.querySelector('meta[property="product:price:amount"],meta[property="og:price:amount"]');
      if (mp) {
        const p = num(mp.getAttribute('content'), false);
        const mc = document.querySelector('meta[property="product:price:currency"],meta[property="og:price:currency"]');
        if (p) return { price: p, currency: mc ? String(mc.getAttribute('content') || '').toUpperCase().slice(0, 3) : '' };
      }
      return null;
    };
    const product = () => {
      const scripts = document.querySelectorAll('script[type="application/ld+json"]');
      for (let i = 0; i < scripts.length && i < 30; i++) {
        // Só interpreta o bloco que fala de produto (os de site, organização e trilha de navegação, a maioria, nem são lidos).
        const raw = scripts[i].textContent;
        if (!raw || raw.indexOf('Product') < 0) continue;
        let data;
        try { data = JSON.parse(raw); } catch (e) { continue; }
        const stack = [data];
        for (let guard = 0; stack.length && guard < 300; guard++) {
          const o = stack.pop();
          if (!o || typeof o !== 'object') continue;
          if (Array.isArray(o)) { for (let k = 0; k < o.length && k < 50; k++) stack.push(o[k]); continue; }
          const t = o['@type'];
          if ((t === 'Product' || (Array.isArray(t) && t.indexOf('Product') >= 0)) && typeof o.name === 'string' && o.name.trim()) {
            return { name: o.name.trim().slice(0, 150), gtin: gtinOf(o.gtin13 || o.gtin || o.gtin12 || o.gtin14 || o.gtin8 || o.isbn), offer: offerPrice(o) };
          }
          if (o['@graph']) stack.push(o['@graph']);
          if (o.mainEntity) stack.push(o.mainEntity);
        }
      }
      // Lojas grandes que não publicam esses dados (a Amazon, por exemplo): o título fica num lugar fixo.
      for (const [re, sel] of SITE_TITLE) {
        if (!re.test(location.hostname)) continue;
        const el = document.querySelector(sel);
        const name = el ? (el.textContent || '').replace(/\s+/g, ' ').trim() : '';
        if (name) return { name: name.slice(0, 150), gtin: '' };
      }
      const md = document.querySelector('[itemtype$="schema.org/Product"],[itemtype$="schema.org/Product/"]');
      if (md) {
        const nm = md.querySelector('[itemprop="name"]');
        const g = md.querySelector('[itemprop^="gtin"]');
        const name = nm ? (nm.getAttribute('content') || nm.textContent || '').trim() : '';
        if (name) return { name: name.slice(0, 150), gtin: g ? gtinOf(g.getAttribute('content') || g.textContent) : '' };
      }
      // Página marcada como produto para redes sociais (og:type = product).
      const og = document.querySelector('meta[property="og:type"]');
      if (og && /product/i.test(og.getAttribute('content') || '')) {
        const t = document.querySelector('meta[property="og:title"]');
        const name = t ? (t.getAttribute('content') || '').trim() : '';
        if (name) return { name: name.slice(0, 150), gtin: '' };
      }
      return null;
    };
    const storeName = () => {
      const m = document.querySelector('meta[property="og:site_name"]');
      let n = m ? (m.getAttribute('content') || '').split(/\s[|–—-]\s|:/)[0].trim() : '';
      if (!n || n.length > 40) n = location.hostname.replace(/^www\d?\./, '');
      return n;
    };
    let lastShop = '', shopTimer = 0;
    const lookShop = () => {
      try {
        const p = product();
        if (!p) return;
        const msg = { type: 'shop', url: location.href, store: storeName(), product: p.name, gtin: p.gtin };
        // Preço: o dos dados da loja; senão, o da tela (Amazon) ou das marcações da página.
        const pr = (p.offer && p.offer.price ? p.offer : null) || pagePrice();
        if (pr && pr.price) {
          msg.price = pr.price;
          msg.currency = pr.currency || (/(^|\.)[^.]+\.br$/.test(location.hostname) ? 'BRL' : '');
        }
        const k = msg.url + '|' + msg.product + '|' + (msg.price || '');
        if (k === lastShop) return;
        lastShop = k;
        post(msg);
      } catch (e) {}
    };
    const scheduleShop = () => {
      clearTimeout(shopTimer);
      shopTimer = setTimeout(() => { lookShop(); shopTimer = setTimeout(lookShop, 3500); }, 1500);
    };
    whenShown(() => {
      // Os dados do produto já estão no HTML: não espera o "load", que em lojas pesadas pode demorar muito.
      if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', scheduleShop, { once: true });
      else scheduleShop();
      addEventListener('load', () => setTimeout(lookShop, 1000), { once: true });
      // Lojas que trocam de página sem recarregar (de um produto para outro) ou que reescrevem o endereço
      // (tirar os parâmetros do link de afiliado, por exemplo).
      try {
        if (window.navigation) {
          navigation.addEventListener('navigatesuccess', scheduleShop);
          navigation.addEventListener('currententrychange', scheduleShop);
        }
      } catch (e) {}
    });
  }

  // ---------------------------------------------------------------------------
  // Dados específicos do site (regras cosméticas, elementos escondidos, velocidade).
  // ---------------------------------------------------------------------------
  try {
    if (WV) {
      const gHead = 'g ' + nonce + ' ';
      WV.on('message', (ev) => {
        const d = ev.data;
        // Regras genéricas: texto simples, "g nonce css" (a resposta às classes e ids que a página mandou).
        if (typeof d === 'string') { if (d.startsWith(gHead) && d.length > gHead.length) addGenericCss(d.slice(gHead.length)); return; }
        if (!d || d.nonce !== nonce) return;
        if (d.type === 'generic') { if (d.css) addGenericCss(d.css); return; }
        // Pedidos do Akauan (menu e diagnóstico). Antes chegavam chamando window.__pluma, que a página também alcançava.
        if (d.type === 'cmd') {
          if (d.cmd === 'toggleShow') P.toggleShow();
          else if (d.cmd === 'hideLastContext') P.hideLastContext();
          else if (d.cmd === 'startPicker') P.startPicker();
          else if (d.cmd === 'diag') {
            let text;
            try { text = String(P.diag()); } catch (e) { text = 'erro: ' + (e && e.message); }
            post({ type: 'diag', id: d.id, text: text.slice(0, 50000) });
          }
          return;
        }
        if (d.type !== 'site') return;
        siteGot = true;
        if (d.blocking === false) { stopTokens(); antiOn = false; }
        else if (d.generic === false) stopTokens(); // site com regras genéricas desligadas pelas listas: nada a pedir
        else if (d.rescan && tokensOn) { seenTokens.clear(); seenClassAttr.clear(); queueRoot(document.documentElement); } // listas novas: confere tudo de novo
        cosmeticStyle.textContent = d.css || '';
        userStyle.textContent = (d.hidden || []).map((s) => s + '{display:none!important}').join('\n') + '\n';
        if (typeof d.speed === 'number' && d.speed > 0) speed.rate = d.speed;
      });
    }
  } catch (e) {}
  // Liga o observador único com tudo o que as seções pediram.
  if (W.root.length || W.node.length || W.text.length || W.batch.length) {
    const roots = W.root, nodes = W.node, text = W.text, batch = W.batch, load = W.load;
    let building = document.readyState === 'loading';
    if (building) document.addEventListener('readystatechange', () => {
      if (!building) return;
      building = false;
      for (let k = 0; k < load.length; k++) load[k](true);
    });
    new MutationObserver((muts) => {
      if (building) for (let k = 0; k < load.length; k++) load[k](false);
      else {
        // Quem está dentro de outro pedaço que chegou no mesmo lote já foi visto com ele.
        const lot = muts.length > 1 ? new Set() : null;
        for (let i = 0; i < muts.length; i++) {
          const m = muts[i];
          if (m.type === 'childList') {
            const a = m.addedNodes;
            for (let j = 0; j < a.length; j++) {
              const nd = a[j];
              if (!nd.isConnected) continue; // entrou e já saiu no mesmo lote: nada a conferir
              const p = nd.parentNode;
              if (!lot || !lot.has(p)) for (let k = 0; k < roots.length; k++) roots[k](nd);
              if (lot && nd.nodeType === 1) lot.add(nd);
              for (let k = 0; k < nodes.length; k++) nodes[k](nd, p);
            }
          } else for (let k = 0; k < text.length; k++) text[k](m.target);
        }
      }
      for (let k = 0; k < batch.length; k++) batch[k]();
      // O site apagou os estilos do Akauan (alguns refazem o <head> inteiro): coloca de volta.
      if (!wordStyle.isConnected && document.documentElement) {
        const parent = document.head || document.documentElement;
        allStyles.forEach((st) => { if (!st.isConnected) parent.appendChild(st); });
        try {
          const sh = genericStyle.sheet;
          if (sh && sh.cssRules.length < genericOk) genericStyle.textContent = genericRules.join('\n');
        } catch (e) {}
      }
    }).observe(document, W.opts);
  }

  // Diagnóstico (menu ⋯ > Mais ferramentas > Diagnóstico desta página).
  let helloSent = false, siteGot = false;
  // Como a página chegou: pré-montada no clique, voltou da memória, ou recarregada (e por quê).
  const arrival = () => {
    let nav = null;
    try { nav = performance.getEntriesByType('navigation')[0] || null; } catch (e) {}
    const parts = [];
    if (P.bfRestores) parts.push('voltou da memória, instantânea (' + P.bfRestores + 'x)');
    if (nav && nav.activationStart > 0) parts.push('pré-montada no clique (apareceu ' + Math.round(nav.activationStart) + ' ms depois de começar a montar)');
    if (nav && nav.type === 'back_forward') {
      const why = [];
      const walk = (n, depth) => {
        if (!n || depth > 4 || why.length > 12) return;
        for (const r of n.reasons || []) {
          let x = typeof r === 'string' ? r : r && r.reason;
          if (x === 'masked') x = 'masked (o motor não revela)';
          if (x && why.indexOf(x) < 0) why.push(x);
        }
        for (const c of n.children || []) walk(c, depth + 1);
      };
      try { walk(nav.notRestoredReasons, 0); } catch (e) {}
      parts.push('veio do Voltar mas foi RECARREGADA' + (why.length ? ' · motivos: ' + why.join(', ') : nav.notRestoredReasons === undefined ? ' · motor não informa o motivo' : ' · sem motivo informado'));
    }
    if (!parts.length) parts.push(nav ? 'normal (' + nav.type + ')' : 'normal');
    return parts.join(' · ');
  };
  P.diag = () => {
    const st = (x) => (x.isConnected ? (x.disabled ? 'desligado' : x.textContent.length + ' car.') : 'FORA DA PÁGINA');
    let gen = '?';
    try { gen = genericStyle.sheet ? genericStyle.sheet.cssRules.length + ' regras' : st(genericStyle); } catch (e) {}
    const fc = document.querySelector('.fc-ab-root');
    return [
      'estilos: palavras ' + st(wordStyle) + ' · do site ' + st(cosmeticStyle) + ' · seus ' + st(userStyle) + ' · genéricos ' + gen,
      'remover avisos de bloqueador: ' + (antiOn ? 'ligado' : 'DESLIGADO') + ' · classes/ids: ' + (tokensOn ? 'ligado' : 'desligado'),
      'comunicação com o Akauan: apresentação ' + (helloSent ? 'enviada' : 'NÃO enviada') + ' · regras do site ' + (siteGot ? 'recebidas' : 'NÃO recebidas') +
        ' · motor visível para a página: ' + (window.chrome && window.chrome.webview ? 'SIM' : 'não'),
      'aviso do Google (fc-ab-root): ' + (fc ? 'presente · marcado ' + fc.hasAttribute(HID) + ' · display ' + getComputedStyle(fc).display + ' · style="' + (fc.getAttribute('style') || '') + '"' : 'ausente'),
      'googletag carregado de verdade: ' + !!(window.googletag && window.googletag.apiReady),
      ...(P.yt ? ['anúncios do YouTube: ' + (P.yt ?
        'ligado · tirados dos dados ' + P.yt.pruned + ' · acelerados ' + P.yt.ads + ' · pulados ' + P.yt.skipped +
        ' · avisos removidos ' + P.yt.popups + ' · "Enfrentando interrupções?" escondidos ' + P.yt.toasts +
        (P.yt.toastAt ? ' (em ' + P.yt.toastAt + ')' : '') + ' · procuras ' + P.yt.scans + (P.yt.errors ? ' · erros ' + P.yt.errors : '') : 'DESLIGADO (Configurações ou bloqueio do site)')] : []),
      ...(/(^|\.)youtube\.com$/.test(location.hostname) ? ['YouTube mais leve: ' + (P.ytLite ? 'ligado · chaves internas ' +
        (P.ytLite.seen ? 'encontradas (desligadas ' + P.ytLite.applied + ')' : 'NÃO encontradas') : 'desligado'),
        'formato do vídeo agora: ' + (() => { try { const s = document.querySelector('#movie_player').getStatsForNerds(); return (s && s.codecs) || 'sem vídeo'; } catch (e) { return 'sem vídeo'; } })()] : []),
      'bloqueio de AV1: ' + (CFG.blockAv1 ? 'ligado' : 'desligado'),
      (P.cardDiag ? P.cardDiag() : 'cartões: desligado nesta página'),
      'chegada desta página: ' + arrival(),
      'golpes: comandos barrados na área de transferência ' + (P.clipBlocked || 0) +
        (CFG.private ? ' · alertas em série barrados ' + (P.dialogsBlocked || 0) : ''),
      'erros: ' + (P.errors.length ? P.errors.join(' | ') : 'nenhum'),
    ].join('\n');
  };

  if (/^https?:$/.test(location.protocol)) {
    helloSent = true;
    if (isTop) post({ type: 'hello', nonce });
    queueRoot(document.documentElement || document);
    // Garantia: se o Akauan não respondeu (motor que só conversa pelo endereço público), devolve o
    // "chrome.webview" à página e se apresenta de novo. Os quadros internos nunca recebem resposta.
    // Daí em diante a página também consegue mandar mensagens (e ler o código das respostas): a apresentação avisa
    // ("exposed"), e o Akauan passa a ignorar os avisos desta página (Pix, área de transferência, compras...).
    if (isTop && WV) whenShown(() => setTimeout(() => {
      if (siteGot) return;
      exposed = true;
      WV.restore();
      post({ type: 'hello', nonce, exposed });
    }, 8000));
  }

  // Voltar instantâneo: a página voltou inteira da memória (sem recarregar). O Akauan pode ter aberto outra
  // página nesse meio-tempo; ela se reapresenta para receber regras novas das listas.
  addEventListener('pageshow', (e) => {
    if (!e.persisted) return;
    P.bfRestores = (P.bfRestores || 0) + 1;
    if (isTop) post({ type: 'hello', nonce, exposed });
  });
})();
