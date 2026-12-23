chrome.runtime.sendMessage({ painel: 1 }); const p = chrome.runtime.connect({ name: 'painel' }); p.onMessage.addListener((m) => p.postMessage('volta ' + m)); p.postMessage('cedo');
chrome.tabs.getCurrent().then((t) => chrome.runtime.sendMessage({ atual: t === undefined }));
