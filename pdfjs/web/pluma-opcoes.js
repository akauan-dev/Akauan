// Akauan: opções do editor de PDF (PDF.js) antes de ele começar.
document.addEventListener('webviewerloaded', () => {
  const o = window.PDFViewerApplicationOptions;
  if (!o) return;
  // Ao selecionar um texto, aparece o botão "Destacar" (marca-texto num clique), como no Edge.
  o.set('enableHighlightFloatingButton', true);
});
