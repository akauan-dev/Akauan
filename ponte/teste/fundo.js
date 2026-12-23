// Parte de fundo do teste: guarda os avisos que chegam e responde à página do relatório.
const log = [];
const mark = (n, ...a) => { log.push([n, ...a]); if (log.length > 300) log.shift(); };
const boot = { onInstalled: null, tabsNoTopo: typeof chrome.tabs?.query, menuNoTopo: typeof chrome.contextMenus?.create };
chrome.runtime.onInstalled.addListener((d) => {
  boot.onInstalled = d.reason;
  chrome.contextMenus.create({ id: 'teste-raiz', title: 'Teste do Akauan', contexts: ['all'] }, () => { boot.menu = chrome.runtime.lastError ? chrome.runtime.lastError.message : 'ok'; });
  chrome.contextMenus.create({ id: 'teste-filho', parentId: 'teste-raiz', title: 'Item: "%s"', contexts: ['all'] });
});
chrome.tabs.onActivated.addListener((i) => mark('onActivated', i.tabId, i.windowId));
chrome.tabs.onUpdated.addListener((id, c, t) => mark('onUpdated', id, c, t.url));
chrome.tabs.onCreated.addListener((t) => mark('onCreated', t.id));
chrome.tabs.onRemoved.addListener((id) => mark('onRemoved', id));
chrome.windows.onRemoved.addListener((id) => mark('windows.onRemoved', id));
chrome.contextMenus.onClicked.addListener((i, t) => mark('menu', i.menuItemId, t && t.id));
chrome.commands.onCommand.addListener((c) => mark('atalho', c));
chrome.webNavigation.onCommitted.addListener((d) => { if (d.frameId === 0) mark('webNavigation', d.tabId, d.url); });
chrome.webRequest.onBeforeRequest.addListener((d) => { if (d.type === 'main_frame') mark('webRequest', d.tabId, d.url); }, { urls: ['<all_urls>'] });
chrome.runtime.onConnect.addListener((p) => { if (p.name !== 'painel') return; mark('porta', !p.sender.tab); p.onMessage.addListener((m) => mark('porta-diz', m)); p.postMessage('ida'); });
chrome.runtime.onMessageExternal.addListener((m, s, r) => { mark('externo', !s.tab, s.url); r(1); });
chrome.alarms.onAlarm.addListener((a) => mark('alarme', a.name));
chrome.runtime.onMessage.addListener((m, s, reply) => {
  if (m === 'log') { reply({ log, boot }); return; }
  if (m === 'limpar') { log.length = 0; reply(1); return; }
  if (m === 'abas') { chrome.tabs.query({ active: true, currentWindow: true }).then((t) => reply(t.map((x) => ({ id: x.id, url: x.url })))); return true; }
  if (m && m.painel) { mark('painel', !s.tab, s.url); return; }
  if (m && 'atual' in m) { mark('painel-atual', m.atual); return; }
  if (m && m.pagina) { mark('pagina', s.tab && s.tab.id); reply({ ok: 1 }); }
});
