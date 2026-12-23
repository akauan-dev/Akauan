// Página de site dentro do painel, falando com a extensão (como o claude.ai no painel do Claude).
if (location.search.includes('painel')) chrome.runtime.sendMessage('pmjmiiddcmpmnpeldfhofeeaeojemdgg', { externo: 1 }, () => void chrome.runtime.lastError);
