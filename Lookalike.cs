// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Pluma
{
    /// <summary>Marca conhecida e os endereços que são dela de verdade.</summary>
    sealed class Brand
    {
        public string Name;
        public bool Sensitive;          // banco, governo, pagamento: alvo preferido de página falsa
        public string[] Official;       // o próprio endereço e os subdomínios dele
        public string[] Words;          // pedaços inteiros do endereço ("itau" em "itau-seguro.com")
        public string[] Inside = new string[0]; // nomes compridos que valem mesmo grudados em outras letras
        public bool Typos;              // conferir também erros de digitação ("bradesc0", "santamder")
    }

    sealed class LookalikeHit
    {
        public Brand Brand;
        public bool Typo;               // imita com letra trocada (mais grave que só usar o nome)
        public string Domain;           // o domínio registrado do site
    }

    /// <summary>
    /// Site que usa o nome de uma marca muito imitada no Brasil (bancos, gov.br, Correios, Receita, grandes lojas) sem
    /// ser o site dela: "correios-rastreio-taxa.com", "gov-br-regularize.net", "itau.com.br.conta-segura.com",
    /// "bradesc0.com". A conferência é só sobre o endereço, neste computador: uma comparação de texto por site aberto.
    /// </summary>
    static class Lookalike
    {
        static Brand B(string name, bool sensitive, string official, string words, string inside = "", bool typos = false) => new Brand
        {
            Name = name, Sensitive = sensitive, Typos = typos,
            Official = official.Split(' '), Words = words.Length == 0 ? new string[0] : words.Split(' '),
            Inside = inside.Length == 0 ? new string[0] : inside.Split(' '),
        };

        public static readonly Brand[] Brands =
        {
            // Bancos e pagamento
            B("Itaú", true, "itau.com.br itau.com itaucard.com.br itaupersonnalite.com.br iti.itau rede.com.br", "itau", "itaucard itauunibanco bancoitau itaupersonnalite"),
            B("Bradesco", true, "bradesco.com.br bradesco bradescoseguros.com.br bradescard.com.br bradescopromotora.com.br next.me", "bradesco", "bradesco", true),
            B("Banco do Brasil", true, "bb.com.br bancodobrasil.com.br bbseguros.com.br", "bancodobrasil", "bancodobrasil"),
            B("Caixa", true, "caixa.gov.br caixa caixaseguradora.com.br loterias.caixa.gov.br", "", "caixaeconomica caixatem caixafederal caixagov internetbankingcaixa"),
            B("Santander", true, "santander.com.br santander.com santandernet.com.br santander", "santander", "santander", true),
            B("Nubank", true, "nubank.com.br nubank.com nu.com.br nuinvest.com.br", "nubank", "nubank", true),
            B("Banco Inter", true, "bancointer.com.br inter.co", "bancointer", "bancointer"),
            B("C6 Bank", true, "c6bank.com.br c6bank.com", "c6bank", "c6bank"),
            B("Sicredi", true, "sicredi.com.br", "sicredi", "sicredi", true),
            B("Sicoob", true, "sicoob.com.br", "sicoob", "sicoob", true),
            B("Banrisul", true, "banrisul.com.br", "banrisul", "banrisul", true),
            B("PicPay", true, "picpay.com", "picpay", "picpay", true),
            B("PagBank (PagSeguro)", true, "pagseguro.uol.com.br pagseguro.com.br pagbank.com.br pagbank.com", "pagseguro pagbank", "pagseguro pagbank", true),
            B("Mercado Pago", true, "mercadopago.com.br mercadopago.com mercadolivre.com.br", "mercadopago", "mercadopago", true),
            B("PayPal", true, "paypal.com paypal.me paypalobjects.com", "paypal", "paypal", true),
            B("Serasa", true, "serasa.com.br serasaexperian.com.br serasaconsumidor.com.br", "serasa", "serasa"),
            // Governo (o oficial é sempre terminado em .gov.br, tratado à parte)
            B("gov.br", true, "", "govbr", "govbr receitafederal meuinss valoresareceber bancocentral"),
            B("Detran", true, "", "detran denatran senatran", ""),
            B("Receita Federal e órgãos do governo", true, "", "sefaz fgts inss enem sisu prouni", ""),
            // Entregas e contas
            B("Correios", true, "correios.com.br", "correios", "correios"),
            B("Enel", false, "enel.com.br enel.com", "enel", ""),
            B("Equatorial Energia", false, "equatorialenergia.com.br", "", "equatorialenergia"),
            // Lojas e serviços
            B("Mercado Livre", false, "mercadolivre.com.br mercadolivre.com mercadolibre.com mercadopago.com.br", "mercadolivre mercadolibre", "mercadolivre mercadolibre", true),
            B("Magazine Luiza", false, "magazineluiza.com.br magalu.com magalu.com.br magazinevoce.com.br magalupay.com.br", "magalu", "magazineluiza", true),
            B("Americanas", false, "americanas.com.br americanas.com", "americanas", "lojasamericanas"),
            B("Casas Bahia", false, "casasbahia.com.br", "casasbahia", "casasbahia", true),
            B("Shopee", false, "shopee.com.br shopee.com", "shopee", "", true),
            B("Amazon", false, "amazon.com.br amazon.com amazon.co.uk amazon.de amazon.es amazon.fr amazon.it amazon.ca amazon.com.mx amazon.co.jp amazon.dev primevideo.com", "amazon", ""),
            B("AliExpress", false, "aliexpress.com aliexpress.us", "aliexpress", "aliexpress", true),
            B("Shein", false, "shein.com shein.com.br", "shein", ""),
            B("KaBuM!", false, "kabum.com.br", "kabum", ""),
            B("Netshoes", false, "netshoes.com.br", "netshoes", "", true),
            B("Carrefour", false, "carrefour.com.br carrefour.com", "carrefour", "carrefour", true),
            B("OLX", false, "olx.com.br olx.com", "olx", ""),
            B("iFood", false, "ifood.com.br", "ifood", ""),
            B("Netflix", false, "netflix.com", "netflix", "netflix", true),
            B("WhatsApp", false, "whatsapp.com whatsapp.net wa.me", "whatsapp", "whatsapp", true),
            B("Instagram", false, "instagram.com cdninstagram.com", "instagram", "instagram", true),
            B("Facebook", false, "facebook.com fb.com messenger.com meta.com", "facebook", "facebook", true),
            B("Uber", false, "uber.com ubereats.com", "uber", ""),
            B("LATAM", false, "latamairlines.com latam.com latampass.com", "latam", "latamairlines"),
            B("GOL", false, "voegol.com.br", "voegol", "voegol"),
            B("Azul", false, "voeazul.com.br", "voeazul", "voeazul"),
        };

        /// <summary>Palavras comuns a um passo de uma marca: não são imitação.</summary>
        static readonly HashSet<string> Benign = new HashSet<string>(StringComparer.Ordinal)
        {
            "correio", "amazonas", "amazonia", "americana", "americano", "shoppe", "shopper", "pixpay", "nubanks",
        };

        static readonly Dictionary<string, LookalikeHit> Cache = new Dictionary<string, LookalikeHit>(StringComparer.Ordinal);

        static bool Under(string host, string domain) =>
            host.Length == domain.Length ? host == domain
            : host.Length > domain.Length && host.EndsWith(domain, StringComparison.Ordinal) && host[host.Length - domain.Length - 1] == '.';

        /// <summary>Letras que os golpistas trocam por números ("bradesc0", "1tau").</summary>
        static string Unleet(string s)
        {
            if (s.IndexOfAny(Digits) < 0) return s;
            var c = s.ToCharArray();
            for (int i = 0; i < c.Length; i++)
                switch (c[i]) { case '0': c[i] = 'o'; break; case '1': c[i] = 'i'; break; case '3': c[i] = 'e'; break; case '4': c[i] = 'a'; break; case '5': c[i] = 's'; break; case '7': c[i] = 't'; break; }
            return new string(c);
        }
        static readonly char[] Digits = { '0', '1', '3', '4', '5', '7' };

        /// <summary>Um erro de digitação de distância (uma letra a mais, a menos, trocada ou duas invertidas)?</summary>
        public static bool OneEdit(string a, string b)
        {
            if (a == b) return false;
            int la = a.Length, lb = b.Length;
            if (Math.Abs(la - lb) > 1) return false;
            int i = 0;
            while (i < la && i < lb && a[i] == b[i]) i++;
            if (la == lb)
            {
                if (i + 1 < la && a[i] == b[i + 1] && a[i + 1] == b[i] && string.CompareOrdinal(a, i + 2, b, i + 2, la) == 0) return true; // invertidas
                return string.CompareOrdinal(a, i + 1, b, i + 1, la) == 0; // trocada
            }
            return la > lb ? string.CompareOrdinal(a, i + 1, b, i, la) == 0 : string.CompareOrdinal(a, i, b, i + 1, lb) == 0;
        }

        /// <summary>O site usa o nome de uma marca conhecida sem ser dela? null: não (ou é o oficial).</summary>
        public static LookalikeHit Check(string host)
        {
            host = (host ?? "").ToLowerInvariant().TrimEnd('.');
            if (host.Length < 4 || host.IndexOf('.') < 0 || host.IndexOf(':') >= 0) return null;
            if (char.IsDigit(host[host.Length - 1])) return null; // endereço numérico
            lock (Cache)
            {
                if (Cache.TryGetValue(host, out var known)) return known;
                var hit = WithAccents(host) ?? Compute(host);
                if (Cache.Count > 600) Cache.Clear();
                Cache[host] = hit;
                return hit;
            }
        }

        static readonly System.Globalization.IdnMapping Idn = new System.Globalization.IdnMapping();

        /// <summary>
        /// Endereço com acento ou letra de outro alfabeto (o motor mostra "xn--..."): "itaú.com.br", "correíos.com",
        /// "ıtau.com.br" (com o "ı" turco). Sem os acentos, vira o nome de uma marca, até o endereço oficial dela:
        /// é imitação. null: não tem acento, ou não imita nada.
        /// </summary>
        static LookalikeHit WithAccents(string host)
        {
            if (host.IndexOf("xn--", StringComparison.Ordinal) < 0 && host.All(c => c < 0x80)) return null;
            string uni;
            try { uni = Idn.GetUnicode(host); } catch { return null; }
            var d = uni.Replace('ı', 'i').Replace('ł', 'l').Normalize(System.Text.NormalizationForm.FormD);
            var sb = new System.Text.StringBuilder(d.Length);
            foreach (var c in d)
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark) sb.Append(c);
            var plain = sb.ToString();
            if (plain.Any(c => c >= 0x80) || plain == host) return null; // outro alfabeto inteiro (cirílico...): fica com o aviso de letras estrangeiras
            var real = Url.Registrable(host);
            // A marca dona do endereço vem antes (o do Mercado Livre também está na lista do Mercado Pago, por exemplo).
            foreach (var b in Brands.OrderBy(x => x.Official.Length > 0 && (Under(plain, x.Official[0]) || Url.Registrable(plain) == x.Official[0]) ? 0 : 1))
                foreach (var o in b.Official)
                    if (o.Length > 0 && (Under(plain, o) || Url.Registrable(plain) == o)) return new LookalikeHit { Brand = b, Typo = true, Domain = real };
            foreach (var g in new[] { "gov.br", "jus.br", "mp.br" })
                if (Under(plain, g)) return new LookalikeHit { Brand = Brands.First(x => x.Name == "gov.br"), Typo = true, Domain = real };
            var hit = Compute(plain);
            if (hit == null) return null;
            hit.Typo = true;
            hit.Domain = real; // o endereço de verdade (o "Confio neste site" vale para ele)
            return hit;
        }

        static LookalikeHit Compute(string host)
        {
            // Sites do governo: tudo o que termina em .gov.br (e .jus.br, .mp.br, .leg.br, .mil.br, .def.br) é oficial.
            foreach (var g in new[] { "gov.br", "jus.br", "mp.br", "leg.br", "mil.br", "def.br", "edu.br", "b.br" }) // (.b.br: só bancos)
                if (Under(host, g)) return null;
            var domain = Url.Registrable(host);
            foreach (var b in Brands)
                foreach (var o in b.Official)
                    if (o.Length > 0 && (Under(host, o) || domain == o)) return null; // é de uma das marcas

            // O nome do site, sem o final (".com.br"): pedaços separados por ponto e hífen, e tudo junto.
            int suffix = domain.IndexOf('.');
            string name = host.Substring(0, host.Length - Url.Ending(host).Length);
            var words = name.Split(new[] { '.', '-', '_' }, StringSplitOptions.RemoveEmptyEntries).Where(w => w != "www").ToArray();
            if (words.Length == 0) return null;
            string joined = string.Concat(words);
            string mainLabel = domain.Substring(0, suffix);

            foreach (var b in Brands)
            {
                // A marca com final genérico ("nubank.com") é dela mesma: não dá para registrar o nome de outro ali.
                // Vale também para os finais de país ("itau.cl", "paypal.de", "olx.pt": a marca em outros países). Nos
                // finais novos e baratos (".shop", ".online", ".top"...), onde os golpes se registram, não.
                // Só para lojas e serviços: banco, governo e Correios nunca ganham esse passe (govbr.com, meuinss.com,
                // itau.co e companhia são golpes clássicos; os endereços de verdade deles já estão na lista Official).
                // Bancos e pagamento mantêm o passe só nos finais de país de verdade (paypal.de, santander.cl,
                // mercadopago.com.ar: a mesma empresa em outro país). Governo e Correios não têm passe nenhum.
                if (!(b.Words.Contains(mainLabel) || b.Inside.Contains(mainLabel))) continue;
                var tld = domain.Substring(suffix + 1);
                if (!b.Sensitive ? ClassicEnding(tld) : !Gov(b) && tld != "com" && ClassicEnding(tld)) return null;
            }
            // "gov.br" no meio do endereço: "gov.br.acesso-seguro.com", "gov-br-regularize.net".
            for (int i = 0; i + 1 < words.Length; i++)
                if (words[i] == "gov" && words[i + 1] == "br") return new LookalikeHit { Brand = Brands.First(x => x.Name == "gov.br"), Domain = domain };

            foreach (var b in Brands)
            {
                foreach (var w in b.Words)
                    if (Array.IndexOf(words, w) >= 0) return new LookalikeHit { Brand = b, Domain = domain };
                foreach (var k in b.Inside)
                    if (joined.Contains(k)) return new LookalikeHit { Brand = b, Domain = domain };
            }
            // Letra trocada: número no lugar de letra em qualquer marca; erro de digitação nas de nome comprido.
            foreach (var w0 in words)
            {
                if (w0.Length < 4 || Benign.Contains(w0)) continue;
                var w = Unleet(w0);
                bool leet = w != w0;
                // As formas da palavra, feitas uma vez (as das marcas já vêm prontas em Keys).
                var wIL = leet ? w.Replace('i', 'l') : null;
                var w0IL = w0.Replace('i', 'l');
                var w0Sq = Squeeze(w0);
                foreach (var key in Keys)
                {
                    var k = key.Text;
                    if (leet && (wIL == key.IL || (k.Length >= 6 && wIL.Contains(key.IL)))) return new LookalikeHit { Brand = key.Brand, Typo = true, Domain = domain };
                    if (w0 == k) continue;
                    // Erro de digitação (uma letra): só em nomes compridos, onde não vira outra palavra por acaso.
                    if (key.Brand.Typos && k.Length >= 8 && OneEdit(w0, k)) return new LookalikeHit { Brand = key.Brand, Typo = true, Domain = domain };
                    // Letra dobrada ("nubannk", "paypall") e "l" no lugar de "i" ou o contrário ("ltau", "netfiix").
                    if (w0Sq == key.Squeezed || w0IL == key.IL) return new LookalikeHit { Brand = key.Brand, Typo = true, Domain = domain };
                }
            }
            return null;
        }

        /// <summary>Os nomes de todas as marcas (Words e Inside, na ordem), com as formas usadas na busca por letra trocada.</summary>
        sealed class BrandKey { public Brand Brand; public string Text, IL, Squeezed; }
        static BrandKey[] _keys;
        static BrandKey[] Keys => _keys ?? (_keys = Brands.SelectMany(b => b.Words.Concat(b.Inside).Select(k =>
            new BrandKey { Brand = b, Text = k, IL = k.Replace('i', 'l'), Squeezed = Squeeze(k) })).ToArray());

        static string Squeeze(string s)
        {
            var sb = new System.Text.StringBuilder(s.Length);
            foreach (var c in s) if (sb.Length == 0 || sb[sb.Length - 1] != c) sb.Append(c);
            return sb.ToString();
        }

        // Finais de país vendidos para o mundo todo (baratos, sem exigir residência) e os de graça: não contam como "de país".
        static bool Gov(Brand b) => b.Name == "gov.br" || b.Name == "Detran" || b.Name == "Correios" || b.Name.StartsWith("Receita", StringComparison.Ordinal);

        static readonly string[] FreeEndings = { "tk", "ml", "ga", "cf", "gq", "pw", "cc", "ws", "su", "co", "me", "io", "to", "ai", "tv", "gg", "ru", "ly", "la", "cx", "nu", "sh", "st", "vc", "fm", "am", "mn", "ms", "so" };

        /// <summary>Final ".com" ou de país de verdade (".cl", ".com.ar", ".co.uk"). ".net" e ".org" não: qualquer um registra.</summary>
        static bool ClassicEnding(string tld)
        {
            if (tld == "com") return true;
            var parts = tld.Split('.');
            if (Array.IndexOf(FreeEndings, parts[parts.Length - 1]) >= 0) return false; // finais de graça: paraíso de golpe
            return parts[parts.Length - 1].Length == 2 && parts.Length <= 2 && (parts.Length == 1 || parts[0].Length <= 3);
        }

        public static string OfficialOf(Brand b) =>
            b.Official.Length > 0 && b.Official[0].Length > 0 && b.Official[0].IndexOf('.') > 0 ? b.Official[0] : b.Name == "Detran" ? L.T("o site do Detran do seu estado (termina em .gov.br)") : "gov.br";
    }

    partial class MainForm
    {
        readonly HashSet<string> _lookalikeWarned = new HashSet<string>(StringComparer.Ordinal);
        const int OldSiteDays = 365;

        /// <summary>Página aberta: o endereço imita uma marca conhecida? Um aviso por site enquanto o Akauan está aberto.</summary>
        void CheckLookalike(BrowserTab tab, string url)
        {
            if (!_cfg.LookalikeAlert || !Url.IsWeb(url)) return;
            var host = Url.Host(url);
            if (_cfg.IsProtected(host)) return;
            var hit = Lookalike.Check(host);
            if (hit == null || _lookalikeWarned.Contains(hit.Domain)) return;
            if (Url.MatchesAny(host, _cfg.LookalikeTrusted)) return; // (aceita também o que você digitou nas Configurações)
            // Site que você mesmo guardou nos favoritos: é de propósito.
            try { if (_favs.Hosts().Any(h => Url.Registrable(h) == hit.Domain)) return; } catch { }
            _lookalikeWarned.Add(hit.Domain);
            _ = ShowLookalikeAsync(tab, hit, url);
        }

        async Task ShowLookalikeAsync(BrowserTab tab, LookalikeHit hit, string url)
        {
            // A idade do site separa o golpe do resto. Página falsa vive dias ou semanas; site antigo com o nome de uma
            // marca quase sempre é dela mesma (outra empresa do grupo), de um parceiro ou de fãs: esses não ganham aviso.
            // (Na anônima a consulta não é feita, porque ficaria guardada: vale a regra de "idade desconhecida".)
            int? ageDays = null;
            DateTime? created = null;
            if (!_private)
            {
                try
                {
                    var t = DomainAge.CreatedAsync(DomainAge.DomainOf(Url.Host(url)));
                    if (await Task.WhenAny(t, Task.Delay(2500)) == t) created = t.Result;
                    if (created.HasValue) ageDays = Math.Max(0, (int)(DateTime.Today - created.Value.Date).TotalDays);
                }
                catch { }
            }
            if (ageDays >= OldSiteDays) return;                               // site antigo: não é página falsa recém-montada
            if (ageDays == null && !hit.Typo && !hit.Brand.Sensitive) return;  // idade desconhecida: só os casos graves
            int? newDays = ageDays;
            if (IsDisposed || tab != _active || !_tabs.Contains(tab)) { _lookalikeWarned.Remove(hit.Domain); return; }
            string now = "";
            try { now = Url.Registrable(Url.Host(tab.View?.CoreWebView2?.Source ?? "")); } catch { }
            if (now != hit.Domain) { _lookalikeWarned.Remove(hit.Domain); return; } // já saiu do site
            var b = hit.Brand;
            string official = Lookalike.OfficialOf(b);
            bool strong = hit.Typo || b.Sensitive || newDays != null;
            string text = (strong ? L.T("⚠ Atenção: este") : L.T("Este")) + L.T(" site (") + hit.Domain + ") " +
                          (hit.Typo ? L.T("imita o nome \"") : L.T("usa o nome \"")) + b.Name + L.T("\", mas não é o site oficial (") + official + ")" +
                          (newDays != null ? L.T(" e foi registrado ") + AgeText(newDays.Value, created.Value) : "") + ". " +
                          (strong ? L.T("Não digite senha, CPF nem dados de cartão aqui.") : L.T("Se você esperava o site oficial, não digite seus dados aqui."));
            Log.Write("Endereço parecido com marca conhecida: " + Seen(hit.Domain) + (_private ? "" : " (" + b.Name + ")"));
            bool link = official.IndexOf(' ') < 0;
            var links = new List<(string, Action)>();
            if (link) links.Add((L.T("Abrir o site oficial"), () => _ = NewTab("https://" + (official.Contains('/') ? official : (official.Split('.').Length == 2 || (official.Split('.').Length == 3 && official.EndsWith(".com.br")) ? "www." : "") + official), true, tab)));
            links.Add((L.T("Confio neste site"), () => { if (!_cfg.LookalikeTrusted.Contains(hit.Domain)) _cfg.LookalikeTrusted.Add(hit.Domain); ScheduleConfigSave(); }));
            links.Add((L.T("Entendi"), null));
            ShowNotice(text, 0, links.ToArray());
        }
    }
}
