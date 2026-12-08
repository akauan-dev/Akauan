using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Pluma
{
    /// <summary>
    /// Idioma da interface. O texto em português, escrito no próprio código, é a chave: L.T("Fechar") devolve
    /// "Fechar" em português e "Close" em inglês. Texto sem tradução aparece em português (nunca some).
    /// As traduções ficam em idiomas/en.txt, embutido no executável: uma linha por texto,
    /// "português[TAB]tradução", com \n, \t e \\ escritos assim.
    /// A escolha fica em idioma.txt, na pasta de dados: "auto" (o idioma do Windows), "pt" ou "en".
    /// Vale ao abrir o Akauan: trocar nas Configurações pede para reabrir.
    /// </summary>
    public static class L
    {
        /// <summary>Idiomas da interface: código e nome no próprio idioma.</summary>
        public static readonly (string Code, string Name)[] Available = { ("pt", "Português"), ("en", "English") };

        static string _code;
        static Dictionary<string, string> _map;
        static CultureInfo _culture;

        /// <summary>O que está escolhido em idioma.txt: "auto", "pt" ou "en".</summary>
        public static string Choice
        {
            get
            {
                try
                {
                    if (File.Exists(ChoiceFile))
                    {
                        var c = File.ReadAllText(ChoiceFile).Trim().ToLowerInvariant();
                        if (c == "auto" || IsKnown(c)) return c;
                    }
                }
                catch { }
                return "auto";
            }
            set
            {
                try { Directory.CreateDirectory(Paths.Root); File.WriteAllText(ChoiceFile, value ?? "auto"); }
                catch (Exception ex) { Log.Write("Idioma: não deu para salvar a escolha: " + ex.Message); }
            }
        }

        static string ChoiceFile => Path.Combine(Paths.Root, "idioma.txt");

        static bool IsKnown(string c) { foreach (var a in Available) if (a.Code == c) return true; return false; }

        /// <summary>Idioma em uso nesta abertura: "pt" ou "en".</summary>
        public static string Code
        {
            get
            {
                if (_code != null) return _code;
                var c = Choice;
                if (c == "auto") c = AutoCode();
                _code = c;
                return _code;
            }
        }

        /// <summary>Windows em português: português. Em qualquer outro idioma: inglês.</summary>
        public static string AutoCode() =>
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pt" ? "pt" : "en";

        public static bool Pt => Code == "pt";

        /// <summary>Datas e números como no idioma da interface (português: 1.234,5 e 31/12).</summary>
        public static CultureInfo Culture =>
            _culture ?? (_culture = Pt ? CultureInfo.GetCultureInfo("pt-BR")
                : CultureInfo.CurrentCulture.TwoLetterISOLanguageName == "en" ? CultureInfo.CurrentCulture : CultureInfo.GetCultureInfo("en-US"));

        /// <summary>
        /// Idioma do motor (menus do próprio motor e o idioma pedido aos sites). Inglês escolhido no automático
        /// (Windows em outro idioma): fica o do Windows, para os sites virem no idioma da pessoa.
        /// </summary>
        public static string EngineLanguage => Pt ? "pt-BR" : Choice == "en" ? "en-US" : null;

        /// <summary>Código para o Google Tradutor e afins ("pt" ou "en").</summary>
        public static string TranslateTarget => Code;

        /// <summary>Texto da interface no idioma em uso.</summary>
        public static string T(string pt)
        {
            if (pt == null || Pt) return pt;
            var map = Map();
            return map.TryGetValue(pt, out var t) ? t : pt;
        }

        /// <summary>Texto com valores: L.F("Abrir {0} abas", n). Os valores entram depois da tradução.</summary>
        public static string F(string pt, params object[] args)
        {
            var fmt = T(pt);
            try { return string.Format(Culture, fmt, args); }
            catch (FormatException) { return string.Format(Culture, pt, args); } // tradução com defeito: vale o original
        }

        static Dictionary<string, string> Map()
        {
            if (_map != null) return _map;
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                using (var s = typeof(L).Assembly.GetManifestResourceStream("Pluma.idiomas." + Code + ".txt"))
                {
                    if (s != null)
                        using (var r = new StreamReader(s, Encoding.UTF8))
                        {
                            string line;
                            while ((line = r.ReadLine()) != null)
                            {
                                int tab = line.IndexOf('\t');
                                if (tab <= 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                                map[Unescape(line.Substring(0, tab))] = Unescape(line.Substring(tab + 1));
                            }
                        }
                }
            }
            catch (Exception ex) { Log.Write("Idioma: falha ao ler as traduções: " + ex.Message); }
            return _map = map;
        }

        static string Unescape(string s)
        {
            if (s.IndexOf('\\') < 0) return s;
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length)
                {
                    char n = s[++i];
                    sb.Append(n == 'n' ? '\n' : n == 'r' ? '\r' : n == 't' ? '\t' : n);
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Textos dos scripts das páginas (agent.js e afins) no idioma em uso. As traduções ficam em
        /// idiomas/en.js.txt, com o texto exatamente como está entre as aspas no script; cada um é trocado só
        /// quando aparece inteiro entre aspas (simples, duplas ou crase).
        /// </summary>
        public static string Js(string js)
        {
            if (Pt || string.IsNullOrEmpty(js)) return js;
            try
            {
                using (var s = typeof(L).Assembly.GetManifestResourceStream("Pluma.idiomas." + Code + ".js.txt"))
                {
                    if (s == null) return js;
                    var sb = new StringBuilder(js);
                    using (var r = new StreamReader(s, Encoding.UTF8))
                    {
                        string line;
                        while ((line = r.ReadLine()) != null)
                        {
                            int tab = line.IndexOf('\t');
                            if (tab <= 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                            string pt = line.Substring(0, tab), tr = line.Substring(tab + 1);
                            foreach (var q in new[] { "'", "\"", "`" }) sb.Replace(q + pt + q, q + tr + q);
                        }
                    }
                    return sb.ToString();
                }
            }
            catch (Exception ex) { Log.Write("Idioma: falha ao traduzir um script: " + ex.Message); return js; }
        }

        /// <summary>Todas as traduções (para o teste que confere se nenhum texto ficou sem tradução).</summary>
        internal static IReadOnlyDictionary<string, string> All() => Map();
    }
}
