chrome.runtime.sendMessage({ pagina: location.href }).catch(() => {}); chrome.runtime.onMessage.addListener((m, s, r) => { if (m === 'oi') r('oi de ' + location.host); });
