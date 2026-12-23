// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace Pluma
{
    /// <summary>Um quadro (a página ou um iframe) que mostrou campos de cartão e pode receber o preenchimento.</summary>
    sealed class CardTarget
    {
        public CoreWebView2Frame Frame;   // null = a página principal
        public string Token, Origin;      // senha de uso único criada pelo próprio quadro
        public HashSet<string> Kinds = new HashSet<string>();
    }

    /// <summary>Cartão digitado na página, esperando a compra ser enviada para o Akauan oferecer guardar.</summary>
    sealed class SeenCard
    {
        public string Number, Name, Site;
        public int Month, Year;
        public DateTime At = DateTime.Now;
        public bool LeftPage;
    }

    /// <summary>Estado dos cartões numa aba (vale para a página atual).</summary>
    sealed class CardPage
    {
        public int Gen;                                    // muda a cada página nova
        public readonly List<CardTarget> Targets = new List<CardTarget>();
        public readonly HashSet<string> Offered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public SeenCard Seen;

        public void NewPage()
        {
            Gen++;
            Targets.Clear();
            UnwatchAll();
            Offered.Clear();
            if (Seen != null) Seen.LeftPage = true;
        }

        public void Forget(CoreWebView2Frame f)
        {
            Targets.RemoveAll(t => ReferenceEquals(t.Frame, f));
            Unwatch(f);
        }

        // Quadros que mostraram campo de cartão: só eles avisam quando trocam de página (aí o preenchimento não vai
        // para o documento novo). O aviso faz a navegação do quadro esperar a janela do Akauan responder: assinado em
        // todo quadro de todo site, como antes, era espera e ida e volta entre processos à toa em quase todos.
        readonly Dictionary<CoreWebView2Frame, EventHandler<CoreWebView2NavigationStartingEventArgs>> _watched =
            new Dictionary<CoreWebView2Frame, EventHandler<CoreWebView2NavigationStartingEventArgs>>();

        public void Watch(CoreWebView2Frame f)
        {
            if (f == null || _watched.ContainsKey(f)) return;
            EventHandler<CoreWebView2NavigationStartingEventArgs> h = (s, e) => Forget(f);
            try { f.NavigationStarting += h; _watched[f] = h; } catch { }
        }

        void Unwatch(CoreWebView2Frame f)
        {
            if (f == null || !_watched.TryGetValue(f, out var h)) return;
            _watched.Remove(f);
            try { f.NavigationStarting -= h; } catch { } // (quadro já destruído: nada a desfazer)
        }

        void UnwatchAll()
        {
            foreach (var f in _watched.Keys.ToList()) Unwatch(f);
        }
    }

    partial class MainForm
    {
        bool CardsOn => _cfg.CardFill || _cfg.CardSaveOffer;

        /// <summary>Liga os quadros internos da aba (os campos de cartão dos intermediadores ficam neles).</summary>
        void HookCards(BrowserTab tab, CoreWebView2 core)
        {
            // Sempre: além dos cartões, os quadros internos avisam de golpes (comando na área de transferência, Guard.cs).
            core.FrameCreated += (s, e) => HookCardFrame(tab, e.Frame, 0);
            core.NavigationStarting += (s, e) => tab.Card.NewPage();
            core.NavigationCompleted += (s, e) =>
            {
                // A compra foi enviada e a página mudou: hora de oferecer guardar o cartão digitado.
                if (tab.Card.Seen != null && tab.Card.Seen.LeftPage) OfferCardSave(tab);
            };
        }

        void HookCardFrame(BrowserTab tab, CoreWebView2Frame f, int depth)
        {
            try
            {
                f.WebMessageReceived += (s, e) => OnFrameMessage(tab, f, e);
                // (A troca de página do quadro só é acompanhada depois que ele mostra campo de cartão: CardPage.Watch.)
                f.Destroyed += (s, e) => tab.Card.Forget(f);
                if (depth < 2) f.FrameCreated += (s, e) => HookCardFrame(tab, e.Frame, depth + 1);
            }
            catch (Exception ex) { Log.Write("Quadro interno: " + ex.Message); }
        }

        void OnFrameMessage(BrowserTab tab, CoreWebView2Frame f, CoreWebView2WebMessageReceivedEventArgs e)
        {
            // Dos quadros internos só interessam as mensagens de cartão e as das proteções (clique e área de transferência).
            // (Texto simples, as classes e ids, não interessa aqui. Olhar o JSON evita o TryGetWebMessageAsString, que
            //  lançava uma exceção pelo COM em toda mensagem de objeto dos quadros.)
            string json;
            try { json = e.WebMessageAsJson; } catch { return; }
            if (json == null || json.Length == 0 || json[0] == '"' || json.Length > 24 * 1024 || Json.TooDeep(json, 4)) return;
            bool card = json.IndexOf("\"card\"", StringComparison.Ordinal) >= 0;
            if (!card && json.IndexOf("\"clip\"", StringComparison.Ordinal) < 0 && json.IndexOf("\"click\"", StringComparison.Ordinal) < 0 &&
                json.IndexOf("\"pay\"", StringComparison.Ordinal) < 0) return;
            if (card && json.Length > 4096) return;
            Dictionary<string, object> m;
            try { m = Json.Small.DeserializeObject(json) as Dictionary<string, object>; } catch { return; }
            // Sem a senha, quem fala é a página, por um quadro em branco dela: inventaria cliques, avisos e um campo de cartão.
            if (m == null || !HasKey(m) || !m.TryGetValue("type", out var t)) return;
            var type = t as string;
            if (type == "card") OnCardMessage(tab, f, e.Source, m);
            else if (type == "clip" || type == "click") OnGuardMessage(tab, type, m);
            else if (type == "pay") OnPayMessage(tab, m);
        }

        static string HttpsOrigin(string url)
        {
            if (!Uri.TryCreate(url ?? "", UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return null;
            return u.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
        }

        void OnCardMessage(BrowserTab tab, CoreWebView2Frame frame, string source, Dictionary<string, object> m)
        {
            if (!CardsOn || tab.Protected) return;
            // A página recebeu o canal com o Akauan de volta (o script dele não teve resposta a tempo): ela consegue inventar
            // um campo de cartão que ninguém vê e ler a resposta. Os quadros internos nunca o recebem de volta (e o de um quadro em branco não vale: HasKey).
            if (frame == null && tab.AgentExposed) return;
            var origin = HttpsOrigin(source);
            if (origin == null) return;
            string S(string k) => m.TryGetValue(k, out var v) && v is string x ? x : "";
            int I(string k) { try { return m.TryGetValue(k, out var v) && v != null ? Convert.ToInt32(v) : 0; } catch { return 0; } }
            var token = S("token");
            if (token.Length < 8 || token.Length > 64) return;
            var card = tab.Card;
            CardTarget Mine() => card.Targets.FirstOrDefault(x => ReferenceEquals(x.Frame, frame) && x.Token == token);

            switch (S("ev"))
            {
                case "here":
                case "focus":
                {
                    var kinds = m.TryGetValue("kinds", out var ko) && ko is System.Collections.IEnumerable ke
                        ? ke.OfType<string>().Where(k => k.Length < 10).Take(10) : Enumerable.Empty<string>();
                    card.Targets.RemoveAll(x => ReferenceEquals(x.Frame, frame)); // (o acompanhamento do quadro continua)
                    var tg = new CardTarget { Frame = frame, Token = token, Origin = origin };
                    foreach (var k in kinds) tg.Kinds.Add(k);
                    if (card.Targets.Count < 20)
                    {
                        card.Targets.Add(tg);
                        card.Watch(frame); // quadro: dali em diante, avisa se trocar de página
                    }
                    if (S("ev") == "focus") OfferCardFill(tab, origin);
                    break;
                }
                case "filled":
                    if (Mine() == null) return;
                    if (I("n") > 0 && tab == _active)
                        ShowNotice(L.T("Cartão preenchido. Digite o código de segurança (o Akauan não guarda esse código)."), 8);
                    break;
                case "seen":
                {
                    // Só de um quadro que mostrou campos de cartão visíveis (um anúncio não consegue empurrar um cartão).
                    if (Mine() == null || !_cfg.CardSaveOffer) return;
                    var number = Cards.Digits(S("number"));
                    if (!Cards.Valid(number)) return;
                    string top = "";
                    try { top = Url.Host(tab.View?.CoreWebView2?.Source ?? ""); } catch { }
                    var name = S("name").Trim();
                    card.Seen = new SeenCard
                    {
                        Number = number, Name = name.Length > 60 ? name.Substring(0, 60) : name,
                        Month = Math.Max(0, Math.Min(12, I("month"))), Year = I("year") >= 2000 && I("year") <= 2100 ? I("year") : 0, Site = top, // ano absurdo de campo mal preenchido: sem validade
                    };
                    break;
                }
                case "submit":
                    if (Mine() != null && card.Seen != null) BeginInvoke((Action)(() => OfferCardSave(tab)));
                    break;
            }
        }

        // ------------------------------------------------------------------ Preencher

        async void OfferCardFill(BrowserTab tab, string origin)
        {
            if (!_cfg.CardFill || tab != _active || _fullscreen || !Cards.Any) return;
            if (!tab.Card.Offered.Add(origin)) return; // uma oferta por site em cada página
            int gen0 = tab.Card.Gen;
            string warn = await StoreAgePrefixAsync(tab); // loja recém-criada? (StoreAge.cs)
            if (tab != _active || tab.Card.Gen != gen0 || IsDisposed) return;
            var cards = Cards.Load().Where(c => !c.Expired).OrderByDescending(c => c.LastUsed).ThenByDescending(c => c.Added)
                .Select(c => (id: c.Id, label: c.Label)).ToList(); // daqui em diante, só o rótulo (nunca o número)
            if (cards.Count == 0) return;
            int gen = tab.Card.Gen;
            var host = Url.Host(origin);
            var links = new List<(string, Action)> { (L.T("Preencher"), () => _ = FillCard(tab, gen, origin, cards[0].id, cards[0].label)) };
            if (cards.Count > 1) links.Add((L.T("Outro cartão…"), () => PickCard(tab, gen, origin, cards)));
            links.Add((L.T("Agora não"), null));
            ShowNotice(warn + L.T("Preencher com o cartão ") + cards[0].label + L.T("? Os dados vão para ") + host + ".", warn.Length > 0 ? 0 : 30, links.ToArray());
        }

        void PickCard(BrowserTab tab, int gen, string origin, List<(string id, string label)> cards)
        {
            var menu = ThemedMenu(); // escuro no tema escuro e na janela anônima (e se descarta ao fechar)
            menu.ShowCheckMargin = false;
            foreach (var c in cards)
            {
                var item = new ToolStripMenuItem(c.label) { ForeColor = _theme.Text };
                item.Click += (s, e) => _ = FillCard(tab, gen, origin, c.id, c.label);
                menu.Items.Add(item);
            }
            menu.Show(Cursor.Position);
        }

        async Task FillCard(BrowserTab tab, int gen, string origin, string id, string label)
        {
            var host = Url.Host(origin);
            var r = await WindowsVerify.AskAsync(this, L.T("O Akauan quer preencher o cartão ") + label + L.T(" em ") + host + ".");
            if (r == WindowsVerify.Result.Unavailable)
            {
                if (MessageBox.Show(this, L.T("O Windows não tem PIN, digital ou reconhecimento facial configurado, então não dá para ") +
                        L.T("confirmar que é você. Preencher o cartão em ") + host + L.T(" mesmo assim?"), L.T("Akauan"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            }
            else if (r != WindowsVerify.Result.Verified) return;

            // A página pode ter mudado enquanto o Windows pedia a confirmação.
            var core = tab.View?.CoreWebView2;
            var targets = tab.Card.Targets.Where(t => t.Origin == origin && !(t.Frame == null && tab.AgentExposed)).ToList();
            if (core == null || tab.Card.Gen != gen || targets.Count == 0)
            {
                ShowNotice(L.T("A página mudou. Clique de novo no campo do cartão."), 6);
                return;
            }
            var c = Cards.Load().FirstOrDefault(x => x.Id == id);
            if (c == null) return;
            bool cscGiven = false;
            foreach (var t in targets)
            {
                // Cada quadro recebe só a parte que ele mostrou (o do número não recebe o nome, e assim por diante).
                var data = new Dictionary<string, object> { { "type", "cardfill" }, { "token", t.Token } };
                bool all = t.Kinds.Count == 0;
                if (all || t.Kinds.Contains("number")) data["number"] = c.Number;
                if (all || t.Kinds.Contains("name") || t.Kinds.Contains("given") || t.Kinds.Contains("family")) data["name"] = c.Holder;
                if (all || t.Kinds.Contains("exp") || t.Kinds.Contains("month") || t.Kinds.Contains("year")) { data["month"] = c.ExpMonth; data["year"] = c.ExpYear; }
                if (!cscGiven && t.Kinds.Contains("csc")) { data["focusCsc"] = true; cscGiven = true; }
                try
                {
                    if (t.Frame == null) core.PostWebMessageAsJson(Json.Of(data));
                    else if (t.Frame.IsDestroyed() == 0) t.Frame.PostWebMessageAsJson(Json.Of(data));
                }
                catch (Exception ex) { Log.Write("Preencher cartão: " + ex.Message); }
            }
            _ = Task.Run(() => Cards.Touch(id));
        }

        // ------------------------------------------------------------------ Guardar cartão novo

        void OfferCardSave(BrowserTab tab)
        {
            var s = tab.Card.Seen;
            tab.Card.Seen = null; // uma oferta só, e o número sai da memória
            if (_private) return; // janela anônima: nada é oferecido para guardar
            if (s == null || !_cfg.CardSaveOffer || tab != _active || _fullscreen) return;
            if ((DateTime.Now - s.At).TotalMinutes > 15) return;
            var key = Url.SiteKey(s.Site);
            if (key.Length > 0 && _cfg.CardNeverSites.Contains(key)) return;
            if (Cards.Contains(s.Number)) return;
            var label = Cards.BrandOf(s.Number) + " •••• " + s.Number.Substring(s.Number.Length - 4);
            ShowNotice(L.T("Guardar o cartão ") + label + L.T(" no Akauan para as próximas compras? O código de segurança não é guardado."), 30,
                (L.T("Guardar"), () => SaveSeenCard(s)),
                (L.T("Agora não"), null),
                (L.T("Nunca neste site"), () =>
                {
                    if (key.Length > 0 && !_cfg.CardNeverSites.Contains(key)) { _cfg.CardNeverSites.Add(key); ScheduleConfigSave(); }
                }));
        }

        void SaveSeenCard(SeenCard s)
        {
            var c = new SavedCard { Number = s.Number, Holder = s.Name.ToUpperInvariant(), ExpMonth = s.Month, ExpYear = s.Year };
            // Faltou a validade (ou já venceu): abre a ficha para completar.
            if (c.ExpMonth < 1 || c.ExpYear < 2000 || c.Expired)
            {
                using (var f = new CardEditForm(c, true))
                    if (f.ShowDialog(this) != DialogResult.OK) return;
            }
            try { Cards.Put(c); }
            catch { ShowNotice(L.T("Não deu para guardar o cartão."), 6); return; }
            ShowNotice(L.T("Cartão guardado. Para ver, editar ou apagar: menu (⋯) > Cartões…"), 8);
        }

        void OpenCardsWindow()
        {
            using (var f = new CardsForm()) f.ShowDialog(this);
        }
    }

    /// <summary>Janela "Cartões": lista (só o final do número), acrescentar, editar e apagar.</summary>
    sealed class CardsForm : Form
    {
        readonly ListView _list = new ListView { View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false };
        readonly Button _add = new Button(), _edit = new Button(), _remove = new Button(), _close = new Button();
        readonly Label _note = new Label { AutoSize = false };

        int S(int px) => Dpi.S(this, px);

        public CardsForm()
        {
            Text = L.T("Cartões");
            Font = new Font("Segoe UI", 9f);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            ClientSize = new Size(S(600), S(380));
            MinimumSize = new Size(S(480), S(300));

            _note.Text = L.T("Nos campos de cartão de uma compra, o Akauan oferece o preenchimento numa barra acima da página e pede a ") +
                         L.T("confirmação do Windows (PIN, digital ou rosto). O código de segurança nunca é guardado: você digita na hora.");
            _note.SetBounds(S(14), S(10), S(572), S(38));
            _note.ForeColor = SystemColors.GrayText;
            _note.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

            _list.SetBounds(S(14), S(54), S(572), S(270));
            _list.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            _list.Columns.Add(L.T("Cartão"), S(250));
            _list.Columns.Add(L.T("Nome no cartão"), S(210));
            _list.Columns.Add(L.T("Validade"), S(90));
            _list.SelectedIndexChanged += (s, e) => UpdateButtons();
            _list.DoubleClick += (s, e) => Edit();

            int x = S(14), y = S(336);
            void Btn(Button b, string text, int w, Action a)
            {
                b.Text = text; b.SetBounds(x, y, S(w), S(30)); b.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
                b.Click += (s, e) => a();
                Controls.Add(b); x += S(w) + S(6);
            }
            Btn(_add, L.T("Adicionar…"), 100, Add);
            Btn(_edit, L.T("Editar…"), 90, Edit);
            Btn(_remove, L.T("Apagar"), 80, Remove);
            _close.Text = L.T("Fechar"); _close.SetBounds(S(496), y, S(90), S(30)); _close.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            _close.Click += (s, e) => Close();
            CancelButton = _close;
            Controls.AddRange(new Control[] { _note, _list, _close });
            Fill();
        }

        string SelectedId => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as string : null;
        string SelectedLabel => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Text : "";

        void Fill()
        {
            var keep = SelectedId;
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var c in Cards.Load().OrderBy(c => c.Label))
            {
                // A lista só guarda o que aparece (o Id e o rótulo); o número inteiro não fica pendurado na tela.
                var it = new ListViewItem(c.Label) { Tag = c.Id };
                it.SubItems.Add(c.Holder);
                it.SubItems.Add(c.Expiry + (c.Expired ? L.T(" (vencido)") : ""));
                if (c.Expired) it.ForeColor = SystemColors.GrayText;
                _list.Items.Add(it);
                if (c.Id == keep) it.Selected = true;
            }
            _list.EndUpdate();
            if (_list.Items.Count == 0) _note.Text = L.T("Nenhum cartão guardado. Use \"Adicionar…\", ou guarde quando o Akauan oferecer depois de uma compra.");
            UpdateButtons();
        }

        void UpdateButtons() { _edit.Enabled = _remove.Enabled = SelectedId != null; }

        void Add()
        {
            var c = new SavedCard();
            using (var f = new CardEditForm(c, true)) if (f.ShowDialog(this) != DialogResult.OK) return;
            if (Cards.Contains(c.Number) &&
                MessageBox.Show(this, L.T("Esse cartão já está guardado. Trocar pelos dados novos?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try { Cards.Put(c); } catch { MessageBox.Show(this, L.T("Não deu para guardar o cartão."), Text); }
            Fill();
        }

        void Edit()
        {
            var id = SelectedId;
            if (id == null) return;
            var c = Cards.Load().FirstOrDefault(x => x.Id == id);
            if (c == null) { Fill(); return; }
            using (var f = new CardEditForm(c, false)) if (f.ShowDialog(this) != DialogResult.OK) return;
            try { Cards.Put(c); } catch { MessageBox.Show(this, L.T("Não deu para guardar o cartão."), Text); }
            Fill();
        }

        void Remove()
        {
            var id = SelectedId;
            if (id == null) return;
            if (MessageBox.Show(this, L.T("Apagar o cartão ") + SelectedLabel + L.T(" do Akauan?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try { Cards.Remove(id); } catch { MessageBox.Show(this, L.T("Não deu para apagar o cartão."), Text); }
            Fill();
        }
    }

    /// <summary>Ficha de um cartão. Para um cartão já guardado, o número não é mostrado nem trocado (apague e adicione de novo).</summary>
    sealed class CardEditForm : Form
    {
        readonly SavedCard _card;
        readonly bool _isNew;
        readonly TextBox _number = new TextBox(), _holder = new TextBox(), _nick = new TextBox();
        readonly ComboBox _month = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        readonly ComboBox _year = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        readonly Label _brand = new Label { AutoSize = true, ForeColor = SystemColors.GrayText };

        int S(int px) => Dpi.S(this, px);

        public CardEditForm(SavedCard card, bool isNew)
        {
            _card = card;
            _isNew = isNew;
            Text = isNew ? L.T("Adicionar cartão") : L.T("Editar cartão");
            Font = new Font("Segoe UI", 9f);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(S(400), S(250));

            int y = S(16);
            void Row(string label, Control c, int w)
            {
                Controls.Add(new Label { Text = label, AutoSize = true, Location = new Point(S(14), y + S(4)) });
                c.SetBounds(S(140), y, S(w), S(24));
                Controls.Add(c);
                y += S(36);
            }
            Row(L.T("Número do cartão:"), _number, 180);
            _brand.Location = new Point(S(328), S(20));
            Controls.Add(_brand);
            if (isNew && card.Number.Length > 0) _number.Text = Format(card.Number);
            else if (!isNew) { _number.Text = "•••• •••• •••• " + card.Last4; _number.Enabled = false; }
            _number.MaxLength = 23;
            _number.TextChanged += (s, e) => _brand.Text = Cards.Digits(_number.Text).Length >= 4 ? Cards.BrandOf(_number.Text) : "";
            if (!isNew) _brand.Text = card.Brand;

            Row(L.T("Nome no cartão:"), _holder, 240);
            _holder.CharacterCasing = CharacterCasing.Upper;
            _holder.MaxLength = 60;
            _holder.Text = card.Holder;

            var exp = new Panel { Height = S(26) };
            _month.Items.AddRange(Enumerable.Range(1, 12).Select(m => (object)m.ToString("00")).ToArray());
            int y0 = DateTime.Today.Year;
            var years = Enumerable.Range(y0, 21).ToList();
            if (card.ExpYear > 0 && !years.Contains(card.ExpYear)) years.Insert(0, card.ExpYear);
            _year.Items.AddRange(years.Select(v => (object)v.ToString()).ToArray());
            _month.SetBounds(0, 0, S(56), S(24));
            _year.SetBounds(S(64), 0, S(76), S(24));
            exp.Controls.Add(_month); exp.Controls.Add(_year);
            Row(L.T("Validade (mês/ano):"), exp, 160);
            if (card.ExpMonth >= 1 && card.ExpMonth <= 12) _month.SelectedIndex = card.ExpMonth - 1;
            if (card.ExpYear > 0) _year.SelectedItem = card.ExpYear.ToString();

            Row(L.T("Apelido (opcional):"), _nick, 180);
            _nick.MaxLength = 30;
            _nick.Text = card.Nickname;

            var ok = new Button { Text = L.T("Guardar"), DialogResult = DialogResult.None };
            var cancel = new Button { Text = L.T("Cancelar"), DialogResult = DialogResult.Cancel };
            ok.SetBounds(S(214), S(206), S(84), S(30));
            cancel.SetBounds(S(304), S(206), S(84), S(30));
            ok.Click += (s, e) => Accept();
            Controls.Add(ok); Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        static string Format(string digits)
        {
            var d = Cards.Digits(digits);
            return string.Join(" ", Enumerable.Range(0, (d.Length + 3) / 4).Select(i => d.Substring(i * 4, Math.Min(4, d.Length - i * 4))));
        }

        void Accept()
        {
            if (_isNew)
            {
                var n = Cards.Digits(_number.Text);
                if (!Cards.Valid(n))
                {
                    MessageBox.Show(this, L.T("Esse número de cartão não confere. Veja se não faltou ou sobrou algum dígito."), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    _number.Focus();
                    return;
                }
                _card.Number = n;
            }
            if (_month.SelectedIndex < 0 || _year.SelectedItem == null)
            {
                MessageBox.Show(this, L.T("Escolha o mês e o ano da validade."), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _card.ExpMonth = _month.SelectedIndex + 1;
            _card.ExpYear = int.Parse((string)_year.SelectedItem);
            if (_card.Expired &&
                MessageBox.Show(this, L.T("Esse cartão está vencido. Guardar mesmo assim?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _card.Holder = _holder.Text.Trim();
            _card.Nickname = _nick.Text.Trim();
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
