// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Windows.Forms;

namespace Pluma
{
    /// <summary>
    /// Duas (ou mais) contas do mesmo site ao mesmo tempo: dois WhatsApp, dois Gmail, dois Instagram, cada um numa aba,
    /// inclusive lado a lado na tela dividida. Uma "aba de outra conta" usa um perfil do motor só dela (Conta 2, 3 ou
    /// 4): cookies e logins separados da conta principal e guardados no disco, então o login continua lá ao reabrir o
    /// Akauan. A aba mostra uma bolinha colorida com o número da conta; links abertos a partir dela ficam na mesma conta.
    /// Peso: o mesmo de uma aba comum (o motor é um só; cada perfil só tem os próprios cookies e cache).
    /// O que não acompanha: extensões e senhas salvas são da conta principal. O bloqueio de anúncios vale: as regras
    /// do motor são instaladas também no perfil da conta (bloco abaixo), com o Akauan bloqueando até passarem no teste.
    /// </summary>
    partial class MainForm
    {
        static string AccountName(string id) => id == null ? L.T("Conta principal") : L.T("Conta ") + id;

        /// <summary>Menu da aba: abrir o mesmo site com outra conta (numa aba ou lado a lado).</summary>
        void AddAccountItems(ContextMenuStrip menu, BrowserTab tab)
        {
            if (_private || tab.Account == BrowserTab.PdfAccount) return;
            string url = null;
            try { url = tab.ReaderOf ?? tab.View?.CoreWebView2?.Source ?? tab.Url; } catch { url = tab.Url; }
            bool web = Url.IsWeb(url);
            var sub = new ToolStripMenuItem(web ? L.T("Abrir este site com outra conta") : L.T("Nova aba com outra conta")) { ForeColor = _theme.Text };
            void Add(string text, Action a)
            {
                var it = new ToolStripMenuItem(text) { ForeColor = _theme.Text };
                it.Click += (s, e) => a();
                sub.DropDownItems.Add(it);
            }
            var ids = new System.Collections.Generic.List<string>();
            if (tab.Account != null) ids.Add(null);
            foreach (var a in BrowserTab.Accounts) if (a != tab.Account) ids.Add(a);
            foreach (var id in ids)
            {
                var acc = id;
                Add(AccountName(acc), () => _ = NewTab(web ? url : null, true, tab, acc));
                if (web) Add(AccountName(acc) + L.T(", lado a lado"), async () => { await Activate(tab); await SplitNew(url, acc); });
            }
            if (sub.DropDown is ToolStripDropDownMenu dd) { dd.ShowImageMargin = false; dd.Renderer = _menuRenderer; dd.BackColor = _theme.Toolbar; }
            menu.Items.Add(sub);
        }
    }
}

namespace Pluma
{
    /// <summary>
    /// Bloqueio dentro do motor também nas abas de outra conta e na janela anônima. As regras do motor são uma extensão
    /// do perfil principal; nos outros perfis, cada pedido passava pelo Akauan (mais CPU). Aqui: nas contas 2 a 4 a
    /// mesma extensão é instalada no perfil da conta; na anônima (onde não dá para instalar) só se confere se o motor
    /// aplica a do perfil principal. Em qualquer caso, o motor só assume depois de passar no mesmo teste da janela
    /// normal (um pedido de teste que só as regras bloqueiam). Se não passar, fica o bloqueio do Akauan, como antes.
    /// </summary>
    partial class MainForm
    {
        sealed class AltEngine
        {
            public string Stamp;        // regras com que este perfil foi preparado
            public bool Installed, Active, Failed, Busy;
            public int Tries;
        }

        static readonly System.Collections.Generic.Dictionary<string, AltEngine> AltEngines =
            new System.Collections.Generic.Dictionary<string, AltEngine>(StringComparer.Ordinal);

        /// <summary>O perfil da aba, se não for o principal: "priv" (janela anônima) ou o número da conta.</summary>
        string AltKey(BrowserTab t) => _private ? "priv" : t.Account;

        /// <summary>O motor bloqueia sozinho nesta aba (o Akauan não precisa ver cada pedido)?</summary>
        /// <summary>Motor reaberto (QuickPark.cs): os testes de bloqueio dos outros perfis precisam ser refeitos.</summary>
        static void ResetAltEngines() => AltEngines.Clear();

