chrome.runtime.onMessage.addListener((m, s, r) => { if (m === 'fora') r('fora ok'); });
