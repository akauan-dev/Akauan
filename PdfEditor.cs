// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace Pluma
{
    /// <summary>
    /// Editor de PDF: o leitor de PDF do motor (WebView2) vem com marca-texto, desenho e texto desligados pela
    /// Microsoft. O Akauan traz o PDF.js (o leitor de PDF do Firefox, da Mozilla, licença Apache 2.0), que marca
    /// texto, escreve por cima, desenha e põe imagem, e salva um PDF de verdade com tudo isso.
    /// O editor e o arquivo são servidos pelo próprio Akauan num endereço interno (https://pdf.akauan/), sem
    /// internet: nada sai do computador. Só carrega quando você pede ("Editar este PDF").
    /// </summary>
    partial class MainForm
    {
        const string PdfHost = "https://pdf.akauan/";
        // A mesma regra da página do editor (viewer.html), também no cabeçalho: uma versão nova do PDF.js não a leva embora.
        const string PdfCsp = "default-src 'none'; script-src 'self' 'wasm-unsafe-eval'; worker-src 'self' blob:; style-src 'self'; img-src 'self' blob: data:; media-src blob:; font-src 'self' data:; connect-src 'self' blob: data:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        static string PdfJsDir => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pdfjs");
        static readonly Dictionary<string, (byte[] data, string name)> PdfDocs = new Dictionary<string, (byte[], string)>();
        const long MaxPdf = 300L * 1024 * 1024, MaxPdfMemory = 200L * 1024 * 1024;

        /// <summary>Lê um PDF do disco, com limite: o arquivo inteiro fica na memória, e o editor faz a cópia dele.</summary>
        static byte[] ReadPdf(string path)
        {
            if (new FileInfo(path).Length > MaxPdf) throw new IOException(L.T("o PDF tem mais de 300 MB"));
            return File.ReadAllBytes(path);
        }

        static readonly List<string> PdfDocOrder = new List<string>();
        static readonly HashSet<string> PrivatePdfIds = new HashSet<string>(StringComparer.Ordinal); // abertos pela janela anônima

        /// <summary>A última janela anônima fechou: os PDFs que ela abriu no editor saem da memória.</summary>
        static void ForgetPrivatePdfs()
        {
            lock (PdfDocs)
            {
                foreach (var id in PrivatePdfIds) { PdfDocs.Remove(id); PdfDocOrder.Remove(id); }
                PrivatePdfIds.Clear();
            }
        }

        static bool IsPdfEditorUrl(string url) => (url ?? "").StartsWith(PdfHost, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// A aba do editor atende o endereço interno dele. Só ela: com um filtro ligado, por menor que seja, o motor confere cada
        /// pedido de rede da aba antes de deixar passar, e nas outras isso seria à toa.
        /// </summary>
        void HookPdfEditor(BrowserTab tab, CoreWebView2 core)
        {
            if (tab.Account == BrowserTab.PdfAccount || (_private && IsPdfEditorUrl(tab.Url)))
            {
                try
                {
                    core.AddWebResourceRequestedFilter(PdfHost + "*", CoreWebView2WebResourceContext.All);
                    core.WebResourceRequested += (s, e) => OnPdfEditorRequest(tab, s as CoreWebView2, e);
                }
                catch (Exception ex) { Log.Write("Editor de PDF (endereço interno): " + ex.Message); }
                core.NavigationStarting += (s, e) =>
                {
                    if (tab.Account != BrowserTab.PdfAccount || IsPdfEditorUrl(e.Uri) || !Url.IsWeb(e.Uri)) return;
                    e.Cancel = true;
                    var u = e.Uri;
                    BeginInvoke((Action)(() => _ = NewTab(u, true, tab)));
                };
            }
            core.NavigationStarting += (s, e) => { if (tab.IsPdf) { tab.IsPdf = false; if (tab == _active) UpdateToolbar(); } };
        }

        void OnPdfEditorRequest(BrowserTab tab, CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e)
        {
            string uri = e.Request.Uri ?? "";
            if (!IsPdfEditorUrl(uri) || _env == null) return;
            if (!_private && tab.Account != BrowserTab.PdfAccount) return; // só no perfil do editor, onde não há extensões
            // Só a aba do editor é atendida: a página do editor abrindo (navegação principal para pdf.akauan) e os arquivos
            // que ela pede. Antes, qualquer site conseguia carregar https://pdf.akauan/... (uma imagem, um script) e assim
            // descobrir que a pessoa usa o Akauan. Sem resposta, o pedido segue para a rede e falha como em qualquer
            // navegador (o endereço pdf.akauan não existe).
            string source = "";
            try { source = core?.Source ?? ""; } catch { }
            bool editor = IsPdfEditorUrl(source) ||
                          (e.ResourceContext == CoreWebView2WebResourceContext.Document && IsPdfEditorUrl(tab.PendingNavigationUri));
            if (!editor) return;
            try
            {
                var u = new Uri(uri);
                var path = Uri.UnescapeDataString(u.AbsolutePath).TrimStart('/');
                Stream body = null;
                string type = "application/octet-stream";
                if (path.StartsWith("doc/", StringComparison.Ordinal))
                {
                    // O PDF a editar: /doc/<id>/<nome>.pdf (guardado na memória quando você pediu para editar).
                    var id = path.Substring(4).Split('/')[0];
                    lock (PdfDocs)
                        if (PdfDocs.TryGetValue(id, out var d)) { body = new MemoryStream(d.data, false); type = "application/pdf"; }
                }
                else
                {
                    // Arquivos do PDF.js, só de dentro da pasta dele.
                    var root = Path.GetFullPath(PdfJsDir) + Path.DirectorySeparatorChar;
                    var file = Path.GetFullPath(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)));
                    if (file.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(file))
                    {
                        body = File.OpenRead(file);
                        type = ContentTypeOf(file);
                    }
                }
                e.Response = body == null
                    ? _env.CreateWebResourceResponse(null, 404, "Not Found", "Content-Type: text/plain")
                    : _env.CreateWebResourceResponse(body, 200, "OK", "Content-Type: " + type + "\r\nCache-Control: no-cache" + (type.StartsWith("text/html") ? "\r\nContent-Security-Policy: " + PdfCsp : "") + "\r\nX-Frame-Options: SAMEORIGIN\r\nX-Content-Type-Options: nosniff");
            }
            catch (Exception ex)
            {
                Log.Write("Editor de PDF (" + uri + "): " + ex.Message);
                try { e.Response = _env.CreateWebResourceResponse(null, 500, "Error", "Content-Type: text/plain"); } catch { }
            }
        }

        static string ContentTypeOf(string file)
        {
            switch (Path.GetExtension(file).ToLowerInvariant())
            {
                case ".html": return "text/html; charset=utf-8";
                case ".mjs": case ".js": return "text/javascript; charset=utf-8";
                case ".css": return "text/css; charset=utf-8";
                case ".json": return "application/json";
                case ".ftl": return "text/plain; charset=utf-8";
                case ".svg": return "image/svg+xml";
                case ".png": return "image/png";
                case ".gif": return "image/gif";
                case ".wasm": return "application/wasm";
                case ".ttf": return "font/ttf";
                case ".pdf": return "application/pdf";
                default: return "application/octet-stream";
            }
        }

        bool _pdfHintShown;

        /// <summary>
        /// Aviso na primeira vez que um PDF abre (a cada vez que o Akauan é aberto), até "Não mostrar mais": o lápis
        /// na barra edita o PDF, mas ninguém adivinha isso sozinho.
        /// </summary>
        void ShowPdfEditHint(BrowserTab tab)
        {
            if (_pdfHintShown || !_cfg.PdfEditHint || tab != _active) return;
            _pdfHintShown = true;
            ShowNotice(L.T("Dá para marcar texto e escrever neste PDF (depois, também pelo lápis na barra de ferramentas)."), 20,
                (L.T("Editar este PDF"), () => _ = EditPdfOfTab(tab)),
                (L.T("Agora não"), null),
                (L.T("Não mostrar mais"), () => { _cfg.PdfEditHint = false; ScheduleConfigSave(); }));
        }

        /// <summary>Guarda o PDF na memória e abre o editor numa aba nova, ao lado.</summary>
        void OpenPdfInEditor(byte[] data, string name, BrowserTab near)
        {
            if (!File.Exists(Path.Combine(PdfJsDir, "web", "viewer.html")))
            {
                MessageBox.Show(this, L.T("O editor de PDF não está na pasta do Akauan (falta a pasta \"pdfjs\"). Baixe o Akauan de novo."),
                    L.T("Akauan"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            name = SafePdfName(name);
            var id = Guid.NewGuid().ToString("N");
            lock (PdfDocs)
            {
                PdfDocs[id] = (data, name);
                PdfDocOrder.Add(id);
                if (_private) PrivatePdfIds.Add(id);
                // Só os últimos abertos ficam na memória (cada um pode ter dezenas de MB).
                while (PdfDocOrder.Count > 4 || (PdfDocOrder.Count > 1 && PdfDocs.Values.Sum(d => (long)d.data.Length) > MaxPdfMemory)) { PdfDocs.Remove(PdfDocOrder[0]); PrivatePdfIds.Remove(PdfDocOrder[0]); PdfDocOrder.RemoveAt(0); }
            }
            var file = "/doc/" + id + "/" + Uri.EscapeDataString(name);
            _ = NewTab(PdfHost + "web/viewer.html?file=" + Uri.EscapeDataString(file), true, near);
        }

        static string SafePdfName(string name)
        {
            name = (name ?? "").Trim();
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, ' ');
            if (name.Length > 120) name = name.Substring(0, 120);
            if (name.Length == 0) name = L.T("documento");
            if (!name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) name += ".pdf";
            return name;
        }

        /// <summary>"Editar este PDF": pega o arquivo da aba (com a sessão dela, para PDF de site com login) e abre no editor.</summary>
        async Task EditPdfOfTab(BrowserTab tab)
        {
            var core = tab?.View?.CoreWebView2;
            if (core == null) return;
            string src = core.Source ?? "";
            byte[] data = null;
            string why = "";
            try
            {
                if (src.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                    data = await Task.Run(() => ReadPdf(new Uri(src).LocalPath));
                else
                {
                    // Busca o próprio endereço da aba, de dentro dela: vão junto o login e os cookies do site.
                    // Até 50 MB: o arquivo volta em base64 pelo protocolo de depuração e é convertido duas vezes aqui (com
                    // 200 MB, o pico passava de 1 GB e esbarrava no limite de tamanho das mensagens). Maior: pelo disco.
                    const string js = @"(async () => {
  try {
    const r = await fetch(location.href, { credentials: 'include' });
    if (!r.ok) return 'ERRO:' + r.status;
    const b = new Uint8Array(await r.arrayBuffer());
    if (b.length > 50 * 1024 * 1024) return 'ERRO:grande';
    let s = '';
    for (let i = 0; i < b.length; i += 0x8000) s += String.fromCharCode.apply(null, b.subarray(i, i + 0x8000));
    return btoa(s);
  } catch (e) { return 'ERRO:' + e.message; }
})()";
                    var call = new Dictionary<string, object> { { "expression", js }, { "awaitPromise", true }, { "returnByValue", true } };
                    var res = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", Json.Of(call));
                    var text = await Task.Run(() =>
                    {
                        var ser = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                        var m = ser.DeserializeObject(res) as Dictionary<string, object>;
                        var r = m != null && m.TryGetValue("result", out var ro) ? ro as Dictionary<string, object> : null;
                        return r != null && r.TryGetValue("value", out var v) ? v as string : null;
                    });
                    if (text == null) why = L.T("a página não respondeu");
                    else if (text.StartsWith("ERRO:")) why = text.Substring(5) == "grande" ? L.T("o PDF tem mais de 50 MB") : L.T("o site recusou (") + text.Substring(5) + ")";
                    else data = await Task.Run(() => Convert.FromBase64String(text));
                }
            }
            catch (Exception ex) { why = ex.Message; }
            if (data != null && !(data.Length > 4 && data[0] == '%' && data[1] == 'P' && data[2] == 'D' && data[3] == 'F'))
            {
                data = null;
                why = L.T("o site não devolveu o PDF de novo (alguns sistemas geram o arquivo uma vez só)");
            }
            if (data == null)
            {
                Log.Write("Editar PDF: " + why);
                MessageBox.Show(this, L.T("Não consegui pegar este PDF para editar: ") + why + L.T(".\n\nSalve o PDF (botão de salvar do próprio leitor) e ") +
                    L.T("abra o arquivo salvo pelo clique direito no botão PDF > \"Editar um PDF do computador…\"."),
                    L.T("Akauan"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string name = "";
            try { name = Uri.UnescapeDataString(Path.GetFileName(new Uri(src).AbsolutePath)); } catch { }
            if (!name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) name = tab.Title ?? "";
            OpenPdfInEditor(data, name, tab);
        }

        /// <summary>Escolher um PDF do computador e abrir no editor.</summary>
        void EditPdfFromDisk()
        {
            using (var dlg = new OpenFileDialog { Filter = "PDF (*.pdf)|*.pdf", Title = L.T("Editar um PDF"), InitialDirectory = DownloadsFolder() })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try { OpenPdfInEditor(ReadPdf(dlg.FileName), Path.GetFileName(dlg.FileName), _active); }
                catch (Exception ex) { MessageBox.Show(this, L.T("Não deu para abrir o arquivo: ") + ex.Message, L.T("Akauan")); }
            }
        }
    }
}
