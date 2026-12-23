// Teste de compatibilidade: cada linha experimenta uma função do Chrome como uma extensão comum faria.
const SITE = 'https://example.com/';
const rows = [], $ = (i) => document.getElementById(i);
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const bg = (m) => chrome.runtime.sendMessage(m);
const must = (c, d) => { if (!c) throw new Error(d || 'resultado inesperado'); };
async function until(f, ms = 5000) { const end = Date.now() + ms; for (;;) { const v = await f(); if (v) return v; if (Date.now() > end) return null; await sleep(150); } }
const seen = async (f, ms) => until(async () => (await bg('log')).log.find(f), ms);

async function t(name, f, ms = 12000) {
  let ok = true, detail = '';
  const t0 = performance.now();
  try { const r = await Promise.race([f(), sleep(ms).then(() => { throw new Error('não respondeu em ' + ms / 1000 + ' s'); })]); detail = r === undefined ? '' : typeof r === 'string' ? r : JSON.stringify(r); }
  catch (e) { ok = false; detail = String((e && e.message) || e); }
  rows.push({ name, ok, detail, ms: Math.round(performance.now() - t0) });
  const tr = document.createElement('tr'), a = document.createElement('td'), b = document.createElement('td'), d = document.createElement('div');
  a.textContent = ok ? 'ok' : 'falhou'; a.className = ok ? 'ok' : 'nao'; b.textContent = name; d.className = 'det'; d.textContent = detail.slice(0, 300);
  b.append(d); tr.append(a, b); $('t').append(tr);
}

