// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Pluma
{
    /// <summary>
    /// Canal do Akauan. O pacote de teste traz, ao lado do Akauan.exe, um arquivo chamado "canal-teste": essa cópia
    /// usa outra pasta de dados ("Pluma Teste"), outro registro no Windows e outro nome na janela. Assim ela roda
    /// ao lado do Akauan normal (ou do instalado pela loja) sem misturar abas, favoritos e configurações.
    /// </summary>
    /// <summary>
    /// O Akauan instalado pela Microsoft Store (pacote MSIX). Lá dentro, o que se grava no registro do usuário fica numa
    /// cópia particular do pacote, que o resto do Windows não vê: o navegador padrão e a abertura com o Windows vêm
    /// declarados no manifesto do pacote (pasta Loja), e as telas do Akauan mandam para as Configurações do Windows.
    /// </summary>
    static class Packaged
    {
        /// <summary>Nome da família do pacote (null fora da Loja).</summary>
        public static readonly string FamilyName = ReadFamilyName();
        public static bool Yes => FamilyName != null;
        /// <summary>Id do aplicativo no manifesto (Loja\Package.appxmanifest).</summary>
        public const string AppId = "Akauan";
        /// <summary>Identidade do aplicativo para o Windows (tela de aplicativos padrão).</summary>
        public static string Aumid => FamilyName + "!" + AppId;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetCurrentPackageFamilyName(ref int length, StringBuilder name);

        static string ReadFamilyName()
        {
            try
            {
                int len = 0;
                if (GetCurrentPackageFamilyName(ref len, null) != 122 /* ERROR_INSUFFICIENT_BUFFER: há pacote */) return null;
                var sb = new StringBuilder(len);
                return GetCurrentPackageFamilyName(ref len, sb) == 0 ? sb.ToString() : null;
            }
            catch { return null; } // Windows sem pacotes, ou fora do Windows
        }

        /// <summary>Abre uma página das Configurações do Windows (ms-settings:...).</summary>
        public static void OpenSettings(string uri, string fallback = null)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true }); }
            catch (Exception ex)
            {
                if (fallback != null) { OpenSettings(fallback); return; }
                Log.Write("Abrir as Configurações do Windows: " + ex.Message);
            }
        }
    }

    static class Channel
    {
        public static readonly bool Test = !Packaged.Yes && DetectTest(); // a Loja só tem o Akauan de sempre
        /// <summary>"Akauan" ou "Akauan Teste": o nome que aparece (janela, telas, lista de navegadores do Windows).</summary>
        public static string Name => Test ? "Akauan Teste" : "Akauan";
        /// <summary>O nome na janela e na barra de tarefas. Na versão de testes leva o número, para não confundir uma cópia com outra.</summary>
        public static string Title => Test ? Name + " " + Program.Version : Name;
        /// <summary>
        /// "Pluma" ou "Pluma Teste": nome interno, de quando o navegador se chamava Pluma. Continua sendo o da pasta de
        /// dados e das chaves no registro do Windows, para quem já usava manter abas, favoritos, senhas e o registro de
        /// navegador padrão sem migração nenhuma. Não aparece em tela.
        /// </summary>
        public static string DataName => Test ? "Pluma Teste" : "Pluma";

        static bool DetectTest()
        {
            try { return File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "canal-teste")); }
            catch { return false; }
        }
    }

    static class Paths
    {
        /// <summary>
        /// Pasta de dados. Na versão da Loja, a pasta do próprio pacote (o Windows mandaria para lá de qualquer jeito
        /// o que fosse gravado em %LOCALAPPDATA%\Pluma; assim o caminho mostrado, como o do erros.log, é o de verdade).
        /// Ela some junto quando o Akauan é desinstalado.
        /// </summary>
        public static readonly string Root = Packaged.Yes
            ? Path.Combine(LocalData(), "Packages", Packaged.FamilyName, "LocalState")
            : Path.Combine(LocalData(), Channel.DataName);

        /// <summary>
        /// %LOCALAPPDATA%. A pergunta oficial ao Windows carrega boa parte do Explorer (shell32, windows.storage), e esta é a
        /// primeira coisa que o Akauan precisa saber. As variáveis do usuário dizem o mesmo; só valem se combinarem entre si
        /// (pasta do usuário + "\AppData\Local") e a pasta existir. Qualquer coisa diferente disso: pergunta ao Windows.
        /// </summary>
        static string LocalData()
        {
            try
            {
                string local = Environment.GetEnvironmentVariable("LOCALAPPDATA"), user = Environment.GetEnvironmentVariable("USERPROFILE");
                if (!string.IsNullOrEmpty(local) && !string.IsNullOrEmpty(user) && string.Equals(local, user + "\\AppData\\Local", StringComparison.OrdinalIgnoreCase) &&
                    user.Length > 3 && user[1] == ':' && user.IndexOf('~') < 0 && Directory.Exists(local)) return local;
            }
            catch { }
            return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }
        public static readonly string Profile = Path.Combine(Root, "Perfil");
        public static readonly string Lists = Path.Combine(Root, "listas");
        public static readonly string Config = Path.Combine(Root, "config.json");
        public static readonly string Session = Path.Combine(Root, "sessao.json");
        /// <summary>Marca deixada ao reabrir pela atualização do motor: a próxima abertura volta às mesmas abas.</summary>
        public static readonly string RestoreOnce = Path.Combine(Root, "reabrir-abas");
        /// <summary>Opções do motor em texto simples: o Akauan liga o motor antes de ler as configurações.</summary>
        public static readonly string EngineArgsFile = Path.Combine(Root, "motor.txt");
        public static readonly string LogFile = Path.Combine(Root, "erros.log");
    }

    static class Log
    {
        static readonly object Gate = new object();
        /// <summary>
        /// Versões de teste (1.5.4x) gravavam aqui, para depuração, os endereços das abas vistos pela janelinha das
        /// extensões. Aquilo não devia estar no registro: as linhas saem (uma vez; depois, nada a fazer).
        /// </summary>
        public static void ScrubDebugProbe()
        {
            try
            {
                lock (Gate)
                {
                    if (!File.Exists(Paths.LogFile)) return;
                    var lines = File.ReadAllLines(Paths.LogFile);
                    if (!lines.Any(l => l.Contains("Abas vistas pela janelinha"))) return;
                    File.WriteAllLines(Paths.LogFile, lines.Where(l => !l.Contains("Abas vistas pela janelinha")));
                }
            }
            catch { }
        }

        /// <summary>
        /// Cópias que o Akauan faz para ler as senhas do motor ou o histórico de outro navegador (um banco aberto não se lê
        /// direto). Elas são apagadas na hora; se o Akauan ou o Windows caiu bem no meio, sobrava uma na pasta temporária.
        /// </summary>
        public static void SweepTempCopies()
        {
            try
            {
                foreach (var what in new[] { "pluma-senhas-*", "pluma-import-*" })
                    foreach (var f in Directory.GetFiles(Path.GetTempPath(), what))
                        try { if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(f)).TotalHours > 1) File.Delete(f); } catch { }
            }
            catch { }
        }

        /// <summary>Junto com o histórico: o registro cita sites (bloqueios, avisos).</summary>
        public static void Clear() { try { lock (Gate) File.Delete(Paths.LogFile); } catch { } }

        public static void Write(string msg)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(Paths.Root);
                    var fi = new FileInfo(Paths.LogFile);
                    if (fi.Exists && fi.Length > 512 * 1024) fi.Delete();
                    File.AppendAllText(Paths.LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine);
                }
            }
            catch { }
        }
    }

    /// <summary>
    /// Gravação que não deixa o arquivo pela metade nem some com ele. Grava ao lado (.tmp), força a ida ao disco e troca
    /// de uma vez (File.Replace). Se a energia cair no meio, fica o arquivo antigo inteiro. Até a 1.5.66, cartões, senhas,
    /// favoritos e outros apagavam o original e depois moviam o novo: uma trava do antivírus entre os dois passos deixava
    /// só o .tmp, e o Akauan abria como se não houvesse cartões, favoritos ou extensões.
    /// </summary>
    static class AtomicFile
    {
        static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        public static void Write(string path, string text, Encoding encoding = null) =>
            Write(path, (encoding ?? Utf8NoBom).GetPreamble().Concat((encoding ?? Utf8NoBom).GetBytes(text ?? "")).ToArray());

        public static void Write(string path, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var tmp = path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true); // até o disco, antes da troca
            }
            Commit(tmp, path);
        }

        /// <summary>Põe o .tmp já gravado no lugar do arquivo, de uma vez.</summary>
        public static void Commit(string tmp, string path)
        {
            if (!File.Exists(path)) { File.Move(tmp, path); return; }
            try { File.Replace(tmp, path, null, true); }
            catch (IOException) { File.Copy(tmp, path, true); File.Delete(tmp); }              // (antivírus segurando o arquivo)
            catch (UnauthorizedAccessException) { File.Copy(tmp, path, true); File.Delete(tmp); }
        }
    }

    /// <summary>Os scripts que vão para toda página (agent.js, scriptlets.js), sem o peso que só serve para quem lê o código.</summary>
    static class ScriptText
    {
        /// <summary>
        /// Tira o recuo e as linhas que são só comentário ("// ..."). Cada quadro de cada página recebe uma cópia: um
        /// terço a menos para guardar e para o motor ler. As linhas continuam no mesmo lugar (só ficam vazias):
        /// um erro apontado na linha 1234 é a linha 1234 do arquivo. (Os scripts não têm texto de várias linhas,
        /// com crase ou barra no fim, onde isso mudaria o conteúdo.)
        /// </summary>
        public static string Compact(string js)
        {
            var sb = new StringBuilder(js.Length);
            int i = 0, n = js.Length;
            while (i < n)
            {
                int e = js.IndexOf('\n', i);
                if (e < 0) e = n;
                int a = i, b = e;
                while (a < b && (js[a] == ' ' || js[a] == '\t')) a++;
                while (b > a && (js[b - 1] == '\r' || js[b - 1] == ' ')) b--;
                bool comment = b - a >= 2 && js[a] == '/' && js[a + 1] == '/';
                if (!comment) sb.Append(js, a, b - a);
                if (e < n) sb.Append('\n');
                i = e + 1;
            }
            return sb.ToString();
        }

        /// <summary>
        /// Troca os caracteres acima de U+00FF por \uXXXX. O motor guarda um texto em 1 byte por letra só quando
        /// todas cabem no Latin-1; um "—" ou um "広" num canto do script dobrava o tamanho do script inteiro (1,2 MB
        /// com as regras +js) em cada processo de página. Dentro de texto e de expressão regular, \uXXXX vale o
        /// mesmo caractere; depois de uma barra ("\—"), só falta o "uXXXX".
        /// </summary>
        public static string Latin1(string js)
        {
            int i = 0;
            while (i < js.Length && js[i] <= 0xFF) i++;
            if (i == js.Length) return js;
            var sb = new StringBuilder(js.Length + 64);
            sb.Append(js, 0, i);
            for (; i < js.Length; i++)
            {
                char c = js[i];
                if (c <= 0xFF) { sb.Append(c); continue; }
                int bars = 0;
                for (int k = i - 1; k >= 0 && js[k] == '\\'; k--) bars++;
                sb.Append(bars % 2 == 1 ? "u" : "\\u").Append(((int)c).ToString("x4"));
            }
            return sb.ToString();
        }

        /// <summary>Texto JSON só com ASCII: o que passa de U+007E vira \uXXXX (só aparece dentro de textos do JSON).</summary>
        public static string AsciiJson(string json)
        {
            int i = 0;
            while (i < json.Length && json[i] <= 0x7E) i++;
            if (i == json.Length) return json;
            var sb = new StringBuilder(json.Length + 64);
            sb.Append(json, 0, i);
            for (; i < json.Length; i++)
            {
                char c = json[i];
                if (c <= 0x7E) sb.Append(c);
                else sb.Append("\\u").Append(((int)c).ToString("x4"));
            }
            return sb.ToString();
        }
    }

    static class Json
    {
        public static readonly JavaScriptSerializer S = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 512 };
        /// <summary>Para dados que vêm de sites: pequeno e raso.</summary>
        public static readonly JavaScriptSerializer Small = new JavaScriptSerializer { MaxJsonLength = 64 * 1024, RecursionLimit = 8 };

        /// <summary>JSON com mais de "max" níveis aninhados (só serviria para travar quem lê). Conta fora das aspas.</summary>
        public static bool TooDeep(string json, int max)
        {
            int depth = 0; bool str = false, esc = false;
            foreach (var c in json)
            {
                if (str) { if (esc) esc = false; else if (c == '\\') esc = true; else if (c == '"') str = false; continue; }
                if (c == '"') str = true;
                else if (c == '[' || c == '{') { if (++depth > max) return true; }
                else if (c == ']' || c == '}') depth--;
            }
            return false;
        }
        public static string Of(object o) => JsonLite.TryWrite(o, out var text) ? text : OfNet(o);
        /// <summary>Lê com o leitor leve; o que ele não aceitar vai para o do .NET (JsonLite.cs explica).</summary>
        public static T Read<T>(string text) => JsonLite.TryRead<T>(text, out var v) ? v : ReadNet<T>(text);
        // Separados de propósito: só citar o JavaScriptSerializer num método já faz o .NET carregar o System.Web para traduzi-lo.
        [MethodImpl(MethodImplOptions.NoInlining)] static string OfNet(object o) => S.Serialize(o);
        [MethodImpl(MethodImplOptions.NoInlining)] static T ReadNet<T>(string text) => S.Deserialize<T>(text);
    }

    /// <summary>Configurações do usuário (salvas em %LOCALAPPDATA%\Pluma\config.json).</summary>
    public class Config
    {
        // Geral
        public string SearchEngine { get; set; } = "google";
        public string HomePage { get; set; } = "";
        /// <summary>Ao abrir o Akauan: "restaurar" (abas da última vez), "branco" (página vazia) ou "pagina" (StartupPage).</summary>
        public string StartupMode { get; set; } = "restaurar";
        public string StartupPage { get; set; } = "";
        public bool SearchSuggestions { get; set; } = true;
        public bool ShowFavoritesBar { get; set; } = true;
        public bool ImportOffered { get; set; } = false;

        // Bloqueio
        public bool ListAds { get; set; } = true;
        public bool ListTrackers { get; set; } = true;
        public bool ListAnnoyances { get; set; } = true;
        public bool ListRegional { get; set; } = true;
        public bool ListMalware { get; set; } = true;
        /// <summary>Listas do uBlock Origin (uAssets): regras gerais, consertos rápidos e desbloqueios.</summary>
        public bool ListUBlock { get; set; } = true;
        public List<string> BlockingDisabledSites { get; set; } = new List<string>();

        // Segurança
        // Sites protegidos: o Akauan não interfere em nada (sem script, sem bloqueio, sem pré-busca).
        public List<string> ProtectedSites { get; set; } = new List<string>
        {
            "gov.br", "jus.br", "mp.br", "bb.com.br", "itau.com.br", "bradesco.com.br", "santander.com.br",
            "nubank.com.br", "inter.co", "bancointer.com.br", "c6bank.com.br", "sicoob.com.br", "sicredi.com.br",
            "btgpactual.com", "xpi.com.br", "mercadopago.com.br", "picpay.com", "paypal.com", "banrisul.com.br",
            "safra.com.br", "original.com.br", "bancopan.com.br", "neon.com.br", "pagbank.com.br", "rico.com.vc",
        };
        public bool BlockPopups { get; set; } = true;
        public List<string> PopupAllowedSites { get; set; } = new List<string>();

        // Filtro de palavras ("câncer" = palavra exata; "câncer*" = palavra e derivadas)
        public List<string> FilteredWords { get; set; } = new List<string>();

        // Vídeo
        public bool BlockAutoplay { get; set; } = true;
        public List<string> AutoplayAllowedSites { get; set; } = new List<string>
        {
            "youtube.com", "vimeo.com", "twitch.tv", "netflix.com", "primevideo.com", "disneyplus.com",
            "max.com", "globoplay.globo.com", "tv.apple.com", "dailymotion.com", "kick.com",
            "meet.google.com", "teams.microsoft.com", "teams.live.com", "zoom.us", "web.whatsapp.com",
        };
        public bool BlockAv1 { get; set; } = true;
        /// <summary>YouTube sem o modo ambiente (brilho em volta do vídeo) e sem as animações dos botões.</summary>
        public bool YouTubeLite { get; set; } = true;
        public bool EmbedsOnDemand { get; set; } = true;
        /// <summary>Bloqueio de rede feito dentro do motor (mais leve). Mudar exige reabrir o Akauan.</summary>
        public bool EngineBlocking { get; set; } = true;
        /// <summary>Tira parâmetros de rastreio dos endereços (utm_, fbclid...) e pula redirecionamentos de rastreio.</summary>
        public bool CleanLinks { get; set; } = true;
        /// <summary>Anúncios do YouTube (dados do vídeo, página e pular/acelerar). Respeita o bloqueio desligado por site.</summary>
        public bool YouTubeAds { get; set; } = true;
        /// <summary>Desligado sozinho se o motor não puser o script do Akauan nas páginas montadas no clique.</summary>
        public bool PrerenderOff { get; set; } = false;
        public Dictionary<string, double> VideoSpeeds { get; set; } = new Dictionary<string, double>();

        // Desempenho
        public bool Prefetch { get; set; } = true;
        public bool PreloadConnections { get; set; } = true; // adiantar DNS/conexão do que você digita e dos favoritos
        public int SuspendMinutesPlugged { get; set; } = 3;
        /// <summary>Tela dividida: onde fica a divisória (0,5 = no meio).</summary>
        public double SplitRatio { get; set; } = 0.5;
        public int SuspendMinutesBattery { get; set; } = 1;
        /// <summary>Otimizador automático: abas escondidas que seguem gastando processador congelam antes do tempo.</summary>
        public bool AutoOptimize { get; set; } = true;
        /// <summary>Em lojas: "Comparar preço" na página de um produto.</summary>
        public bool ShopHints { get; set; } = true;
        /// <summary>O aviso acima da página (primeira vez em cada loja). Desligado, sobra só a etiqueta.</summary>
        public bool ShopNotice { get; set; } = true;
        /// <summary>Lojas onde o aviso de compras não aparece ("Não mostrar nesta loja").</summary>
        public List<string> ShopMutedSites { get; set; } = new List<string>();
        /// <summary>Memória de preços: anotar os preços dos produtos abertos (só neste computador) e avisar se já viu mais barato.</summary>
        public bool PriceMemory { get; set; } = true;
        /// <summary>Avisar quando a loja (o site da página de produto ou de pagamento) foi registrada há menos de 90 dias.</summary>
        public bool StoreAgeAlert { get; set; } = true;
        public bool PaymentCheck { get; set; } = true;  // conferir Pix e boleto antes de pagar
        public bool LookalikeAlert { get; set; } = true; // site que usa o nome de uma marca sem ser o oficial
        public List<string> LookalikeTrusted { get; set; } = new List<string>(); // "confio neste site"
        /// <summary>Ao abrir um PDF, avisar que dá para editá-lo (até a pessoa escolher "Não mostrar mais").</summary>
        public bool PdfEditHint { get; set; } = true;
        public bool PrivateHint { get; set; } = true;   // aviso ao abrir uma janela anônima
        /// <summary>Cartões guardados no Akauan: oferecer o preenchimento nos campos de cartão (com o Windows Hello).</summary>
        public bool CardFill { get; set; } = true;
        /// <summary>Cartão novo digitado numa compra: oferecer guardar no Akauan.</summary>
        public bool CardSaveOffer { get; set; } = true;
        /// <summary>Botões de música (anterior, tocar/pausar, próxima) na miniatura da barra de tarefas.</summary>
        public bool MediaBar { get; set; } = true;
        /// <summary>Sites onde o Akauan não oferece guardar cartão ("Nunca neste site").</summary>
        public List<string> CardNeverSites { get; set; } = new List<string>();
        public bool ReducedMotion { get; set; } = true;
        /// <summary>GIFs e outras imagens animadas tocam uma volta e param (ideia do Safari). Vale ao reabrir.</summary>
        public bool AnimatedImagesOnce { get; set; } = false;
        /// <summary>
        /// Desliga a "cópia acessível" das páginas, que o motor monta para leitores de tela e que outros programas
        /// (lupa, controle por voz, utilitários que leem a tela) acabam ligando sem precisar. Fica de fora sozinho
        /// quando o Windows informa um leitor de tela ativo.
        /// </summary>
        public bool AccessibilityOff { get; set; } = true;
        /// <summary>Outra janela cobrindo o Akauan inteiro (jogo, vídeo em tela cheia): a página para de desenhar.</summary>
        public bool HideWhenCovered { get; set; } = true;
        /// <summary>Botão "Traduzir" na barra de endereço em páginas de outro idioma.</summary>
        public bool TranslateOffer { get; set; } = true;
        /// <summary>Idiomas (código: en, es...) que o Akauan traduz sozinho ao abrir a página.</summary>
        public List<string> AutoTranslateLangs { get; set; } = new List<string>();
        /// <summary>Inicialização rápida: o Akauan abre escondido no login e fica pronto (como a do Edge).</summary>
        public bool QuickStart { get; set; } = false;
        /// <summary>Largura máxima dos favoritos na barra: "normal", "media", "estreita" ou "icone" (só o ícone).</summary>
        public string FavWidth { get; set; } = "normal";
        /// <summary>Salvar em PDF: perguntar onde salvar cada vez (falso: direto em PdfFolder).</summary>
        public bool PdfAsk { get; set; } = true;
        public string PdfFolder { get; set; } = "";
        /// <summary>Ordem dos botões PDF, leitura e bloqueio na barra (arrastáveis). Vazio = a ordem original.</summary>
        public string ToolbarOrder { get; set; } = "";
        /// <summary>Largura da barra de endereço (em pixels a 100%); 0 = todo o espaço livre.</summary>
        public int AddressWidth { get; set; }
        /// <summary>Com a barra mais estreita: onde fica o espaço que sobra (0 = tudo à esquerda, 1 = tudo à direita).</summary>
        public double AddressOffset { get; set; } = 0.5;
        /// <summary>Barra com espaço livre: o vão antes de cada item, como fração do espaço livre ("chave=0,25;...").</summary>
        public string ToolbarGaps { get; set; } = "";
        /// <summary>Botões da barra ocultados pelo botão direito ("pdf", "leitura", "dividir", "downloads"...).</summary>
        public List<string> HiddenToolbarItems { get; set; } = new List<string>();
        public bool SmoothScrollingOff { get; set; } = true;
        public bool ZeroCopy { get; set; } = true;
        public int DiskCacheMB { get; set; } = 1024;

        // Elementos escondidos manualmente: site -> seletores CSS
        public Dictionary<string, List<string>> HiddenElements { get; set; } = new Dictionary<string, List<string>>();

        public static Config Load()
        {
            try
            {
                if (File.Exists(Paths.Config))
                {
                    var c = Json.Read<Config>(File.ReadAllText(Paths.Config, Encoding.UTF8));
                    if (c != null) return c.Normalize();
                }
            }
            catch (Exception ex) { Log.Write("Configuração inválida, usando padrão: " + ex.Message); }
            return new Config();
        }

        Config Normalize()
        {
            BlockingDisabledSites = BlockingDisabledSites ?? new List<string>();
            FilteredWords = FilteredWords ?? new List<string>();
            AutoplayAllowedSites = AutoplayAllowedSites ?? new List<string>();
            ProtectedSites = ProtectedSites ?? new List<string>();
            PopupAllowedSites = PopupAllowedSites ?? new List<string>();
            VideoSpeeds = VideoSpeeds ?? new Dictionary<string, double>();
            HiddenElements = HiddenElements ?? new Dictionary<string, List<string>>();
            ShopMutedSites = ShopMutedSites ?? new List<string>();
            LookalikeTrusted = LookalikeTrusted ?? new List<string>();
            CardNeverSites = CardNeverSites ?? new List<string>();
            AutoTranslateLangs = AutoTranslateLangs ?? new List<string>();
            HiddenToolbarItems = HiddenToolbarItems ?? new List<string>();
            // Sites digitados com acento (versões até a 1.5.66 guardavam assim): em punycode, como o motor entrega.
            List<string> Ascii(List<string> l) => l.Select(x => Url.AsciiHost(x)).Distinct().ToList();
            ProtectedSites = Ascii(ProtectedSites);
            BlockingDisabledSites = Ascii(BlockingDisabledSites);
            PopupAllowedSites = Ascii(PopupAllowedSites);
            AutoplayAllowedSites = Ascii(AutoplayAllowedSites);
            ShopMutedSites = Ascii(ShopMutedSites);
            LookalikeTrusted = Ascii(LookalikeTrusted);
            CardNeverSites = Ascii(CardNeverSites);
            SuspendMinutesPlugged = Math.Max(1, Math.Min(240, SuspendMinutesPlugged));
            SuspendMinutesBattery = Math.Max(1, Math.Min(240, SuspendMinutesBattery));
            DiskCacheMB = Math.Max(0, Math.Min(20000, DiskCacheMB));
            return this;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Paths.Root);
                SaveQueue.Write(Paths.Config, Json.Of(this)); // escrita fora da thread da janela (SaveQueue.cs)
            }
            catch (Exception ex) { Log.Write("Falha ao salvar configuração: " + ex.Message); }
            SaveEngineArgs();
        }

        /// <summary>
        /// Guarda as opções do motor num arquivo de texto de duas linhas. Na abertura, o Akauan lê só isso e já
        /// liga o motor, sem esperar o leitor de JSON carregar e interpretar as configurações inteiras.
        /// </summary>
        static string _engineArgsOnDisk;

        public void SaveEngineArgs()
        {
            try
            {
                var text = EngineArgs() + "\n" + (ExtensionsNeeded() ? "1" : "0");
                if (text == _engineArgsOnDisk) return; // igual ao que já está no disco: nem lê o arquivo
                if (!File.Exists(Paths.EngineArgsFile) || File.ReadAllText(Paths.EngineArgsFile) != text) File.WriteAllText(Paths.EngineArgsFile, text);
                _engineArgsOnDisk = text;
            }
            catch { }
        }

        /// <summary>Opções do motor que vêm das configurações (as que valem ao reabrir o Akauan).</summary>
        public const string AccessibilityOffArg = "--disable-renderer-accessibility";

        /// <summary>O motor precisa aceitar extensões: a de bloqueio do Akauan ou as que a pessoa instalou.</summary>
        public bool ExtensionsNeeded() => EngineBlocking || Extensions.List.Count > 0;

        public string EngineArgs()
        {
            var args = new List<string>();
            if (ZeroCopy) args.Add("--enable-zero-copy");
            if (SmoothScrollingOff) args.Add("--disable-smooth-scrolling");
            if (ReducedMotion) args.Add("--force-prefers-reduced-motion");
            if (AnimatedImagesOnce) args.Add("--blink-settings=imageAnimationPolicy=1"); // uma volta e para
            if (AccessibilityOff) args.Add(AccessibilityOffArg);
            if (DiskCacheMB > 0) args.Add("--disk-cache-size=" + ((long)DiskCacheMB * 1024 * 1024).ToString(System.Globalization.CultureInfo.InvariantCulture));
            return string.Join(" ", args);
        }

        /// <summary>Opções do motor guardadas (null se ainda não existem).</summary>
        public static bool TryReadEngineArgs(out string args, out bool extensions)
        {
            args = null; extensions = true;
            try
            {
                if (!File.Exists(Paths.EngineArgsFile)) return false;
                var text = File.ReadAllText(Paths.EngineArgsFile);
                _engineArgsOnDisk = text; // SaveEngineArgs, logo depois na abertura, não precisa ler de novo
                var lines = text.Split('\n');
                if (lines.Length < 2) return false;
                args = lines[0].Trim();
                extensions = lines[1].Trim() == "1";
                return true;
            }
            catch { return false; }
        }

        public string SearchUrl(string q)
        {
            string b = SearchEngine == "duckduckgo" ? "https://duckduckgo.com/?q="
                     : SearchEngine == "bing" ? "https://www.bing.com/search?q="
                     : "https://www.google.com/search?q=";
            return b + Uri.EscapeDataString(q);
        }

        /// <summary>
        /// Busca de preços no buscador escolhido: aba de compras do Google ou do Bing (preços de várias lojas
        /// lado a lado); o DuckDuckGo não tem, então vai uma busca normal.
        /// </summary>
        public string ShoppingUrl(string name, string gtin)
        {
            if (SearchEngine == "bing") return "https://www.bing.com/shop?q=" + Uri.EscapeDataString(name);
            if (SearchEngine == "duckduckgo") return "https://duckduckgo.com/?q=" + Uri.EscapeDataString(name + L.T(" preço"));
            // No Google, o código de barras acha o mesmo produto em todas as lojas (o nome varia de loja para loja).
            return "https://www.google.com/search?udm=28&q=" + Uri.EscapeDataString(string.IsNullOrEmpty(gtin) ? name : gtin);
        }

        public bool IsBlockingDisabled(string host) => Url.MatchesAny(host, BlockingDisabledSites);
        public bool IsProtected(string host) => Url.MatchesAny(host, ProtectedSites);
        public bool IsPopupAllowed(string host) => Url.MatchesAny(host, PopupAllowedSites);
    }

    public class SessionTab { public string Url { get; set; } public string Title { get; set; } public string Account { get; set; } }
    public class Session
    {
        public List<SessionTab> Tabs { get; set; } = new List<SessionTab>();
        public int Active { get; set; }
    }

    static class Url
    {
        /// <summary>Extrai o host de uma URL sem criar objetos (roda em toda requisição).</summary>
        public static string Host(string url)
        {
            if (url == null) return "";
            int s = url.IndexOf("://", StringComparison.Ordinal);
            if (s < 0) return "";
            s += 3;
            int e = s, at = -1;
            while (e < url.Length)
            {
                char c = url[e];
                // "\" vale como "/" para o motor (https://golpe.com\@banco.com.br/ abre golpe.com).
                if (c == '/' || c == '?' || c == '#' || c == '\\') break;
                if (c == '@') at = e;
                e++;
            }
            if (at >= 0) s = at + 1;
            // "[::1]:8080": os dois-pontos de dentro dos colchetes são do endereço; a porta vem depois deles.
            int from = s;
            if (s < e && url[s] == '[') { int close = url.IndexOf(']', s); if (close > 0 && close < e) from = close; }
            int colon = url.IndexOf(':', from);
            if (colon >= 0 && colon < e && (url[s] != '[' || from > s)) e = colon;
            // "doubleclick.net." é o mesmo site que "doubleclick.net" (o ponto final escaparia das listas).
            return url.Substring(s, e - s).ToLowerInvariant().TrimEnd('.');
        }

        /// <summary>Chave do site para configurações (sem "www.").</summary>
        public static string SiteKey(string host)
        {
            if (string.IsNullOrEmpty(host)) return "";
            return host.StartsWith("www.", StringComparison.Ordinal) ? host.Substring(4) : host;
        }

        static readonly HashSet<string> SecondLevel = new HashSet<string>(StringComparer.Ordinal)
        {
            "com.br", "net.br", "org.br", "gov.br", "jus.br", "mp.br", "leg.br", "edu.br", "art.br", "blog.br",
            "app.br", "def.br", "mil.br", "tv.br", "co.uk", "org.uk", "ac.uk", "gov.uk", "com.au", "net.au",
            "org.au", "co.jp", "com.ar", "com.mx", "co.nz", "co.in", "com.cn", "com.tr", "co.za", "com.co",
            "com.pe", "com.pt", "com.es",
        };

        /// <summary>
        /// Hospedagens onde qualquer um abre uma página na hora: cada endereço dentro delas é de uma pessoa diferente. É onde
        /// moram muitas páginas falsas ("itau-seguro.wixsite.com"), e a idade do endereço da hospedagem não diz nada sobre elas.
        /// </summary>
        static readonly HashSet<string> Platforms = new HashSet<string>(StringComparer.Ordinal)
        {
            "github.io", "gitlab.io", "blogspot.com", "pages.dev", "workers.dev", "r2.dev", "trycloudflare.com", "netlify.app", "vercel.app",
            "web.app", "firebaseapp.com", "appspot.com", "herokuapp.com", "azurewebsites.net", "cloudfront.net", "onrender.com", "fly.dev", "deno.dev",
            "surge.sh", "replit.app", "replit.dev", "repl.co", "glitch.me", "ondigitalocean.app", "ngrok.io", "ngrok.app", "ngrok-free.app",
            "ngrok-free.dev", "wixsite.com", "wixstudio.com", "editorx.io", "weebly.com", "webflow.io", "framer.app", "framer.website", "framer.ai",
            "godaddysites.com", "square.site", "myshopify.com", "carrd.co", "notion.site", "bubbleapps.io", "hostingersite.com", "zyrosite.com",
            "000webhostapp.com", "lovable.app", "lovableproject.com", "base44.app", "bolt.host", "wordpress.com", "mystrikingly.com", "jimdosite.com",
            "jimdofree.com", "webnode.page", "site123.me", "tiiny.site", "yolasite.com", "softr.app", "duckdns.org", "ddns.net", "hopto.org",
            "zapto.org", "sytes.net",
        };

        // Hospedagens em que o endereço tem mais partes ("nome.s3.sa-east-1.amazonaws.com"): o site é o endereço inteiro.
        static readonly HashSet<string> DeepPlatforms = new HashSet<string>(StringComparer.Ordinal)
        {
            "amazonaws.com", "windows.net", "azurestaticapps.net", "run.app", "digitaloceanspaces.com", "backblazeb2.com", "linodeobjects.com", "canva.site",
        };
        static readonly HashSet<string> BrPlatforms = new HashSet<string>(StringComparer.Ordinal)
        {
            "mercadoshops.com.br", "blogspot.com.br", "lojavirtualnuvem.com.br", "lojaintegrada.com.br", "webnode.com.br",
        };

        /// <summary>O endereço é de alguém dentro de uma hospedagem dessas?</summary>
        public static bool OnPlatform(string host)
        {
            var site = Registrable(host);
            int dot = site.IndexOf('.');
            if (dot < 0) return false;
            var rest = site.Substring(dot + 1);
            if (Platforms.Contains(rest) || BrPlatforms.Contains(rest)) return true;
            int last = site.LastIndexOf('.'), second = last > 0 ? site.LastIndexOf('.', last - 1) : -1;
            return second >= 0 && DeepPlatforms.Contains(site.Substring(second + 1));
        }

        /// <summary>O final do endereço que não é da pessoa: ".com.br", ".wixsite.com", ".amazonaws.com" (com o ponto).</summary>
        public static string Ending(string host)
        {
            var site = Registrable(host);
            int last = site.LastIndexOf('.'), second = last > 0 ? site.LastIndexOf('.', last - 1) : -1;
            // Nessas, o site é o endereço inteiro: o que vem antes da hospedagem ("login.itau.s3") é todo da pessoa.
            if (second >= 0 && DeepPlatforms.Contains(site.Substring(second + 1))) return site.Substring(second);
            int dot = site.IndexOf('.');
            return dot < 0 ? "" : site.Substring(dot);
        }

        /// <summary>Domínio "registrável" aproximado (ex.: noticias.uol.com.br -> uol.com.br).</summary>
        public static string Registrable(string host)
        {
            if (string.IsNullOrEmpty(host)) return "";
            int last = host.LastIndexOf('.');
            if (last <= 0) return host;
            int second = host.LastIndexOf('.', last - 1);
            if (second < 0) return host;
            var tail = host.Substring(second + 1);
            if (SecondLevel.Contains(tail))
            {
                int third = host.LastIndexOf('.', second - 1);
                if (third < 0) return host;
                var site = host.Substring(third + 1);
                if (tail != "com.br" || !BrPlatforms.Contains(site)) return site;
                int fourth = host.LastIndexOf('.', third - 1);
                return fourth < 0 ? host : host.Substring(fourth + 1);
            }
            if (Platforms.Contains(tail))
            {
                int third = host.LastIndexOf('.', second - 1);
                return third < 0 ? host : host.Substring(third + 1);
            }
            return DeepPlatforms.Contains(tail) ? host : tail;
        }

        public static bool MatchesAny(string host, IEnumerable<string> sites)
        {
            if (string.IsNullOrEmpty(host)) return false;
            foreach (var s0 in sites)
            {
                var s = SiteKey((s0 ?? "").Trim().ToLowerInvariant());
                if (s.Length == 0) continue;
                if (host == s || host.EndsWith("." + s, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        // Sem RegexOptions.Compiled: compilar gera código na hora (Reflection.Emit) já na abertura, e estas rodam
        // poucas vezes (o que você digita no endereço), onde a versão interpretada é igualmente instantânea.
        static readonly Regex Scheme = new Regex(@"^[a-zA-Z][a-zA-Z0-9+.\-]*:");
        static readonly Regex HostLike = new Regex(@"^(localhost|[^\s/:?#]+\.(?:[a-zA-Z]{2,}|xn--[a-zA-Z0-9-]{2,})|\d{1,3}(\.\d{1,3}){3}|\[[0-9a-fA-F:]+\])(:\d+)?([/?#].*)?$");

        /// <summary>Transforma o que foi digitado na barra em endereço ou pesquisa.</summary>
        public static string FromInput(string input, Config cfg)
        {
            var s = (input ?? "").Trim();
            if (s.Length == 0) return null;
            // "javascript:", "data:" e afins colados na barra rodariam código na página aberta (golpe comum:
            // "cole isto na barra de endereço"). Como no Chrome, nunca são abertos pela barra: viram pesquisa.
            if (IsDangerousScheme(s)) return cfg.SearchUrl(s);
            if (s.IndexOf(' ') < 0)
            {
                if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    s.StartsWith("about:", StringComparison.OrdinalIgnoreCase) || s.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
                    s.StartsWith("edge://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("view-source:", StringComparison.OrdinalIgnoreCase))
                    return s;
                if (HostLike.IsMatch(s) && LooksLikeAddress(s)) return (s.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) ? "http://" : "https://") + s;
                if (Scheme.IsMatch(s) && s.Contains("://")) return s;
            }
            return cfg.SearchUrl(s);
        }

        // Terminações de rede local que não estão na lista pública, mas que intranets e roteadores usam.
        static readonly HashSet<string> LocalTlds = new HashSet<string>(StringComparer.Ordinal)
        {
            "local", "lan", "internal", "intranet", "corp", "home", "localdomain", "test",
        };

        /// <summary>
        /// "nome.algo" digitado sem https:// é endereço? Sim se a terminação existe (.com, .br, .app...), se é endereço
        /// de rede local, IP, ou se vem com caminho ou porta ("servidor.empresa/pagina", "app.lan:8080"). Não para
        /// "relatorio.pdf", "node.js", "arquivo.docx": isso vira pesquisa (antes virava https://relatorio.pdf e erro).
        /// </summary>
        static bool LooksLikeAddress(string s)
        {
            if (s.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) || s.StartsWith("[", StringComparison.Ordinal)) return true;
            int end = s.IndexOfAny(new[] { '/', '?', '#', ':' });
            var host = (end < 0 ? s : s.Substring(0, end)).TrimEnd('.').ToLowerInvariant();
            if (System.Net.IPAddress.TryParse(host, out _)) return true;
            int dot = host.LastIndexOf('.');
            var tld = dot >= 0 ? host.Substring(dot + 1) : host;
            if (Tlds.Known(tld) || LocalTlds.Contains(tld)) return true;
            // Com caminho ou porta, a pessoa quis um endereço (rede da empresa, terminação nova).
            return end >= 0 && end < s.Length - 1 && (s[end] == '/' || s[end] == ':');
        }

        /// <summary>
        /// Nome de site em ASCII (punycode): "café.com.br" vira "xn--caf-dma.com.br". O motor sempre entrega os
        /// endereços assim; um site com acento digitado nas Configurações nunca casava com eles (e derrubava as regras
        /// do bloqueio no motor, que só aceitam ASCII).
        /// </summary>
        public static string AsciiHost(string host)
        {
            if (string.IsNullOrEmpty(host)) return host ?? "";
            bool ascii = true;
            foreach (var c in host) if (c > 0x7e) { ascii = false; break; }
            if (ascii) return host;
            try { return new IdnMapping().GetAscii(host.Trim().TrimEnd('.')).ToLowerInvariant(); }
            catch { return host; }
        }

        /// <summary>
        /// Endereço vindo de fora (link clicado em outro programa, arquivo .html aberto com o Akauan). Caminhos de
        /// arquivo viram "file:///..."; esquemas perigosos são descartados (null).
        /// </summary>
        public static string FromArg(string arg)
        {
            var s = (arg ?? "").Trim().Trim('"');
            if (s.Length == 0 || IsDangerousScheme(s)) return null;
            bool drive = s.Length >= 3 && char.IsLetter(s[0]) && s[1] == ':' && (s[2] == '\\' || s[2] == '/');
            if (drive || s.StartsWith("\\\\", StringComparison.Ordinal))
            {
                try { return new Uri(s).AbsoluteUri; } catch { return null; }
            }
            return s;
        }

        public static bool IsDangerousScheme(string url)
        {
            var t = (url ?? "").TrimStart();
            // Remove espaços e controles escondidos no meio (ex.: "java\tscript:"), que o motor também ignora.
            var sb = new System.Text.StringBuilder();
            foreach (var c in t) { if (c > ' ' && c != '\u00a0') sb.Append(char.ToLowerInvariant(c)); if (sb.Length > 16) break; }
            var k = sb.ToString();
            return k.StartsWith("javascript:", StringComparison.Ordinal) || k.StartsWith("data:", StringComparison.Ordinal) ||
                   k.StartsWith("vbscript:", StringComparison.Ordinal) || k.StartsWith("blob:", StringComparison.Ordinal) ||
                   k.StartsWith("filesystem:", StringComparison.Ordinal);
        }

        /// <summary>Endereço comum de site (http ou https).</summary>
        public static bool IsWeb(string url) =>
            url != null && (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase));

        /// <summary>Texto mostrado na barra de endereço.</summary>
        public static string Display(string url)
        {
            if (string.IsNullOrEmpty(url) || url == "about:blank") return "";
            return url;
        }
    }

    /// <summary>O que o indicador da barra de endereço mostra.</summary>
    enum SiteSecurity { None, Secure, Insecure, BadCertificate, Suspicious, Local, File }

    static class Security
    {
        /// <summary>
        /// Classifica o endereço. "Suspicious" = domínio com letras de outros alfabetos que imitam as latinas
        /// (ex.: "а" cirílico no lugar de "a"), truque comum para falsificar sites de banco.
        /// </summary>
        public static SiteSecurity Evaluate(string url, out string unicodeHost)
        {
            unicodeHost = null;
            if (string.IsNullOrEmpty(url) || url == "about:blank") return SiteSecurity.None;
            if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return SiteSecurity.File;
            var host = Url.Host(url);
            if (host.Length == 0) return SiteSecurity.None;
            if (IsLocal(host)) return SiteSecurity.Local;
            if (host.IndexOf("xn--", StringComparison.Ordinal) >= 0)
            {
                try { unicodeHost = new IdnMapping().GetUnicode(host); } catch { unicodeHost = host; }
                if (IdnSuspicious(unicodeHost)) return SiteSecurity.Suspicious;
            }
            if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return HasBadCertificate(url) ? SiteSecurity.BadCertificate : SiteSecurity.Secure;
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return SiteSecurity.Insecure;
            return SiteSecurity.None;
        }

        // Sites cujo certificado o motor recusou desde que o Akauan abriu. Quem escolhe "continuar mesmo assim" não pode ver
        // um cadeado: a conexão é criptografada, mas não se sabe com quem.
        // Vale para o site e a porta: o certificado errado de "banco.com:8443" não mancha o banco. A marca sai quando o
        // motor confirma que o certificado passou a ser bom (era o portal do Wi-Fi do hotel): MainForm.RecheckCertificateAsync.
        static readonly HashSet<string> BadCertificates = new HashSet<string>(StringComparer.Ordinal);
        static string Place(string url) => Uri.TryCreate(url ?? "", UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant() + ":" + u.Port : "";
        public static bool HasBadCertificate(string url) => BadCertificates.Count > 0 && BadCertificates.Contains(Place(url));
        public static void MarkBadCertificate(string url) { var p = Place(url); if (p.Length > 0) BadCertificates.Add(p); }
        public static void ClearBadCertificate(string url) => BadCertificates.Remove(Place(url));

        /// <summary>Este computador? "127." no começo não basta: "127.algumsite.com" é um site comum.</summary>
        static bool IsLocal(string host) =>
            host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal) || host == "[::1]" ||
            (host.StartsWith("127.", StringComparison.Ordinal) && System.Net.IPAddress.TryParse(host, out var ip) && System.Net.IPAddress.IsLoopback(ip));

        // Letras de outros alfabetos que, em minúsculas, passam por latinas (а, е, о, р, с, х cirílicos; ο, ν, ρ gregos...),
        // perto da lista que o Chrome usa para o mesmo fim.
        const string CyrillicLookalikes = "\u0430\u0441\u0501\u0435\u050d\u04bb\u0456\u0458\u04cf\u043e\u0440\u051b\u0455\u051d\u0445\u0443\u044c\u04bd\u043f\u0433\u0475\u0461";
        const string GreekLookalikes = "\u03b1\u03b5\u03b9\u03ba\u03bd\u03bf\u03c1\u03c4\u03c5\u03c7\u03c9\u03f2";
        // Latinas fora do Latin-1 que imitam letras comuns (ı sem pingo, ɑ, ɡ, ɩ...).
        const string LatinLookalikes = "\u0131\u0237\u0251\u0261\u0269\u026a\u0274\u0280\u028f\u1d00\u1d04\u1d05\u1d07\u1d0a\u1d0b\u1d0d\u1d0f\u1d18\u1d1b\u1d1c\u1d20\u1d21\u1d22";

        enum Script { None, Latin, Cyrillic, Greek, Other }

        static Script ScriptOf(char c)
        {
            if (!char.IsLetter(c)) return Script.None;
            if (c < 0x250 || (c >= 0x1D00 && c <= 0x1D7F) || (c >= 0x1E00 && c <= 0x1EFF)) return Script.Latin;
            if (c >= 0x400 && c <= 0x52F) return Script.Cyrillic;
            if (c >= 0x370 && c <= 0x3FF) return Script.Greek;
            if (c >= 0x250 && c <= 0x2AF) return Script.Latin; // IPA
            return Script.Other;
        }

        /// <summary>
        /// Domínio que imita outro com letras parecidas. Suspeito quando um mesmo trecho do nome (entre pontos):
        ///  · mistura o alfabeto latino com o cirílico ou o grego ("pаypal" com "а" cirílico), ou cirílico com grego;
        ///  · é todo cirílico ou grego só com letras que passam por latinas ("аррӏе", "ѕсоре"), fora de terminação no
        ///    próprio alfabeto (.рф, .бг, .ελ...);
        ///  · usa uma latina rara que imita uma comum (ı sem pingo, ɑ, ɡ), exceto o ı em sites .tr e .az.
        /// Até a 1.5.66, qualquer letra acima do Latin-1 marcava o site: domínios legítimos em russo, grego, chinês,
        /// japonês, árabe, polonês, tcheco ou turco ficavam sempre com "Endereço suspeito".
        /// </summary>
        public static bool IdnSuspicious(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            var labels = host.ToLowerInvariant().Split('.');
            var tld = labels[labels.Length - 1];
            Script tldScript = Script.None;
            foreach (var c in tld) { var sc = ScriptOf(c); if (sc != Script.None) { tldScript = sc; break; } }
            bool turkic = tld == "tr" || tld == "az";
            for (int li = 0; li < labels.Length; li++)
            {
                var label = labels[li];
                bool latin = false, cyr = false, greek = false, allLook = true, any = false;
                foreach (var c in label)
                {
                    var sc = ScriptOf(c);
                    if (sc == Script.None) continue;
                    any = true;
                    if (sc == Script.Latin)
                    {
                        latin = true;
                        if (LatinLookalikes.IndexOf(c) >= 0 && !(c == '\u0131' && turkic)) return true;
                    }
                    else if (sc == Script.Cyrillic) { cyr = true; if (CyrillicLookalikes.IndexOf(c) < 0) allLook = false; }
                    else if (sc == Script.Greek) { greek = true; if (GreekLookalikes.IndexOf(c) < 0) allLook = false; }
                    else allLook = false;
                }
                if (!any) continue;
                if (latin && (cyr || greek)) return true;
                if (cyr && greek) return true;
                if ((cyr || greek) && !latin && allLook && li < labels.Length - 1 &&
                    !(cyr && tldScript == Script.Cyrillic) && !(greek && tldScript == Script.Greek)) return true;
            }
            return false;
        }

        /// <summary>Letras fora do alfabeto latino (acentos do português são latinos e não contam).</summary>
        public static bool HasForeignLetters(string s)
        {
            foreach (var c in s)
                if (c >= 0x100 && char.IsLetter(c)) return true; // o português usa só o latim básico (até 0xFF): "ı" turco, "ł"... contam
            return false;
        }
    }

    /// <summary>Mesma regra do filtro de palavras do script da página, para os títulos das abas.</summary>
    sealed class WordFilter
    {
        readonly Regex _rx;
        public WordFilter(IEnumerable<string> words)
        {
            var parts = new List<string>();
            foreach (var w0 in words)
            {
                var w = (w0 ?? "").Trim();
                if (w.Length == 0) continue;
                bool prefix = w.EndsWith("*", StringComparison.Ordinal);
                w = Normalize(w.TrimEnd('*').Trim());
                if (w.Length == 0) continue;
                var p = Regex.Replace(Regex.Escape(w), @"(\\ )+|\s+", @"\s+");
                parts.Add(prefix ? p : p + "(?![a-z0-9])");
            }
            if (parts.Count > 0)
                _rx = new Regex("(?:^|[^a-z0-9])(?:" + string.Join("|", parts) + ")", RegexOptions.CultureInvariant);
        }

        public bool Matches(string text) => _rx != null && !string.IsNullOrEmpty(text) && _rx.IsMatch(Normalize(text));
        public bool MatchesNormalized(string norm) => _rx != null && !string.IsNullOrEmpty(norm) && _rx.IsMatch(norm);

        public static string Normalize(string s)
        {
            // Atalho: texto só com letras sem acento (a maioria dos títulos e endereços) não tem o que
            // decompor; basta passar para minúsculas. Mesmo resultado, sem a normalização Unicode.
            bool ascii = true;
            foreach (var c in s) if (c >= 128) { ascii = false; break; }
            if (ascii) return s.ToLowerInvariant();
            var d = s.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(d.Length);
            foreach (var c in d)
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
            return sb.ToString().ToLowerInvariant();
        }

        /// <summary>Lista no formato usado pelo script da página.</summary>
        public static List<Dictionary<string, object>> ForAgent(IEnumerable<string> words)
        {
            var list = new List<Dictionary<string, object>>();
            foreach (var w0 in words)
            {
                var w = (w0 ?? "").Trim();
                if (w.Length == 0) continue;
                bool prefix = w.EndsWith("*", StringComparison.Ordinal);
                w = w.TrimEnd('*').Trim();
                if (w.Length > 0) list.Add(new Dictionary<string, object> { { "w", w }, { "prefix", prefix } });
            }
            return list;
        }
    }

    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// <summary>Percentual de memória física em uso no Windows.</summary>
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SystemParametersInfo(uint action, uint param, ref int value, uint winIni);

        /// <summary>
        /// Leitor de tela ativo agora? (NVDA, JAWS e o Narrador avisam o Windows por SPI_SETSCREENREADER.)
        /// </summary>
        public static bool ScreenReaderActive()
        {
            try
            {
                int on = 0;
                return SystemParametersInfo(0x0046 /* SPI_GETSCREENREADER */, 0, ref on, 0) && on != 0;
            }
            catch { return false; }
        }

        public static int MemoryLoad()
        {
            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
            return GlobalMemoryStatusEx(ref m) ? (int)m.dwMemoryLoad : 0;
        }

        public static void SetDarkTitleBar(IntPtr hwnd, bool dark)
        {
            try
            {
                int v = dark ? 1 : 0;
                if (DwmSetWindowAttribute(hwnd, 20, ref v, 4) != 0) DwmSetWindowAttribute(hwnd, 19, ref v, 4);
            }
            catch { }
        }

        public static bool SystemUsesDarkTheme()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    var v = k?.GetValue("AppsUseLightTheme");
                    return v is int i && i == 0;
                }
            }
            catch { return false; }
        }
    }
}
