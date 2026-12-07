// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Pluma
{
    sealed class SettingsForm : Form
    {
        readonly Config _cfg;
        readonly FilterEngine _filters;

        ComboBox _engine, _favWidth;
        RadioButton _startRestore, _startBlank, _startPage;
        TextBox _startUrl;
        TextBox _home, _words, _noBlock, _autoplaySites, _protected, _popupSites;
        CheckBox _preload, _blockPopups, _suggestWeb, _favBar, _ads, _trackers, _annoy, _regional, _malware, _ubo, _autoplay, _av1, _embeds, _prefetch, _motion, _smooth, _zeroCopy, _engineBlock, _cleanLinks, _ytAds, _ytLite, _gifOnce, _quickStart, _pdfAsk;
        NumericUpDown _suspPlug, _suspBat, _cache;
        ListBox _hidden;
        Button _forgetSpeeds;
        readonly Dictionary<string, List<string>> _hiddenCopy;
        bool _speedsCleared;

        public SettingsForm(Config cfg, FilterEngine filters)
        {
            _cfg = cfg;
            _filters = filters;
            _hiddenCopy = cfg.HiddenElements.ToDictionary(k => k.Key, v => new List<string>(v.Value));

            Text = "Configurações do Akauan";
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(S(700), S(520));

            var tabs = new TabControl { Location = new Point(S(10), S(10)), Size = new Size(S(680), S(455)) };
            tabs.TabPages.Add(PageGeneral());
            tabs.TabPages.Add(PageWords());
            tabs.TabPages.Add(PageSecurity());
            tabs.TabPages.Add(PageBlocking());
            tabs.TabPages.Add(PageVideo());
            tabs.TabPages.Add(PagePerformance());
            tabs.TabPages.Add(PageHidden());

            var ok = new Button { Text = "Salvar", DialogResult = DialogResult.OK, Size = new Size(S(96), S(30)), Location = new Point(S(490), S(478)) };
            var cancel = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, Size = new Size(S(96), S(30)), Location = new Point(S(594), S(478)) };
            ok.Click += (s, e) => Apply();
            AcceptButton = ok;
            CancelButton = cancel;
            Controls.AddRange(new Control[] { tabs, ok, cancel });
        }

        int S(int px) => Dpi.S(this, px);

        // ------------------------------------------------------------------ Montagem

        FlowLayoutPanel Flow(TabPage page)
        {
            var f = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                Padding = new Padding(S(12)),
            };
            page.Controls.Add(f);
            return f;
        }

        Label Note(string text, bool bold = false) => new Label
        {
            Text = text,
            AutoSize = true,
            MaximumSize = new Size(S(620), 0),
            Margin = new Padding(0, S(bold ? 10 : 2), 0, S(4)),
            Font = bold ? new Font(Font, FontStyle.Bold) : Font,
            ForeColor = bold ? SystemColors.ControlText : SystemColors.GrayText,
        };

        CheckBox _autoOpt, _shop, _shopNotice, _a11yOff, _hideCovered, _trOffer, _cardFill, _cardSave, _mediaBar, _priceMem, _storeAge, _payCheck, _lookalike;
        TextBox _lookTrusted;
        TextBox _cardNever;
        TextBox _shopMuted, _trAuto;
        CheckBox Check(string text, bool value) => new CheckBox
        {
            Text = text, Checked = value, AutoSize = true, Margin = new Padding(0, S(3), 0, S(3)),
        };

        TextBox Lines(IEnumerable<string> lines, int height) => new TextBox
        {
            Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true, WordWrap = false,
            Size = new Size(S(620), S(height)), Text = string.Join(Environment.NewLine, lines),
        };

        Control NumberRow(string before, NumericUpDown n, string after)
        {
            var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0, S(3), 0, S(3)) };
            row.Controls.Add(new Label { Text = before, AutoSize = true, Margin = new Padding(0, S(5), S(4), 0) });
            n.Width = S(70);
            row.Controls.Add(n);
            row.Controls.Add(new Label { Text = after, AutoSize = true, Margin = new Padding(S(4), S(5), 0, 0) });
            return row;
        }

        TabPage PageGeneral()
        {
            var p = new TabPage("Geral");
            var f = Flow(p);
            f.Controls.Add(Note("Navegador padrão", true));
            f.Controls.Add(DefaultBrowserRow());
            f.Controls.Add(Note("Buscador da barra de endereço", true));
            _engine = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(200) };
            _engine.Items.AddRange(new object[] { "Google", "DuckDuckGo", "Bing" });
            _engine.SelectedIndex = _cfg.SearchEngine == "duckduckgo" ? 1 : _cfg.SearchEngine == "bing" ? 2 : 0;
            f.Controls.Add(_engine);
            _suggestWeb = Check("Mostrar sugestões de pesquisa enquanto digito", _cfg.SearchSuggestions);
            f.Controls.Add(_suggestWeb);
            f.Controls.Add(Note("O que você digita na barra vai para o buscador a cada letra, como no Edge e no Chrome. " +
                                "Endereços de sites (inclusive sistemas internos) nunca são enviados."));
            _favBar = Check("Mostrar a barra de favoritos (Ctrl+Shift+B)", _cfg.ShowFavoritesBar);
            f.Controls.Add(_favBar);
            _favWidth = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(220) };
            _favWidth.Items.AddRange(new object[] { "Normal", "Média (mais estreitos)", "Estreita (cabem ainda mais)", "Só o ícone" });
            _favWidth.SelectedIndex = _cfg.FavWidth == "media" ? 1 : _cfg.FavWidth == "estreita" ? 2 : _cfg.FavWidth == "icone" ? 3 : 0;
            var wrow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0, S(3), 0, S(3)) };
            wrow.Controls.Add(new Label { Text = "Largura dos favoritos na barra:", AutoSize = true, Margin = new Padding(0, S(5), S(6), 0) });
            wrow.Controls.Add(_favWidth);
            f.Controls.Add(wrow);
            _pdfAsk = Check("Ao salvar em PDF, perguntar onde salvar", _cfg.PdfAsk);
            f.Controls.Add(_pdfAsk);
            if (!string.IsNullOrEmpty(_cfg.PdfFolder))
                f.Controls.Add(Note("Desmarcado, o PDF vai direto para " + _cfg.PdfFolder + ", com o título da página como nome."));
            f.Controls.Add(Note("Música na barra de tarefas", true));
            _mediaBar = Check("Botões de música (anterior, tocar/pausar, próxima) na miniatura do Akauan na barra de tarefas", _cfg.MediaBar);
            f.Controls.Add(_mediaBar);
            f.Controls.Add(Note("Com som tocando numa aba, passe o mouse no ícone do Akauan na barra de tarefas para controlar a música " +
                                "sem abrir a janela. O ícone ganha um sinal verde enquanto toca."));
            f.Controls.Add(Note("Tradução", true));
            _trOffer = Check("Oferecer tradução de páginas em outros idiomas (botão na barra de endereço)", _cfg.TranslateOffer);
            f.Controls.Add(_trOffer);
            f.Controls.Add(Note("A página abre pelo Google Tradutor (o mesmo do Chrome), já em português; os links clicados lá " +
                                "continuam traduzidos. O Google vê a página traduzida. Não funciona em páginas que pedem login. " +
                                "Também fica no botão direito da página. Idiomas que abrem traduzidos sozinhos (um código por " +
                                "linha: en = inglês, es = espanhol, fr = francês, de = alemão, it = italiano):"));
            _trAuto = Lines(_cfg.AutoTranslateLangs, 50);
            f.Controls.Add(_trAuto);
            f.Controls.Add(Note("Compras", true));
            _shop = Check("Na página de um produto, oferecer \"Comparar preço\"", _cfg.ShopHints);
            f.Controls.Add(_shop);
            _shopNotice = Check("Mostrar um aviso acima da página na primeira vez em cada loja", _cfg.ShopNotice);
            _priceMem = Check("Lembrar os preços dos produtos que abro e avisar se eu já vi mais barato (fica só neste computador)", _cfg.PriceMemory);
            _shopNotice.Margin = new Padding(S(18), _shopNotice.Margin.Top, 0, _shopNotice.Margin.Bottom);
            f.Controls.Add(_shopNotice);
            _priceMem.Margin = new Padding(S(18), _priceMem.Margin.Top, 0, _priceMem.Margin.Bottom);
            f.Controls.Add(_priceMem);
            int priceCount = PriceBook.Count;
            var forgetPrices = new Button { Text = "Apagar os preços anotados" + (priceCount > 0 ? " (" + priceCount + " produtos)" : ""), AutoSize = true };
            forgetPrices.Margin = new Padding(S(18), 0, 0, S(6));
            forgetPrices.Click += (s, e) =>
            {
                if (MessageBox.Show(this, "Apagar todos os preços que o Akauan anotou?", "Akauan", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                PriceBook.Clear();
                forgetPrices.Text = "Apagar os preços anotados";
                forgetPrices.Enabled = false;
            };
            f.Controls.Add(forgetPrices);
            _storeAge = Check("Avisar quando a loja foi criada há pouco tempo (menos de 90 dias): golpe comum de loja falsa", _cfg.StoreAgeAlert);
            f.Controls.Add(_storeAge);
            _payCheck = Check("Conferir Pix e boleto antes de pagar: mostra quem recebe, o valor, o tipo da chave e o banco", _cfg.PaymentCheck);
            f.Controls.Add(_payCheck);
            _lookalike = Check("Avisar quando o endereço usa o nome de um banco, do gov.br, dos Correios ou de uma loja conhecida sem ser o site oficial", _cfg.LookalikeAlert);
            f.Controls.Add(_lookalike);
            f.Controls.Add(Note("Sites em que você clicou \"Confio neste site\" (o aviso não aparece neles; apague a linha para voltar a avisar):"));
            _lookTrusted = Lines(_cfg.LookalikeTrusted, 50);
            f.Controls.Add(_lookTrusted);
            f.Controls.Add(Note("O Akauan consulta a data de registro do site no Registro.br (sites .br) ou no registro oficial da " +
                                "terminação (.com, .shop...). Só o nome do site é enviado, só em página de produto ou na hora de " +
                                "pagar, e a resposta fica guardada neste computador."));
            _shop.CheckedChanged += (s, e) => _shopNotice.Enabled = _priceMem.Enabled = _shop.Checked;
            _shopNotice.Enabled = _priceMem.Enabled = _shop.Checked;
            f.Controls.Add(Note("Na página de um produto aparece uma etiqueta na barra de " +
                                "endereço (e a opção no botão direito). O botão busca o produto na aba de compras do buscador acima, " +
                                "numa aba nova: o Akauan não consulta nada sozinho e não tem parceria com nenhum site. " +
                                "Lojas onde isso não aparece (uma por linha):"));
            _shopMuted = Lines(_cfg.ShopMutedSites, 60);
            f.Controls.Add(_shopMuted);
            f.Controls.Add(Note("Cartões", true));
            _cardFill = Check("Nos campos de cartão de uma compra, oferecer preencher com um cartão guardado no Akauan", _cfg.CardFill);
            f.Controls.Add(_cardFill);
            _cardSave = Check("Ao digitar um cartão novo numa compra, oferecer guardar no Akauan", _cfg.CardSaveOffer);
            f.Controls.Add(_cardSave);
            f.Controls.Add(Note("O motor do Edge, usado pelo Akauan, não guarda cartões; o Akauan guarda, protegido pela sua conta do " +
                                "Windows, e pede o PIN, a digital ou o rosto a cada preenchimento. O código de segurança nunca é " +
                                "guardado. Os cartões ficam em menu (⋯) > Cartões…. Sites onde o Akauan não oferece guardar (um por linha):"));
            _cardNever = Lines(_cfg.CardNeverSites, 50);
            f.Controls.Add(_cardNever);
            f.Controls.Add(Note("Ao abrir o Akauan", true));
            _startRestore = new RadioButton { Text = "Continuar de onde parei (as abas da última vez; só carregam quando você clica nelas)", AutoSize = true, Margin = new Padding(0, S(3), 0, S(3)) };
            _startBlank = new RadioButton { Text = "Página em branco (a abertura mais leve)", AutoSize = true, Margin = new Padding(0, S(3), 0, S(3)) };
            _startPage = new RadioButton { Text = "Uma página específica:", AutoSize = true, Margin = new Padding(0, S(3), 0, S(3)) };
            _startUrl = new TextBox { Width = S(520), Text = _cfg.StartupPage, Margin = new Padding(S(18), 0, 0, S(3)) };
            var startGroup = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
            startGroup.Controls.AddRange(new Control[] { _startRestore, _startBlank, _startPage, _startUrl });
            f.Controls.Add(startGroup);
            (_cfg.StartupMode == "branco" ? _startBlank : _cfg.StartupMode == "pagina" ? _startPage : _startRestore).Checked = true;
            _startUrl.Enabled = _startPage.Checked;
            _startPage.CheckedChanged += (s, e) => _startUrl.Enabled = _startPage.Checked;
            _startUrl.Enter += (s, e) => _startPage.Checked = true;
            f.Controls.Add(Note("Página de nova aba", true));
            f.Controls.Add(Note("Deixe em branco para abrir uma página vazia (a opção mais leve)."));
            _home = new TextBox { Width = S(520), Text = _cfg.HomePage };
            f.Controls.Add(_home);
            f.Controls.Add(Note("Senhas e logins", true));
            f.Controls.Add(Note("O Akauan oferece salvar a senha quando você entra em um site e preenche sozinho nas próximas vezes. " +
                                "Os dados ficam no seu computador, na pasta " + Paths.Profile + "."));
            return p;
        }

        /// <summary>
        /// Situação do Akauan no Windows e o botão para torná-lo padrão. Age na hora (não espera o "Salvar"):
        /// o Windows só aceita a troca feita pela própria pessoa, na tela de aplicativos padrão.
        /// </summary>
        Control DefaultBrowserRow()
        {
            var box = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
            var state = new Label { AutoSize = true, MaximumSize = new Size(S(620), 0), Margin = new Padding(0, S(2), 0, S(4)) };
            var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0, 0, 0, S(3)) };
            var make = new Button { Text = "Tornar o " + Channel.Name + " o navegador padrão", AutoSize = true, Padding = new Padding(S(6), 0, S(6), 0) };
            var undo = new LinkLabel { Text = "Tirar o " + Channel.Name + " da lista de navegadores do Windows", AutoSize = true, Margin = new Padding(S(10), S(7), 0, 0) };
            row.Controls.Add(make);
            row.Controls.Add(undo);
            box.Controls.Add(state);
            box.Controls.Add(row);

            void Refresh()
            {
                bool def = DefaultBrowser.IsDefault(), reg = DefaultBrowser.Registered();
                state.Text = def
                    ? "O " + Channel.Name + " é o navegador padrão: links de outros programas abrem aqui."
                    : "Links de outros programas (e-mail, WhatsApp, documentos) abrem em outro navegador.";
                make.Visible = !def;
                undo.Visible = reg && !def && !Packaged.Yes;
            }

            make.Click += (s, e) =>
            {
                if (!DefaultBrowser.Register())
                {
                    MessageBox.Show(this, "Não deu para registrar o " + Channel.Name + " no Windows. Detalhes no registro de erros.",
                        Channel.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                DefaultBrowser.OpenWindowsSettings();
                state.Text = "Na janela do Windows que abriu, escolha o " + Channel.Name + " em \"Navegador da Web\" " +
                             "(no Windows 11, clique em \"Definir padrão\" no alto da página).";
                undo.Visible = false;
            };
            if (Packaged.Yes) undo.Text = ""; // versão da Loja: sai da lista ao desinstalar
            undo.LinkClicked += (s, e) => { DefaultBrowser.Unregister(); Refresh(); };
            // Volta da janela do Windows: mostra a situação nova.
            Activated += (s, e) => { if (make.Visible && DefaultBrowser.IsDefault()) Refresh(); };

            Refresh();
            return box;
        }

        TabPage PageWords()
        {
            var p = new TabPage("Palavras filtradas");
            var f = Flow(p);
            f.Controls.Add(Note("Blocos que contêm estas palavras somem das páginas", true));
            f.Controls.Add(Note("Uma palavra ou expressão por linha. Maiúsculas e acentos não importam.\n" +
                                "Termine com * para pegar também as derivadas: \"câncer*\" esconde \"cancerígeno\"; " +
                                "\"câncer\" sozinho esconde só a palavra exata."));
            _words = Lines(_cfg.FilteredWords, 300);
            f.Controls.Add(_words);
            return p;
        }

        TabPage PageSecurity()
        {
            var p = new TabPage("Segurança");
            var f = Flow(p);
            f.Controls.Add(Note("Sites protegidos", true));
            f.Controls.Add(Note("Bancos, governo e sistemas sensíveis. Nesses sites o Akauan não interfere em nada: " +
                                "sem bloqueio, sem filtro de palavras, sem pré-busca, sem nenhum script. " +
                                "Vale também para os subdomínios (\"gov.br\" inclui \"sispmgo.pm.go.gov.br\"). Um por linha."));
            _protected = Lines(_cfg.ProtectedSites, 150);
            f.Controls.Add(_protected);
            f.Controls.Add(Note("Pop-ups", true));
            _blockPopups = Check("Bloquear janelas que o site abre sem você clicar", _cfg.BlockPopups);
            f.Controls.Add(_blockPopups);
            f.Controls.Add(Note("Quando algo é bloqueado, aparece um ícone vermelho na barra de endereço para abrir mesmo assim. " +
                                "Sites onde pop-ups são sempre permitidos (um por linha):"));
            _popupSites = Lines(_cfg.PopupAllowedSites, 80);
            f.Controls.Add(_popupSites);
            return p;
        }

        TabPage PageBlocking()
        {
            var p = new TabPage("Bloqueio");
            var f = Flow(p);
            f.Controls.Add(Note("Listas de bloqueio", true));
            _ads = Check("Anúncios (EasyList e AdGuard DNS)", _cfg.ListAds);
            _trackers = Check("Rastreadores (EasyPrivacy)", _cfg.ListTrackers);
            _annoy = Check("Incômodos: avisos de cookies, pop-ups e chats de atendimento", _cfg.ListAnnoyances);
            _regional = Check("Lista regional (português e espanhol)", _cfg.ListRegional);
            _malware = Check("Sites maliciosos e mineradores de criptomoeda (URLhaus, NoCoin)", _cfg.ListMalware);
            _ubo = Check("Listas do uBlock Origin: regras extras, consertos rápidos e desbloqueios de sites", _cfg.ListUBlock);
            f.Controls.AddRange(new Control[] { _ads, _trackers, _annoy, _regional, _malware, _ubo });
            var pt = CultureInfo.GetCultureInfo("pt-BR");
            f.Controls.Add(Note(_filters.DomainCount.ToString("N0", pt) + " domínios bloqueados" +
                (_filters.LastUpdate > DateTime.MinValue ? " · listas de " + _filters.LastUpdate.ToString("dd/MM/yyyy", pt) : " · baixando listas…") +
                ". Atualização automática semanal."));
            _engineBlock = Check("Bloquear dentro do motor (mais leve; vale ao reabrir o Akauan)", _cfg.EngineBlocking);
            f.Controls.Add(_engineBlock);
            f.Controls.Add(Note("O próprio motor bloqueia, sem consultar o Akauan a cada pedido. Se o teste ao abrir falhar, " +
                "o Akauan volta sozinho ao bloqueio antigo. Desmarque só se algum site se comportar de forma estranha."));
            _cleanLinks = Check("Limpar links de rastreio (utm_, fbclid, gclid; pula redirecionamentos do Google e do Facebook)", _cfg.CleanLinks);
            f.Controls.Add(_cleanLinks);
            _ytAds = Check("Bloquear anúncios do YouTube (pula ou acelera o que escapar)", _cfg.YouTubeAds);
            if (!Packaged.Yes) // versão da Loja: sem recursos feitos para um serviço específico
            {
                f.Controls.Add(_ytAds);
                f.Controls.Add(Note("Também no YouTube embutido em outros sites. Se o YouTube mudar algo e um vídeo travar, " +
                    "desligue o bloqueio só no YouTube pelo escudo da barra."));
            }
            f.Controls.Add(Note("Sites sem bloqueio", true));
            f.Controls.Add(Note("Um por linha (ex.: meubanco.com.br). Também dá para alternar pelo escudo na barra."));
            _noBlock = Lines(_cfg.BlockingDisabledSites, 130);
            f.Controls.Add(_noBlock);
            return p;
        }

        TabPage PageVideo()
        {
            var p = new TabPage("Vídeo");
            var f = Flow(p);
            _autoplay = Check("Impedir vídeos de começarem sozinhos", _cfg.BlockAutoplay);
            f.Controls.Add(_autoplay);
            f.Controls.Add(Note("Sites onde vídeos podem tocar sozinhos (um por linha):"));
            _autoplaySites = Lines(_cfg.AutoplayAllowedSites, 120);
            f.Controls.Add(_autoplaySites);
            _av1 = Check("Bloquear AV1 (vídeos vêm em VP9/H.264, decodificados pela placa de vídeo)", _cfg.BlockAv1);
            _embeds = Check("Carregar vídeos e posts embutidos só ao clicar (YouTube, redes sociais, mapas)", _cfg.EmbedsOnDemand);
            _ytLite = Check("YouTube mais leve: desligar o modo ambiente (o brilho em volta do vídeo) e as animações dos botões", _cfg.YouTubeLite);
            f.Controls.AddRange(new Control[] { _av1, _ytLite, _embeds });
            f.Controls.Add(Note("Controle de velocidade", true));
            f.Controls.Add(Note("Em qualquer vídeo: S diminui, D aumenta, R volta ao normal, Z volta 10 s, X avança 10 s. " +
                                "A velocidade fica salva por site."));
            _forgetSpeeds = new Button { Text = "Esquecer velocidades salvas (" + _cfg.VideoSpeeds.Count + " sites)", AutoSize = true };
            _forgetSpeeds.Click += (s, e) => { _speedsCleared = true; _forgetSpeeds.Enabled = false; _forgetSpeeds.Text = "Velocidades serão esquecidas ao salvar"; };
            f.Controls.Add(_forgetSpeeds);
            return p;
        }

        TabPage PagePerformance()
        {
            var p = new TabPage("Desempenho");
            var f = Flow(p);
            _prefetch = Check("Links do mesmo site: baixar ao passar o mouse e montar ao clicar (desligado na bateria)", _cfg.Prefetch);
            f.Controls.Add(_prefetch);
            _preload = Check("Adiantar a conexão com o site que estou digitando e com os favoritos", _cfg.PreloadConnections);
            f.Controls.Add(_preload);
            f.Controls.Add(Note("Congelar abas paradas", true));
            f.Controls.Add(Note("A aba congelada não usa CPU nem placa de vídeo e volta na hora, sem recarregar. " +
                                "Abas tocando áudio nunca são congeladas."));
            _suspPlug = new NumericUpDown { Minimum = 1, Maximum = 240, Value = _cfg.SuspendMinutesPlugged };
            _suspBat = new NumericUpDown { Minimum = 1, Maximum = 240, Value = _cfg.SuspendMinutesBattery };
            f.Controls.Add(NumberRow("Na tomada, após", _suspPlug, "minutos"));
            f.Controls.Add(NumberRow("Na bateria, após", _suspBat, "minutos"));
            _autoOpt = Check("Otimizador automático: congelar já as abas escondidas que continuam gastando processador", _cfg.AutoOptimize);
            f.Controls.Add(_autoOpt);
            f.Controls.Add(Note("A cada 30 segundos, se houver abas escondidas acordadas, o Akauan mede quanto cada uma gasta. " +
                                "As que passam de 10% de um núcleo (ou de 3% por um minuto) congelam sem esperar o tempo acima. " +
                                "O que ele fez aparece em menu (⋯) > Mais ferramentas > Diagnóstico desta página."));
            f.Controls.Add(Note("Abertura", true));
            _quickStart = Check("Inicialização rápida: o Akauan fica pronto, escondido, desde que o Windows liga e depois de fechado", _cfg.QuickStart);
            f.Controls.Add(_quickStart);
            if (Packaged.Yes)
            {
                // Versão da Loja: o Windows só deixa o próprio usuário ligar a abertura com ele (o Akauan vem na lista).
                var startup = new LinkLabel { Text = "Para o Akauan esperar pronto desde que o Windows liga: ligue-o em Configurações do Windows > Aplicativos > Inicialização",
                                              AutoSize = true, MaximumSize = new Size(S(620), 0), Margin = new Padding(S(18), 0, 0, S(4)) };
                startup.LinkClicked += (s, e) => Packaged.OpenSettings("ms-settings:startupapps");
                f.Controls.Add(startup);
            }
            f.Controls.Add(Note("A janela abre quase na hora (uns 0,3 s), mesmo logo depois de ligar o computador ou de fechá-la. " +
                                "Fechar esconde o Akauan e abre o motor de novo, limpo: abas, cookies de sessão e logins que valem " +
                                "até fechar o navegador somem, como num fechamento de verdade. Custo: uns 100 a 150 MB de memória " +
                                "enquanto o Akauan espera, e quase nada de CPU. Para encerrar de vez: menu (⋯) > Sair do Akauan."));
            f.Controls.Add(Note("Motor (vale ao reabrir o Akauan)", true));
            _motion = Check("Pedir aos sites menos animações", _cfg.ReducedMotion);
            _smooth = Check("Rolagem sem animação", _cfg.SmoothScrollingOff);
            _zeroCopy = Check("Rasterização zero-copy (desmarque se aparecerem falhas visuais)", _cfg.ZeroCopy);
            _gifOnce = Check("Imagens animadas (GIF e afins) tocam uma vez só e param", _cfg.AnimatedImagesOnce);
            f.Controls.AddRange(new Control[] { _motion, _gifOnce, _smooth, _zeroCopy });
            _hideCovered = Check("Esconder a página quando outra janela cobrir o Akauan inteiro (jogo ou vídeo em tela cheia)", _cfg.HideWhenCovered);
            f.Controls.Add(_hideCovered);
            f.Controls.Add(Note("Como ao minimizar: a página para de desenhar e o processador e a placa de vídeo ficam para o que " +
                                "está na frente. O som continua. Volta na hora quando o Akauan aparece de novo."));
            _a11yOff = Check("Desligar o suporte a leitores de tela nas páginas (economiza CPU)", _cfg.AccessibilityOff);
            f.Controls.Add(_a11yOff);
            f.Controls.Add(Note("Outros programas (lupa, controle por voz, utilitários que leem a tela) às vezes ligam esse suporte " +
                                "sem precisar, e o motor passa a gastar CPU montando uma cópia de cada página. Se o Windows " +
                                "informar um leitor de tela ativo (NVDA, JAWS, Narrador) ao abrir o Akauan, o suporte fica ligado " +
                                "sozinho. Os sites e o modo leitura não mudam."));
            _cache = new NumericUpDown { Minimum = 0, Maximum = 20000, Increment = 256, Value = _cfg.DiskCacheMB };
            f.Controls.Add(NumberRow("Cache em disco:", _cache, "MB (maior = menos CPU ao revisitar sites; 0 = padrão)"));
            return p;
        }

        TabPage PageHidden()
        {
            var p = new TabPage("Elementos escondidos");
            var f = Flow(p);
            f.Controls.Add(Note("Elementos que você escondeu com o botão direito ou com \"Esconder elemento…\"."));
            _hidden = new ListBox { Size = new Size(S(520), S(300)), HorizontalScrollbar = true, IntegralHeight = false };
            FillHidden();
            f.Controls.Add(_hidden);
            var remove = new Button { Text = "Mostrar de novo (remover regra)", AutoSize = true };
            remove.Click += (s, e) =>
            {
                if (!(_hidden.SelectedItem is HiddenItem it)) return;
                if (_hiddenCopy.TryGetValue(it.Site, out var list))
                {
                    list.Remove(it.Selector);
                    if (list.Count == 0) _hiddenCopy.Remove(it.Site);
                }
                FillHidden();
            };
            f.Controls.Add(remove);
            return p;
        }

        sealed class HiddenItem
        {
            public string Site, Selector;
            public override string ToString() => Site + "   ›   " + Selector;
        }

        void FillHidden()
        {
            _hidden.Items.Clear();
            foreach (var kv in _hiddenCopy.OrderBy(k => k.Key))
                foreach (var sel in kv.Value)
                    _hidden.Items.Add(new HiddenItem { Site = kv.Key, Selector = sel });
        }

        // ------------------------------------------------------------------ Salvar

        static List<string> ParseLines(string text, bool sites)
        {
            var result = new List<string>();
            foreach (var raw in (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var s = raw.Trim();
                if (sites)
                {
                    s = s.ToLowerInvariant();
                    var h = Url.Host(s.Contains("://") ? s : "https://" + s);
                    s = Url.SiteKey(h);
                }
                if (s.Length > 0 && !result.Contains(s)) result.Add(s);
            }
            return result;
        }

        void Apply()
        {
            _cfg.SearchEngine = _engine.SelectedIndex == 1 ? "duckduckgo" : _engine.SelectedIndex == 2 ? "bing" : "google";
            _cfg.HomePage = _home.Text.Trim();
            _cfg.StartupPage = _startUrl.Text.Trim();
            _cfg.StartupMode = _startBlank.Checked ? "branco" : (_startPage.Checked && _cfg.StartupPage.Length > 0) ? "pagina" : "restaurar";
            _cfg.SearchSuggestions = _suggestWeb.Checked;
            _cfg.TranslateOffer = _trOffer.Checked;
            _cfg.MediaBar = _mediaBar.Checked;
            _cfg.AutoTranslateLangs = _trAuto.Lines.Select(l => l.Trim().ToLowerInvariant()).Where(l => l.Length >= 2 && l.Length <= 8 && l.All(char.IsLetter)).Distinct().ToList();
            _cfg.ShopHints = _shop.Checked;
            _cfg.ShopNotice = _shopNotice.Checked;
            _cfg.PriceMemory = _priceMem.Checked;
            _cfg.StoreAgeAlert = _storeAge.Checked;
            _cfg.PaymentCheck = _payCheck.Checked;
            _cfg.LookalikeAlert = _lookalike.Checked;
            _cfg.LookalikeTrusted = ParseLines(_lookTrusted.Text, true);
            _cfg.ShopMutedSites = ParseLines(_shopMuted.Text, true);
            _cfg.CardFill = _cardFill.Checked;
            _cfg.CardSaveOffer = _cardSave.Checked;
            _cfg.CardNeverSites = ParseLines(_cardNever.Text, true);
            _cfg.ShowFavoritesBar = _favBar.Checked;
            _cfg.FavWidth = new[] { "normal", "media", "estreita", "icone" }[Math.Max(0, _favWidth.SelectedIndex)];
            _cfg.FilteredWords = ParseLines(_words.Text, false);
            _cfg.ListAds = _ads.Checked;
            _cfg.ListTrackers = _trackers.Checked;
            _cfg.ListAnnoyances = _annoy.Checked;
            _cfg.ListRegional = _regional.Checked;
            _cfg.ListMalware = _malware.Checked;
            _cfg.ListUBlock = _ubo.Checked;
            _cfg.EngineBlocking = _engineBlock.Checked;
            _cfg.CleanLinks = _cleanLinks.Checked;
            _cfg.PdfAsk = _pdfAsk.Checked || string.IsNullOrEmpty(_cfg.PdfFolder); // sem pasta conhecida, precisa perguntar
            _cfg.YouTubeAds = _ytAds.Checked;
            _cfg.BlockingDisabledSites = ParseLines(_noBlock.Text, true);
            _cfg.ProtectedSites = ParseLines(_protected.Text, true);
            _cfg.BlockPopups = _blockPopups.Checked;
            _cfg.PopupAllowedSites = ParseLines(_popupSites.Text, true);
            _cfg.BlockAutoplay = _autoplay.Checked;
            _cfg.AutoplayAllowedSites = ParseLines(_autoplaySites.Text, true);
            _cfg.BlockAv1 = _av1.Checked;
            _cfg.YouTubeLite = _ytLite.Checked;
            _cfg.EmbedsOnDemand = _embeds.Checked;
            if (_prefetch.Checked && !_cfg.Prefetch) _cfg.PrerenderOff = false; // religado: confere o motor de novo
            _cfg.Prefetch = _prefetch.Checked;
            _cfg.PreloadConnections = _preload.Checked;
            _cfg.SuspendMinutesPlugged = (int)_suspPlug.Value;
            _cfg.SuspendMinutesBattery = (int)_suspBat.Value;
            _cfg.AutoOptimize = _autoOpt.Checked;
            _cfg.ReducedMotion = _motion.Checked;
            _cfg.AnimatedImagesOnce = _gifOnce.Checked;
            _cfg.QuickStart = _quickStart.Checked;
            _cfg.SmoothScrollingOff = _smooth.Checked;
            _cfg.ZeroCopy = _zeroCopy.Checked;
            _cfg.AccessibilityOff = _a11yOff.Checked;
            _cfg.HideWhenCovered = _hideCovered.Checked;
            _cfg.DiskCacheMB = (int)_cache.Value;
            _cfg.HiddenElements = _hiddenCopy;
            if (_speedsCleared) _cfg.VideoSpeeds.Clear();
        }
    }
}
