// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Pluma
{
    sealed class PriceSeen
    {
        /// <summary>Dia guardado como número (20261109): sem fuso horário, o dia é o mesmo ao reabrir.</summary>
        public int D { get; set; }
        public decimal Price { get; set; }
        [ScriptIgnore] public DateTime Day { get => PriceBook.FromYmd(D); set => D = PriceBook.Ymd(value); }
    }

    sealed class PriceItem
    {
        public string Name { get; set; } = "";
        public string Url { get; set; } = "";
        public string Currency { get; set; } = "BRL";
        public int Last { get; set; }
        [ScriptIgnore] public DateTime LastSeen { get => PriceBook.FromYmd(Last); set => Last = PriceBook.Ymd(value); }
        public List<PriceSeen> Seen { get; set; } = new List<PriceSeen>();
    }

    /// <summary>O que a memória tem a dizer sobre o preço de hoje.</summary>
    sealed class PriceNote
    {
        public string Text;        // "Você viu este produto por R$ 1.899,00 em 3 de out (hoje: R$ 2.099,00)."
        public bool Higher;        // hoje está mais caro do que você já viu
        public List<PriceSeen> History;
        public string Currency;
    }

    /// <summary>
    /// Memória de preços: o preço de cada produto que você abre fica anotado neste computador (um por dia), para
    /// o Akauan dizer depois "você viu este produto mais barato em tal dia". Nada sai do computador. O arquivo só é
    /// lido na primeira página de produto e gravado de tempos em tempos; produtos não vistos há 6 meses saem sozinhos.
    /// </summary>
    static class PriceBook
    {
        const int MaxItems = 5000, MaxSeen = 120, KeepDays = 183;
        const decimal MinChange = 0.02m; // diferenças menores que 2% não viram aviso (frete, centavos)
        static string FilePath => Path.Combine(Paths.Root, "precos.json");
        static readonly object Gate = new object();
        static Dictionary<string, PriceItem> _items;
        static bool _dirty;
        static readonly CultureInfo Pt = new CultureInfo("pt-BR");

        static Dictionary<string, PriceItem> Items
        {
            get
            {
                if (_items != null) return _items;
                Dictionary<string, PriceItem> d = null;
                try
                {
                    if (File.Exists(FilePath)) d = Json.S.Deserialize<Dictionary<string, PriceItem>>(File.ReadAllText(FilePath));
                }
                catch (Exception ex) { Log.Write("Memória de preços ilegível (começa vazia): " + ex.Message); }
                _items = d ?? new Dictionary<string, PriceItem>();
                Prune(DateTime.Today);
                return _items;
            }
        }

        /// <summary>
        /// Chave do produto na loja: o código de barras, se a loja publica; senão o código do produto que aparece no
        /// endereço (Amazon, Mercado Livre) ou o caminho da página (sem parâmetros de afiliado e de rastreio).
        /// </summary>
        public static string KeyOf(string url, string gtin)
        {
            if (!Uri.TryCreate(url ?? "", UriKind.Absolute, out var u)) return "";
            var store = Url.Registrable(u.Host);
            if (store.Length == 0) return "";
            if (!string.IsNullOrEmpty(gtin)) return store + "|g:" + gtin;
            var asin = Regex.Match(u.AbsolutePath, @"/(?:dp|gp/product|gp/aw/d)/([A-Z0-9]{10})(?:/|$)", RegexOptions.IgnoreCase);
            if (asin.Success) return store + "|a:" + asin.Groups[1].Value.ToUpperInvariant();
            var mlb = Regex.Match(u.AbsolutePath, @"\bMLB-?(\d{6,})", RegexOptions.IgnoreCase);
            if (mlb.Success) return store + "|m:" + mlb.Groups[1].Value;
            return store + "|p:" + u.AbsolutePath.TrimEnd('/').ToLowerInvariant();
        }

        /// <summary>Anota o preço de hoje e devolve o que dizer sobre ele (ou null, se não há nada de útil).</summary>
        public static PriceNote Record(string key, string name, string url, decimal price, string currency, DateTime today)
        {
            if (key.Length == 0 || price <= 0 || price > 10000000m) return null;
            currency = string.IsNullOrEmpty(currency) ? "BRL" : currency.ToUpperInvariant();
            today = today.Date;
            lock (Gate)
            {
                var items = Items;
                if (!items.TryGetValue(key, out var it))
                {
                    if (items.Count >= MaxItems) Prune(today, force: true);
                    it = new PriceItem();
                    items[key] = it;
                }
                // Outra moeda (loja que trocou de país?): começa de novo, não dá para comparar.
                if (it.Currency != currency) { it.Seen.Clear(); it.Currency = currency; }
                it.Name = name.Length > 150 ? name.Substring(0, 150) : name;
                it.Url = url.Length > 500 ? url.Substring(0, 500) : url;
                it.LastSeen = today;
                var note = Compare(it, price, today);
                var todayObs = it.Seen.FirstOrDefault(s => s.Day == today);
                if (todayObs != null) todayObs.Price = price; // um preço por dia: o último visto
                else it.Seen.Add(new PriceSeen { Day = today, Price = price });
                if (it.Seen.Count > MaxSeen) it.Seen.RemoveRange(0, it.Seen.Count - MaxSeen);
                _dirty = true;
                return note;
            }
        }

        /// <summary>O histórico de um produto (sem anotar nada).</summary>
        public static List<PriceSeen> HistoryOf(string key, out string currency)
        {
            lock (Gate)
            {
                currency = "BRL";
                if (key.Length == 0 || !Items.TryGetValue(key, out var it)) return new List<PriceSeen>();
                currency = it.Currency;
                return it.Seen.OrderBy(s => s.Day).ToList();
            }
        }

        static PriceNote Compare(PriceItem it, decimal price, DateTime today)
        {
            var before = it.Seen.Where(s => s.Day < today).ToList();
            if (before.Count == 0) return null; // primeira vez: nada a dizer
            var low = before.OrderBy(s => s.Price).ThenByDescending(s => s.Day).First();
            var last = before.OrderByDescending(s => s.Day).First();
            var hist = before.Concat(new[] { new PriceSeen { Day = today, Price = price } }).OrderBy(s => s.Day).ToList();
            string cur = it.Currency;
            if (price > low.Price * (1 + MinChange))
                return new PriceNote
                {
                    Higher = true, History = hist, Currency = cur,
                    Text = L.T("Você viu este produto por ") + Money(low.Price, cur) + L.T(" em ") + When(low.Day, today) +
                           L.T(" (hoje: ") + Money(price, cur) + ").",
                };
            if (price < last.Price * (1 - MinChange))
                return new PriceNote
                {
                    Higher = false, History = hist, Currency = cur,
                    Text = L.T("Baixou: você viu este produto por ") + Money(last.Price, cur) + L.T(" em ") + When(last.Day, today) +
                           L.T(" (hoje: ") + Money(price, cur) + ").",
                };
            return null; // mesmo preço (ou quase): não incomoda
        }

        public static int Ymd(DateTime d) => d.Year * 10000 + d.Month * 100 + d.Day;
        public static DateTime FromYmd(int v) =>
            v < 19000101 ? DateTime.MinValue : new DateTime(v / 10000, Math.Max(1, v / 100 % 100), Math.Max(1, v % 100));

        public static string Money(decimal v, string currency) =>
            currency == "BRL" ? v.ToString("C", Pt) : currency + " " + v.ToString("N2", L.Culture);

        public static string When(DateTime day, DateTime today)
        {
            int days = (int)(today.Date - day.Date).TotalDays;
            if (days == 0) return L.T("hoje");
            if (days == 1) return L.T("ontem (") + day.ToString(L.T("d 'de' MMM"), L.Culture) + ")";
            return day.ToString(day.Year == today.Year ? L.T("d 'de' MMM") : L.T("d 'de' MMM 'de' yyyy"), L.Culture);
        }

        static void Prune(DateTime today, bool force = false)
        {
            var old = _items.Where(p => (today - p.Value.LastSeen).TotalDays > KeepDays).Select(p => p.Key).ToList();
            foreach (var k in old) _items.Remove(k);
            if (old.Count > 0) _dirty = true;
            if (force || _items.Count > MaxItems)
            {
                // Cheio: saem os vistos há mais tempo (um décimo de uma vez, para não podar a cada produto novo).
                foreach (var k in _items.OrderBy(p => p.Value.LastSeen).Take(Math.Max(1, _items.Count / 10)).Select(p => p.Key).ToList())
                    _items.Remove(k);
                _dirty = true;
            }
        }

        /// <summary>Grava se houve mudança (chamado de tempos em tempos e ao fechar o Akauan).</summary>
        public static void Flush()
        {
            lock (Gate)
            {
                if (!_dirty || _items == null) return;
                try
                {
                    Directory.CreateDirectory(Paths.Root);
                    var tmp = FilePath + ".tmp";
                    File.WriteAllText(tmp, Json.S.Serialize(_items));
                    if (File.Exists(FilePath)) File.Delete(FilePath);
                    File.Move(tmp, FilePath);
                    _dirty = false;
                }
                catch (Exception ex) { Log.Write("Gravar memória de preços: " + ex.Message); }
            }
        }

        /// <summary>Apaga tudo (junto com o histórico, ou pela opção nas Configurações).</summary>
        public static void Clear()
        {
            lock (Gate)
            {
                _items = new Dictionary<string, PriceItem>();
                _dirty = false;
                try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch { }
            }
        }

        public static int Count { get { lock (Gate) return _items?.Count ?? (File.Exists(FilePath) ? -1 : 0); } }
    }
}
