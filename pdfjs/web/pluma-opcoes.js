// Akauan: opções do editor de PDF (PDF.js) antes de ele começar.
document.addEventListener('webviewerloaded', () => {
  const o = window.PDFViewerApplicationOptions;
  if (!o) return;
  // Ao selecionar um texto, aparece o botão "Destacar" (marca-texto num clique), como no Edge.
  o.set('enableHighlightFloatingButton', true);
  // Programas dentro do PDF não rodam: foi por aí a última falha grave do PDF.js (CVE-2026-16633, já corrigida nesta
  // versão). Marcar, escrever, desenhar e preencher campos não dependem deles; só somas automáticas de formulário.
  o.set('enableScripting', false);
});