        bool EngineHandles(BrowserTab t)
        {
            var key = AltKey(t);
            if (key == null) return _engine.Active;
            var main = _root._engine;
            return main.Active && main.InstalledStamp != null && AltEngines.TryGetValue(key, out var a) && a.Active && a.Stamp == main.InstalledStamp;
        }

        static string AltMark(string key) => System.IO.Path.Combine(Paths.Root, "extensao-bloqueio.instalada.conta" + key);

        /// <summary>Página carregada numa aba de outro perfil: prepara (instala) ou testa o bloqueio do motor nele.</summary>
        async System.Threading.Tasks.Task AltEngineStepAsync(BrowserTab tab)
        {
            var key = AltKey(tab);
            var main = _root._engine;
            var stamp = main.InstalledStamp;
            if (key == null || key == BrowserTab.PdfAccount || !_cfg.EngineBlocking || !main.Active || stamp == null) return;
            if (!AltEngines.TryGetValue(key, out var a)) AltEngines[key] = a = new AltEngine();
            if (a.Busy) return;
            if (a.Stamp == stamp && (a.Active || a.Failed || a.Tries >= 4)) return; // já decidido para estas regras
            var core = tab.View?.CoreWebView2;
            if (core == null) return;
            a.Busy = true;
            try
            {
                if (a.Stamp != stamp)
                {
                    // Regras novas: o Akauan reassume neste perfil até o motor passar no teste com elas.
                    bool was = a.Active;
                    a.Stamp = stamp; a.Active = false; a.Failed = false; a.Installed = false; a.Tries = 0;
                    if (was) ApplyEngineMode();
                }
                if (!a.Installed)
                {
                    if (key == "priv") a.Installed = true; // nada a instalar: vale (ou não) a extensão do perfil principal
                    else
                    {
                        bool present = false;
                        try { present = System.IO.File.ReadAllText(AltMark(key)).Trim() == stamp; } catch { }
                        var list = await core.Profile.GetBrowserExtensionsAsync();
                        var mine = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Where(list, x => x.Name == EngineBlock.ExtensionName));
                        if (!(present && mine.Count == 1 && mine[0].IsEnabled))
                        {
                            foreach (var x in mine) { try { await x.RemoveAsync(); } catch { } }
                            await core.Profile.AddBrowserExtensionAsync(EngineBlock.Folder);
                            try { System.IO.File.WriteAllText(AltMark(key), stamp); } catch { }
                            a.Installed = true;
                            Log.Write("Bloqueio no motor: regras instaladas na conta " + key);
                            return; // o teste fica para a próxima página (o motor precisa de um instante para carregar as regras)
                        }
                        a.Installed = true;
                    }
                }
                var ok = await EngineBlock.TestAsync(core);
                if (a.Stamp != stamp) return; // as regras mudaram durante o teste
                if (ok == null) { a.Tries++; return; }
                a.Active = ok.Value;
                a.Failed = !ok.Value;
                Log.Write("Bloqueio no motor (" + (key == "priv" ? "janela anônima" : "conta " + key) + "): " + (ok.Value ? "ativo" : "o motor não bloqueia neste perfil; segue o bloqueio do Akauan"));
                if (ok.Value) ApplyEngineMode();
            }
            catch (Exception ex) { a.Failed = true; Log.Write("Bloqueio no motor (outro perfil): " + ex.Message); }
            finally { a.Busy = false; }
        }

        /// <summary>Para o diagnóstico: como está o bloqueio do motor no perfil desta aba.</summary>
        string AltEngineStatus(BrowserTab t)
        {
            var key = AltKey(t);
            if (key == null) return null;
            if (!_root._engine.Active) return L.T("à espera do perfil principal (") + _root._engine.Status + ")";
            if (!AltEngines.TryGetValue(key, out var a) || a.Stamp != _root._engine.InstalledStamp) return L.T("ainda não testado neste perfil");
            return a.Active ? L.T("ativo neste perfil: o motor bloqueia sozinho")
                 : a.Failed ? L.T("o motor não bloqueia neste perfil; quem bloqueia é o Akauan")
                 : a.Installed ? L.T("regras instaladas; teste na próxima página") : L.T("ainda não testado neste perfil");
        }
    }
}
