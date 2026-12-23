// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Generic;
using System;
using System.Drawing;
using Microsoft.Web.WebView2.WinForms;

namespace Pluma
{
    /// <summary>
    /// Uma aba. Pode estar em três estados:
    ///  - viva (View != null, rodando);
    ///  - congelada (View != null, IsSuspended): CPU zero, memória mantida, volta instantânea;
    ///  - descartada (View == null): só título e endereço, recarrega ao ser aberta.
    /// </summary>
    sealed class BrowserTab
    {
        public WebView2 View;
        /// <summary>Outra conta (Accounts.cs): "2", "3" ou "4". null: a conta principal.</summary>
        public string Account;
        /// <summary>Perfil do editor de PDF (PdfEditor.cs): sem logins e sem extensões. Não é uma conta que se escolha.</summary>
        public const string PdfAccount = "pdf";
        public static readonly string[] Accounts = { "2", "3", "4" };
        public static string ValidAccount(string a) => Array.IndexOf(Accounts, a) >= 0 ? a : null;
        public static Color AccountColor(string a) =>
            a == "2" ? Color.FromArgb(0x1e, 0x9e, 0x57) : a == "3" ? Color.FromArgb(0xe0, 0x7b, 0x12) : Color.FromArgb(0x8e, 0x5b, 0xd6);
        public string Url = "about:blank";
        public string Title = L.T("Nova aba");
        /// <summary>Título novo ainda não passado ao histórico (espera ficar parado: ver OnTitleChanged).</summary>
        public string HistTitle, HistUrl;
        public DateTime HistTitleAt;
        public Image Favicon;
        public string FaviconUri;
        // Modo leitura: endereço da página original (null = fora do modo leitura).
        public string ReaderOf, ReaderHost;
        public bool ReaderPending;             // endereço do ícone atual (para não decodificar o mesmo de novo)
        public bool Loading;
        public bool FilterOn;
        public string AgentNonce;
        // Compras (seção 12 do agent.js): o que a página atual informou.
        public string ShopUrl, ShopStore, ShopProduct, ShopGtin;
        public string ShopKey = "";        // produto na memória de preços (PriceMemory.cs)
        public PriceNote PriceNote;         // o que a memória tem a dizer sobre o preço de hoje
        // Tradução: idioma que a página declara; endereço que a pessoa quis ver no original (não traduz sozinho).
        public string PageLang = "", TrSkipUrl;
        /// <summary>Ordem de criação do motor desta aba (as extensões numeram as abas na mesma ordem).</summary>
        public long ViewSeq;
        /// <summary>Número da aba para as extensões (ExtHost.cs) e a identidade dela no motor (null: ainda não perguntada).</summary>
        public readonly int ExtKey = ++_extKeys;
        public string ExtTarget;
        public bool ExtAnnounced;
        static int _extKeys;
        public bool HelloSinceNav;             // o script do Akauan se apresentou depois da última navegação
        /// <summary>
        /// A página atual recebeu de volta o "chrome.webview" (o Akauan não respondeu a tempo): ela também consegue
        /// mandar mensagens. Até a próxima navegação, os avisos que chegam dela são ignorados.
        /// </summary>
        public bool AgentExposed;
        // Diagnóstico pedido ao script da página (resposta por mensagem).
        public int DiagId;
        public System.Threading.Tasks.TaskCompletionSource<string> DiagWait;
        // Site da lista de malware barrado nesta aba: endereço, regra e o site liberado uma vez ("abrir mesmo assim").
        public string MalwareUrl, MalwareRule, MalwareAllowHost;
        // Para o diagnóstico: últimos sites bloqueados e últimos scripts de outros sites que passaram.
        public readonly Queue<string> RecentBlocked = new Queue<string>();
        public readonly Queue<string> RecentAllowedScripts = new Queue<string>();
        public readonly Queue<string> RecentRules = new Queue<string>();   // regras de endereço que bloquearam (diagnóstico)
        // Proteções (Guard.cs)
        public DateTime LastClickAt;            // último clique na página (janela anônima)
        public bool LastClickLink;              // ...foi num link?
        public string LastClickHref = "";       // ...para onde o link leva
        public DateTime PopupAt;                // esta aba abriu (ou tentou abrir) um pop-up
        public BrowserTab PopupFrom;            // esta aba nasceu como pop-up daquela
        /// <summary>Aberta por uma página (login, pagamento): em branco até o endereço dela responder.</summary>
        public bool OpenedByPage;
        public DateTime PopupFromAt;
        public bool PopupWasBlank;              // ...em branco (o endereço vem depois)
        public string AllowDownloadOnce;        // "baixar mesmo assim"
        public bool MemLow;                     // o motor foi avisado de que esta aba está parada (gasta menos memória)
        public readonly HashSet<string> PaySeen = new HashSet<string>(); // Pix e boletos já avisados nesta aba
        public static void Remember(Queue<string> q, string host)
        {
            if (q.Contains(host)) return;
            q.Enqueue(host);
            while (q.Count > 25) q.Dequeue();
        }             // código da página atual (para mandar regras novas depois)                 // os pedidos de rede passam pelo bloqueador?
        public string PageHost = "";
        public string PendingNavigationUri;
        public string LastCleanedUrl;          // último endereço limpo (evita laço se o site insistir no parâmetro)
        public DateTime LastCleanedAt;
        public ulong NavigationId;             // a última navegação que começou (só o fim dela conta)
        public string OwnUri;                  // endereço que o próprio Akauan mandou abrir (digitado, favorito, outro programa)
        public ulong OwnNavigationId;          // a navegação dele; as outras quem pediu foi a página
        public string CleanUri;                // endereço limpo que a página foi mandada abrir no lugar do que ela pediu
        public ulong CanceledNavigationId;     // navegação trocada pelo endereço limpo (o fim dela não conta)
        public readonly List<string> AgentScriptIds = new List<string>(); // sempre um só (ver InstallAgent)
        public int AgentGen;
        public bool AgentStale;                // o script registrado é de uma configuração anterior (troca em andamento)
        public int NotificationsDenied;        // pedidos de notificação sem clique, negados em silêncio
        public int BlockedCount;
        public bool BlockingOff;
        public bool Protected; // site protegido: o Akauan não interfere
        public readonly CardPage Card = new CardPage(); // cartões na página atual (CardsUi.cs)
        public bool IsPdf;                                // a página é um PDF no leitor do motor (PdfEditor.cs)
        public readonly System.Collections.Generic.List<string> BlockedPopups = new System.Collections.Generic.List<string>();
        public bool TypedNavigation; // a navegação atual veio da barra de endereço
        public bool TitleFiltered;
        public DateTime LastActive = DateTime.Now;
        public bool Creating;

        public bool IsDiscarded => View == null;
        public bool IsSuspended
        {
            get
            {
                try { return View?.CoreWebView2 != null && View.CoreWebView2.IsSuspended; }
                catch { return false; }
            }
        }
        public bool IsSleeping => IsDiscarded || IsSuspended;

        public string DisplayTitle
        {
            get
            {
                if (TitleFiltered) return Url.SiteKeyOrEmpty();
                if (!string.IsNullOrWhiteSpace(Title)) return Title;
                var u = Pluma.Url.Display(Url);
                return u.Length > 0 ? u : L.T("Nova aba");
            }
        }
    }

    static class StringExt
    {
        public static string SiteKeyOrEmpty(this string url)
        {
            var h = Url.SiteKey(Url.Host(url));
            return h.Length > 0 ? h : L.T("Nova aba");
        }
    }
}