(async () => {
  let me, tab;
  await t('Parte de fundo responde', async () => { const r = await until(async () => { const x = await bg('log').catch(() => null); return x && x.boot.menu ? x : null; }); must(r, 'sem resposta ou sem menu'); return r.boot; });
  await t('Aba atual (página)', async () => { me = await chrome.tabs.getCurrent(); must(me && me.id, 'sem aba'); const [a] = await chrome.tabs.query({ active: true, currentWindow: true }); must(a.id === me.id, 'a ativa é ' + a.id + ', eu sou ' + me.id); must(a.url === location.href, a.url); return 'aba ' + a.id; });
  await t('Aba atual (parte de fundo)', async () => { const [a] = await bg('abas'); must(a && a.id === me.id, JSON.stringify(a)); });
  await t('Abrir aba em segundo plano', async () => { await bg('limpar'); tab = await chrome.tabs.create({ url: SITE, active: false }); must(tab.id && tab.id !== me.id, JSON.stringify(tab)); must(!tab.active, 'abriu na frente'); return 'aba ' + tab.id; });
  await t('Aviso de página carregada', async () => { const e = await seen((x) => x[0] === 'onUpdated' && x[1] === tab.id && x[2].status === 'complete', 10000); must(e, 'onUpdated não chegou'); });
  await t('Mensagem para a página', async () => { const r = await until(() => chrome.tabs.sendMessage(tab.id, 'oi').catch(() => null), 6000); must(r && r.startsWith('oi de'), String(r)); return r; });
  await t('Mensagem da página para a parte de fundo', async () => { const e = await seen((x) => x[0] === 'pagina'); must(e && e[1] === tab.id, JSON.stringify(e)); });
  await t('Injetar código na página (scripting)', async () => { const [r] = await chrome.scripting.executeScript({ target: { tabId: tab.id }, func: () => document.location.href }); must(r.result.startsWith('http'), JSON.stringify(r)); return r.result; });
  await t('Injetar CSS', async () => { await chrome.scripting.insertCSS({ target: { tabId: tab.id }, css: 'body{outline:3px solid red}' }); const [r] = await chrome.scripting.executeScript({ target: { tabId: tab.id }, func: () => getComputedStyle(document.body).outlineStyle }); must(r.result === 'solid', r.result); });
  await t('Mostrar uma aba e receber o aviso', async () => { await chrome.tabs.update(tab.id, { active: true }); const e = await seen((x) => x[0] === 'onActivated' && x[1] === tab.id); must(e, 'onActivated não chegou'); const [a] = await chrome.tabs.query({ active: true, currentWindow: true }); must(a.id === tab.id, 'ativa: ' + a.id); });
  await t('Fotografar a página', async () => { await sleep(700); const u = await chrome.tabs.captureVisibleTab({ format: 'png' }); must(u.startsWith('data:image/png') && u.length > 1000, u.slice(0, 60)); return Math.round(u.length / 1024) + ' KB'; });
  await t('Mudar o endereço e recarregar', async () => { await chrome.tabs.update(tab.id, { url: SITE + '?teste=2' }); must(await until(async () => { const x = await chrome.tabs.get(tab.id); return x.url.includes('teste=2') && x.status === 'complete'; }, 8000), 'não navegou'); await chrome.tabs.reload(tab.id); });
  await t('Zoom', async () => { await chrome.tabs.setZoom(tab.id, 1.5); const z = await chrome.tabs.getZoom(tab.id); await chrome.tabs.setZoom(tab.id, 1); must(Math.abs(z - 1.5) < 0.01, z); });
  await t('Voltar ao relatório', async () => { await chrome.tabs.update(me.id, { active: true }); });
  await t('Contador no ícone', async () => { await chrome.action.setBadgeText({ text: '7' }); await chrome.action.setBadgeBackgroundColor({ color: '#0b57d0' }); must((await chrome.action.getBadgeText({})) === '7'); await sleep(900); await chrome.action.setBadgeText({ text: '' }); return 'um "7" azul apareceu por um instante no ícone?'; });
  await t('Trocar o ícone', async () => { const c = new OffscreenCanvas(32, 32), x = c.getContext('2d'); x.fillStyle = '#1a7f37'; x.fillRect(0, 0, 32, 32); await chrome.action.setIcon({ imageData: x.getImageData(0, 0, 32, 32) }); await sleep(600); await chrome.action.setIcon({ path: 'icone.png' }); });
  await t('Menu do botão direito', async () => { const id = 'extra' + Date.now(); await new Promise((r, n) => chrome.contextMenus.create({ id, title: 'extra', contexts: ['link'] }, () => (chrome.runtime.lastError ? n(new Error(chrome.runtime.lastError.message)) : r()))); await chrome.contextMenus.remove(id); const dup = await new Promise((r) => chrome.contextMenus.create({ id: 'teste-raiz', title: 'x' }, () => r(chrome.runtime.lastError && chrome.runtime.lastError.message))); must(/duplicate/.test(dup), 'repetido: ' + dup); });
  await t('Janela à parte', async () => { await bg('limpar'); const w = await chrome.windows.create({ url: 'janelinha.html', type: 'popup', width: 360, height: 300 }); must(w.id > 1 && w.tabs[0].id, JSON.stringify(w)); must((await chrome.windows.getAll()).some((x) => x.id === w.id), 'não aparece na lista'); await sleep(900); await chrome.windows.remove(w.id); must(await seen((x) => x[0] === 'windows.onRemoved' && x[1] === w.id), 'sem aviso ao fechar'); });
  await t('Aba nova vazia', async () => { const x = await chrome.tabs.create({ url: 'chrome://newtab/', active: false }); const y = await chrome.tabs.create({ active: false }); const ok = x.id && y.id && x.id !== y.id; await chrome.tabs.remove([x.id, y.id]); must(ok, JSON.stringify(x)); const e = await chrome.tabs.create({ url: 'chrome://settings/' }).catch((z) => z.message); must(/Invalid url/.test(e), 'abriu tela interna: ' + e); });
  await t('Painel lateral', async () => { await chrome.sidePanel.setOptions({ path: 'painel.html', enabled: true }); await chrome.sidePanel.open({ windowId: me.windowId }); await sleep(1200); return 'um painel apareceu à direita?'; });
  await t('Painel reconhecido como painel (mensagem)', async () => { const e = await seen((x) => x[0] === 'painel'); must(e && e[1], JSON.stringify(e)); });
  await t('Painel reconhecido como painel (conexão)', async () => { const e = await seen((x) => x[0] === 'porta'); must(e && e[1], JSON.stringify(e)); must(await seen((x) => x[0] === 'porta-diz' && x[1] === 'cedo'), 'perdeu a 1ª mensagem'); must(await seen((x) => x[0] === 'porta-diz' && x[1] === 'volta ida'), 'não voltou'); });
  await t('Site dentro do painel fala com a extensão', async () => { const e = await seen((x) => x[0] === 'externo', 8000); must(e, 'a mensagem não chegou'); must(e[1], 'veio como aba: ' + e[2]); });
  await t('Painel não se vê como aba', async () => { const e = await seen((x) => x[0] === 'painel-atual'); must(e && e[1], JSON.stringify(e)); const c = await chrome.runtime.getContexts({ contextTypes: ['SIDE_PANEL'] }); must(c.length === 1 && c[0].tabId === -1, JSON.stringify(c)); });
  await t('Fechar o painel', async () => { await chrome.sidePanel.close({ windowId: me.windowId }); });
  await t('Telas (system.display)', async () => { const d = await chrome.system.display.getInfo(); must(d[0].bounds.width > 0, JSON.stringify(d)); return d.length + ' tela(s)'; });
  await t('Programa do computador ausente', async () => { const m = await new Promise((r) => { const p = chrome.runtime.connectNative('akauan.nao.existe'); p.onDisconnect.addListener(() => r((chrome.runtime.lastError || {}).message || 'sem motivo')); }); return m; });
  await t('Aviso (notifications)', async () => { const id = await chrome.notifications.create({ type: 'basic', iconUrl: 'icone.png', title: 'Teste', message: 'Aviso do teste' }); must(id in (await chrome.notifications.getAll())); await sleep(700); must(await chrome.notifications.clear(id)); });
  await t('Grupos de abas', async () => { const g = await chrome.tabs.group({ tabIds: [tab.id] }); await chrome.tabGroups.update(g, { title: 'Teste', color: 'blue' }); must((await chrome.tabGroups.get(g)).title === 'Teste'); must((await chrome.tabs.get(tab.id)).groupId === g); await chrome.tabs.ungroup(tab.id); });
  await t('Fechar aba e receber o aviso', async () => { await chrome.tabs.remove(tab.id); must(await seen((x) => x[0] === 'onRemoved' && x[1] === tab.id), 'onRemoved não chegou'); });
  await t('Endereço de login (identity)', async () => { const u = chrome.identity.getRedirectURL('x'); must(u === 'https://' + chrome.runtime.id + '.chromiumapp.org/x', u); });
  await t('Atalhos', async () => { const c = await chrome.commands.getAll(); must(c.some((x) => x.name === 'teste' && x.shortcut), JSON.stringify(c)); });
  // Daqui em diante, funções que são do próprio motor.
  await t('Motor: guardar dados (storage)', async () => { await chrome.storage.local.set({ a: 1 }); must((await chrome.storage.local.get('a')).a === 1); await chrome.storage.session.set({ b: 2 }); await chrome.storage.sync.set({ c: 3 }); });
  await t('Motor: avisos de navegação', async () => { const l = (await bg('log')).log; return { webNavigation: l.some((x) => x[0] === 'webNavigation'), webRequest: l.some((x) => x[0] === 'webRequest') }; });
  await t('Motor: webNavigation e webRequest com o número certo da aba', async () => { await bg('limpar'); const x = await chrome.tabs.create({ url: SITE + '?nav', active: false }); const a = await seen((e) => e[0] === 'webNavigation' && e[1] === x.id), b = await seen((e) => e[0] === 'webRequest' && e[1] === x.id, 1500); await chrome.tabs.remove(x.id); must(a && b, 'webNavigation: ' + !!a + ', webRequest: ' + !!b); });
  await t('Motor: regras de bloqueio (declarativeNetRequest)', async () => { await chrome.declarativeNetRequest.updateSessionRules({ removeRuleIds: [1], addRules: [{ id: 1, action: { type: 'block' }, condition: { urlFilter: 'nao-existe-teste', resourceTypes: ['image'] } }] }); must((await chrome.declarativeNetRequest.getSessionRules()).length === 1); });
  await t('Motor: cookies', async () => { await chrome.cookies.set({ url: SITE, name: 'teste', value: '1' }); const c = await chrome.cookies.get({ url: SITE, name: 'teste' }); await chrome.cookies.remove({ url: SITE, name: 'teste' }); must(c && c.value === '1'); });
  await t('Motor: alarmes', async () => { await chrome.alarms.create('teste', { delayInMinutes: 10 }); must(await chrome.alarms.get('teste')); await chrome.alarms.clear('teste'); });
  await t('Motor: página de apoio escondida (offscreen)', async () => { await chrome.offscreen.createDocument({ url: 'fora.html', reasons: ['DOM_PARSER'], justification: 'teste' }); const r = await until(() => bg('fora').catch(() => null), 3000); await chrome.offscreen.closeDocument(); must(r === 'fora ok', String(r)); });
  await t('Motor: depurador (debugger)', async () => { const x = await chrome.tabs.create({ url: SITE, active: false }); try { await chrome.debugger.attach({ tabId: x.id }, '1.3'); const r = await chrome.debugger.sendCommand({ tabId: x.id }, 'Runtime.evaluate', { expression: '1+1' }); await chrome.debugger.detach({ tabId: x.id }); must(r.result.value === 2, JSON.stringify(r)); } finally { await chrome.tabs.remove(x.id); } });
  await t('Scripts de usuário (userScripts)', async () => {
    const id = 'prova' + Date.now(), got = new Promise((r) => chrome.runtime.onUserScriptMessage.addListener(function f(m, s, reply) { if (m && m.id === id) { chrome.runtime.onUserScriptMessage.removeListener(f); reply('certo'); r(m); } }));
    let x;
    try {
      await chrome.userScripts.register([{ id, matches: ['https://example.com/*'], js: [{ code: 'chrome.runtime.sendMessage({ id: ' + JSON.stringify(id) + ', u: location.href }).then((r) => { document.title = r; });' }] },
        { id: id + 'p', world: 'MAIN', runAt: 'document_start', matches: ['https://example.com/*'], js: [{ code: 'window.provaScript = 5;' }] }]);
      x = await chrome.tabs.create({ url: 'https://example.com/?scripts', active: false });
      const m = await got; await new Promise((r) => setTimeout(r, 200));
      const [v] = await chrome.scripting.executeScript({ target: { tabId: x.id }, world: 'MAIN', func: () => window.provaScript + document.title });
      must(v.result === '5certo', JSON.stringify(v.result));
      return m.u;
    } finally { await chrome.userScripts.unregister({ ids: [id, id + 'p'] }).catch(() => {}); if (x) await chrome.tabs.remove(x.id).catch(() => {}); }
  }, 12000);
  for (const [ns, f] of [['downloads', () => chrome.downloads.search({ limit: 1 })], ['bookmarks', () => chrome.bookmarks.getTree()], ['history', () => chrome.history.search({ text: '', maxResults: 1 })]])
    await t('Motor: ' + ns, async () => { const r = await f(); return Array.isArray(r) ? r.length + ' itens' : r; }, 4000);

  const bad = rows.filter((r) => !r.ok).length;
  $('resumo').textContent = (rows.length - bad) + ' de ' + rows.length + ' passaram' + (bad ? '. Copie o relatório e mande para quem cuida do Akauan.' : '.') + ' Ao fechar esta aba, o teste se desinstala.';
  const text = 'Teste de extensões do Akauan · ' + navigator.userAgent.replace(/^.*?(Chrome\/\S+)/, '$1') + '\n' + rows.map((r) => (r.ok ? 'ok     ' : 'FALHOU ') + r.name + ' (' + r.ms + ' ms)' + (r.detail ? ': ' + r.detail.slice(0, 400) : '')).join('\n');
  globalThis.relatorio = text;
  $('copiar').disabled = false;
  $('copiar').onclick = async () => { await navigator.clipboard.writeText(text).catch(() => { const a = document.createElement('textarea'); a.value = text; document.body.append(a); a.select(); document.execCommand('copy'); a.remove(); }); $('copiar').textContent = 'Copiado'; };
})();
