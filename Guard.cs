// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace Pluma
{
    /// <summary>
    /// Proteção contra os truques de sites de propaganda agressiva (comuns em sites adultos, de filmes piratas e de
    /// apostas). Quase ninguém é infectado só por abrir uma página: o motor se atualiza sozinho e roda isolado. O que
    /// pega as pessoas é um clique delas mesmas. Por isso o foco é nesses cliques:
    ///   · pop-ups de propaganda conhecida (regras $popup das listas), em qualquer janela;
    ///   · comando colado do "captcha" falso (agent.js, seção 0a), em qualquer janela;
    ///   · na janela anônima: pop-under no clique, troca da aba por outro site logo depois do pop-up (tab-under),
    ///     download de programa (pede confirmação) ou que começa sem clique, alertas em série e notificações.
    /// Tudo aqui só age quando o evento acontece (um clique, uma janela, um download): nada fica rodando.
    /// </summary>
    partial class MainForm
    {
        /// <summary>
        /// Sites que abrem janela de login ou de pagamento de verdade (Entrar com o Google, PayPal...). Na janela
        /// anônima, eles continuam abrindo mesmo quando o clique não foi num link.
        /// </summary>
        static readonly HashSet<string> TrustedPopupSites = new HashSet<string>(StringComparer.Ordinal)
        {
            "google.com", "microsoftonline.com", "live.com", "microsoft.com", "apple.com", "facebook.com", "x.com",
            "twitter.com", "github.com", "linkedin.com", "paypal.com", "mercadopago.com", "mercadopago.com.br",
            "mercadolivre.com.br", "stripe.com", "gov.br", "picpay.com", "pagseguro.com.br",
        };

        /// <summary>Arquivos que instalam ou executam alguma coisa (ou trazem isso dentro).</summary>
        static readonly HashSet<string> RiskyDownloads = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle", ".bat", ".cmd", ".com", ".scr", ".pif", ".cpl",
            ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".lnk", ".url", ".reg", ".msc", ".jar",
            ".iso", ".img", ".vhd", ".vhdx", ".apk", ".zip", ".rar", ".7z", ".cab",
        };

        /// <summary>
        /// Janela nova pedida pela página: é propaganda? Pela lista ($popup, em qualquer janela) ou, na anônima,
        /// pelo jeito (pop-under: abre outro site num clique que não foi num link para ele).
        /// </summary>
        bool BlockPopupAd(BrowserTab opener, CoreWebView2NewWindowRequestedEventArgs e)
        {
            if (ShownFree(opener)) return false;
            var uri = e.Uri ?? "";
            var rule = Url.IsWeb(uri) ? _filters.PopupRule(uri, ShownHost(opener)) : null;
            if (rule != null)
            {
                e.Handled = true;
                opener.PopupAt = DateTime.Now;
                opener.BlockedCount++;
                BrowserTab.Remember(opener.RecentRules, "pop-up: " + (rule.Length > 120 ? rule.Substring(0, 120) + "…" : rule));
                return true;
            }
            // Pop-up em branco (o endereço vem depois): abre, e é julgado no primeiro endereço de verdade
            // (PopupLandedOnAd). Login, pagamento e comprovante costumam abrir assim.
            bool blank = uri.Length == 0 || uri == "about:blank";
            if (!_private || !e.IsUserInitiated || blank || !IsPopunder(opener, uri)) return false;
            e.Handled = true;
            opener.PopupAt = DateTime.Now;
            // Vai para o aviso de pop-up bloqueado da barra, de onde dá para abrir mesmo assim.
            if (Url.IsWeb(uri) && !opener.BlockedPopups.Contains(uri))
            {
                opener.BlockedPopups.Add(uri);
                if (opener.BlockedPopups.Count > 5) opener.BlockedPopups.RemoveAt(0);
            }
            if (opener == _active) UpdatePopupIndicator();
            Log.Write("Anônima: pop-under bloqueado");
            return true;
        }

        /// <summary>O site, para o registro de erros. Da janela anônima, nada: o registro fica no disco.</summary>
        string Seen(string host) => _private ? "janela anônima" : host;

        bool IsPopunder(BrowserTab opener, string uri)
        {
            bool blank = uri.Length == 0 || uri == "about:blank"; // propaganda que só ganha endereço depois de aberta
            if (!blank && !Url.IsWeb(uri)) return false;
            var target = Url.Registrable(Url.Host(uri));
            if (!blank && target == Url.Registrable(ShownHost(opener))) return false;   // o próprio site
            if (!blank && TrustedPopupSites.Contains(target)) return false;            // login e pagamento
            // Clique num link para esse mesmo site, há pouco: é você abrindo o link em outra aba (Ctrl, botão do
            // meio ou link feito para abrir em aba nova).
            bool recent = (DateTime.Now - opener.LastClickAt).TotalSeconds < 15; // (o menu do botão direito pode demorar)
            if (recent && opener.LastClickLink && !blank && Url.Registrable(Url.Host(opener.LastClickHref)) == target) return false;
            return true;
        }

        /// <summary>
        /// Aba aberta como pop-up: se o primeiro endereço de verdade dela for propaganda conhecida (o pop-up nasceu
        /// em branco e só depois recebeu o endereço), ela fecha. Devolve true se cancelou.
        /// </summary>
        bool PopupLandedOnAd(BrowserTab tab, CoreWebView2NavigationStartingEventArgs e)
        {
            var from = tab.PopupFrom;
            if (from == null || !Url.IsWeb(e.Uri)) return false;
            tab.PopupFrom = null; // só o primeiro endereço
            if ((DateTime.Now - tab.PopupFromAt).TotalSeconds > 15 || ShownFree(from)) return false;
            var rule = _filters.PopupRule(e.Uri, ShownHost(from));
            bool popunder = rule == null && _private && tab.PopupWasBlank && IsPopunder(from, e.Uri);
            if (rule == null && !popunder) return false;
            e.Cancel = true;
            from.PopupAt = DateTime.Now;
            // Pop-under barrado: vai para o aviso de pop-up da barra, de onde dá para abrir mesmo assim.
            if (popunder && !from.BlockedPopups.Contains(e.Uri))
            {
                from.BlockedPopups.Add(e.Uri);
                if (from.BlockedPopups.Count > 5) from.BlockedPopups.RemoveAt(0);
            }
            if (rule != null) BrowserTab.Remember(from.RecentRules, "pop-up: " + (rule.Length > 120 ? rule.Substring(0, 120) + "…" : rule));
            Log.Write("Pop-up de propaganda fechado (" + Seen(Url.Host(e.Uri)) + ")");
            BeginInvoke((Action)(() => { if (_tabs.Contains(tab)) CloseTab(tab); if (_tabs.Contains(from)) { _ = Activate(from); if (from == _active) UpdatePopupIndicator(); } }));
            return true;
        }

        /// <summary>
        /// Janela anônima: logo depois de um pop-up (aberto ou barrado), a aba de onde ele veio tenta ir sozinha para
        /// outro site (tab-under: o vídeo fica no pop-up e a sua aba vira propaganda ou golpe). Devolve true se barrou.
        /// </summary>
        bool BlockTabUnder(BrowserTab tab, CoreWebView2NavigationStartingEventArgs e)
        {
            var here = _private ? ShownHost(tab) : "";
            if (!_private || e.IsUserInitiated || here.Length == 0 || ShownFree(tab)) return false;
            if ((DateTime.Now - tab.PopupAt).TotalSeconds > 4 || !Url.IsWeb(e.Uri)) return false;
            if (Url.Registrable(Url.Host(e.Uri)) == Url.Registrable(here)) return false;
            e.Cancel = true;
            Log.Write("Anônima: troca da aba por outro site barrada");
            if (tab == _active)
                ShowNotice(L.T("O Akauan impediu que esta aba fosse trocada por outro site logo depois de um pop-up (truque de propaganda)."), 8,
                    (L.T("Entendi"), null));
            return true;
        }

        /// <summary>
        /// Janela anônima: download de programa (ou de arquivo compactado) pede confirmação; download que começa sem
        /// você ter clicado na página é barrado.
        /// </summary>
        void OnPrivateDownload(BrowserTab tab, CoreWebView2DownloadStartingEventArgs e)
        {
            string uri = "", name = "";
            try { uri = e.DownloadOperation.Uri ?? ""; name = Path.GetFileName(e.ResultFilePath ?? ""); } catch { }
            if (uri.Length > 0 && tab.AllowDownloadOnce == uri) { tab.AllowDownloadOnce = null; return; }
            if (ShownFree(tab)) return;
            var ext = Path.GetExtension(name);
            var site = Url.Host(tab.View?.CoreWebView2?.Source ?? "");
            bool clicked = (DateTime.Now - tab.LastClickAt).TotalSeconds < 15 || tab.TypedNavigation;
            if (!clicked)
            {
                e.Cancel = true;
                Log.Write("Anônima: download sem clique barrado");
                bool again = Url.IsWeb(uri);
                if (tab == _active)
                    ShowNotice(L.T("Download barrado: \"") + name + L.T("\" começou sem você clicar em nada nesta página."), 15,
                        again ? new[] { (L.T("Baixar mesmo assim"), (Action)(() => { tab.AllowDownloadOnce = uri; NavigateCore(tab, uri); })), (L.T("Agora não"), (Action)null) }
                              : new[] { (L.T("Entendi"), (Action)null) });
                return;
            }
            if (!RiskyDownloads.Contains(ext ?? "")) return;
            var deferral = e.GetDeferral();
            BeginInvoke((Action)(() =>
            {
                try
                {
                    var answer = MessageBox.Show(this,
                        (new[] { ".zip", ".rar", ".7z", ".cab", ".iso", ".img" }.Contains((ext ?? "").ToLowerInvariant()) ? L.T("Este site quer baixar um arquivo compactado:") : L.T("Este site quer baixar um programa:")) +
                        "\n\n" + name + (site.Length > 0 ? L.T("\n(em ") + site + ")" : "") +
                        L.T("\n\nVídeos e fotos não precisam de programa nenhum para abrir. \"Atualize o seu player\", \"instale o codec\" e ") +
                        L.T("\"seu computador está infectado\" são golpes conhecidos.\n\nBaixar mesmo assim?"),
                        Channel.Name + L.T(" · janela anônima"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                    if (answer != DialogResult.Yes) { e.Cancel = true; Log.Write("Anônima: download recusado"); }
                }
                catch (Exception ex) { Log.Write("Download: " + ex.Message); e.Cancel = true; }
                finally { deferral.Complete(); }
            }));
        }

        /// <summary>Mensagens das proteções que vêm da página (agent.js, seção 0).</summary>
        void OnGuardMessage(BrowserTab tab, string type, Dictionary<string, object> m)
        {
            switch (type)
            {
                case "click":
                {
                    if (!_private) return;
                    tab.LastClickAt = DateTime.Now;
                    tab.LastClickLink = m.TryGetValue("link", out var l) && l is bool b && b;
                    tab.LastClickHref = m.TryGetValue("href", out var h) && h is string hs && hs.Length < 2100 ? hs : "";
                    return;
                }
                case "clip":
                {
                    var text = m.TryGetValue("text", out var t) && t is string ts ? ts : "";
                    if (text.Length == 0) return;
                    Log.Write("Comando barrado na área de transferência (" + Seen(ShownHost(tab)) + ")");
                    if (tab != _active) return;
                    ShowNotice(L.T("Bloqueado: este site tentou colocar um comando do Windows na sua área de transferência. Se ele pediu ") +
                               L.T("para você apertar Win+R (ou Win+X) e colar alguma coisa, é golpe: não cole nada."), 30,
                        (L.T("Entendi"), null),
                        (L.T("Copiar mesmo assim"), () => { try { Clipboard.SetText(text); } catch { } }));
                    return;
                }
                case "dialogs":
                {
                    if (!_private || tab != _active) return;
                    ShowNotice(L.T("Esta página tentou abrir vários alertas seguidos, truque das páginas de \"vírus detectado\". ") +
                               L.T("Os próximos foram bloqueados. Não ligue para nenhum número nem instale nada."), 30,
                        (L.T("Fechar esta aba"), () => CloseTab(tab)),
                        (L.T("Entendi"), null));
                    return;
                }
            }
        }
    }
}
