// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pluma
{
    sealed class HistEntry
    {
        public string Url, Title, Key, TitleNorm;
        public int Visits, Typed;
        public long Last; // ticks UTC
        public double Base; // parte fixa da relevância (visitas e digitações), recalculada quando muda

        public void Recalc() { Base = 1 + Math.Log(1 + Visits) + 1.5 * Math.Log(1 + Typed); }

        public void SetUrl(string url) { Url = url; Key = History.KeyOf(url); }
        public void SetTitle(string t) { Title = t ?? ""; TitleNorm = WordFilter.Normalize(Title); }
    }

    /// <summary>Uma linha da lista de sugestões.</summary>
    sealed class Suggestion
    {
        public enum Kinds { History, Favorite, Search }
        public Kinds Kind;
        public string Text, Sub, Url;
        public double Score;
    }

    /// <summary>
    /// Histórico de navegação: tudo em memória para a busca ser instantânea,
    /// gravado em lote no disco (historico.db) a cada poucos segundos.
    /// </summary>
    sealed class History
    {
        const int MaxInMemory = 60000;
        public static readonly string DbFile = Path.Combine(Paths.Root, "historico.db");

        readonly object _lock = new object();
        Dictionary<string, HistEntry> _map = new Dictionary<string, HistEntry>(StringComparer.Ordinal); // trocado (já no tamanho certo) ao carregar
        readonly Dictionary<string, HistEntry> _dirty = new Dictionary<string, HistEntry>(StringComparer.Ordinal);
        readonly HashSet<string> _deleted = new HashSet<string>(StringComparer.Ordinal);
        bool _clearAll;
        readonly object _dbLock = new object();
        Db _db;
        bool _dbFailed;
        readonly Timer _timer;
        int _scheduled;
        int _started;

        public History()
        {
            // Só acorda quando há algo para gravar (antes: a cada 5 s, sempre).
            _timer = new Timer(_ => { Interlocked.Exchange(ref _scheduled, 0); Flush(); }, null, Timeout.Infinite, Timeout.Infinite);
        }

        /// <summary>
        /// Carrega o histórico um pouco depois de abrir, para não disputar disco e CPU com o motor e a primeira
        /// página (visitas feitas antes disso ficam guardadas na memória e são gravadas normalmente).
        /// Começa antes se você for à barra de endereço.
        /// </summary>
        public void ScheduleLoad() =>
            Idle.Enqueue(LoadJob, () => { if (Interlocked.Exchange(ref _started, 1) == 0) Load(); }, 3000, 2000);

        const string LoadJob = "histórico";

        static Db OpenDb()
        {
            Directory.CreateDirectory(Paths.Root);
            var db = Db.Open(DbFile, false);
            db.Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;" +
                    "CREATE TABLE IF NOT EXISTS urls(url TEXT PRIMARY KEY, title TEXT, visits INTEGER, typed INTEGER, last INTEGER);" +
                    // A leitura pega as 60 mil mais recentes: com o índice, vem na ordem, sem ordenar a tabela
                    // inteira na memória (o que pesava com um histórico grande).
                    "CREATE INDEX IF NOT EXISTS idx_urls_last ON urls(last DESC);");
            return db;
        }

        /// <summary>Agenda uma gravação daqui a 5 s (se já não houver uma agendada).</summary>
        void ScheduleFlush()
        {
            if (Interlocked.Exchange(ref _scheduled, 1) == 0) try { _timer?.Change(5000, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }

        static string FavKey(FavNode f)
        {
            if (!ReferenceEquals(f.KeySrc, f.Url) || f.KeyCache == null) { f.KeySrc = f.Url; f.KeyCache = KeyOf(f.Url); }
            return f.KeyCache;
        }

        static string FavTitle(FavNode f)
        {
            if (!ReferenceEquals(f.TitleSrc, f.Title) || f.TitleNormCache == null) { f.TitleSrc = f.Title; f.TitleNormCache = WordFilter.Normalize(f.Title ?? ""); }
            return f.TitleNormCache;
        }

        public int Count { get { lock (_lock) return _map.Count; } }

        // Apagados enquanto o histórico ainda era lido do disco: não podem voltar quando a leitura termina.
        int _clears;
        HashSet<string> _removedWhileLoading;

        // ------------------------------------------------------------------ Disco

        /// <summary>Precisa do histórico agora (você vai digitar, abriu a janela do histórico): carrega já.</summary>
        public void Start()
        {
            // Já começou na fila de folga: segue sem os descansos.
            if (Interlocked.Exchange(ref _started, 1) == 1) { Idle.Hurry(LoadJob); return; }
            Task.Run(() => Load());
        }

        void Load()
        {
            try
            {
                int clears0;
                lock (_lock) { clears0 = _clears; _removedWhileLoading = new HashSet<string>(StringComparer.Ordinal); }
                lock (_dbLock)
                {
                    if (_db == null) _db = OpenDb();
                    // Já no tamanho certo: sem copiar a lista e refazer a tabela várias vezes enquanto carrega.
                    int total = 0;
                    using (var c = _db.Prepare("SELECT COUNT(*) FROM urls"))
                        if (c.Step()) total = (int)Math.Min(MaxInMemory, c.Long(0));
                    var loaded = new List<HistEntry>(total);
                    int n = 0;
                    using (var st = _db.Prepare("SELECT url, title, visits, typed, last FROM urls ORDER BY last DESC LIMIT " + MaxInMemory))
                        while (st.Step())
                        {
                            if ((++n & 255) == 0) Idle.Pace();
                            var e = new HistEntry { Visits = (int)st.Long(2), Typed = (int)st.Long(3), Last = st.Long(4) };
                            e.SetUrl(st.Text(0) ?? "");
                            e.SetTitle(st.Text(1));
                            loaded.Add(e);
                        }
                    lock (_lock)
                    {
                        var map = new Dictionary<string, HistEntry>(loaded.Count + _map.Count + 1024, StringComparer.Ordinal);
                        foreach (var kv in _map) map[kv.Key] = kv.Value; // visitas feitas antes de carregar têm prioridade
                        // "Limpar todo o histórico" ou "excluir" durante a leitura: o que foi apagado não volta.
                        // (Também o que foi apagado antes de a leitura começar e ainda não chegou ao disco.)
                        if (_clears == clears0 && !_clearAll)
                            foreach (var e in loaded)
                                if (!map.ContainsKey(e.Url) && !_removedWhileLoading.Contains(e.Url) && !_deleted.Contains(e.Url)) map[e.Url] = e;
                        _removedWhileLoading = null;
                        _map = map;
                        _version++;
                    }
                }
            }
            catch (Exception ex)
            {
                _dbFailed = true;
                Log.Write("Histórico indisponível (fica só na memória): " + ex.Message);
            }
            // Visitas feitas antes de o banco abrir: grava agora.
            bool pending;
            lock (_lock) pending = _dirty.Count > 0 || _deleted.Count > 0 || _clearAll;
            if (pending) { Interlocked.Exchange(ref _scheduled, 0); ScheduleFlush(); }
        }

        public void Flush()
        {
            if (_dbFailed) return;
            // Banco ainda não aberto (começo da abertura): nada sai da fila, nem apagar nem limpar tudo.
            lock (_dbLock) if (_db == null) { ScheduleFlush(); return; }
            List<HistEntry> dirty;
            List<string> deleted;
            bool clear;
            lock (_lock)
            {
                if (_dirty.Count == 0 && _deleted.Count == 0 && !_clearAll) return;
                dirty = _dirty.Values.Select(e => new HistEntry { Url = e.Url, Title = e.Title, Visits = e.Visits, Typed = e.Typed, Last = e.Last }).ToList();
                deleted = _deleted.ToList();
                clear = _clearAll;
                _dirty.Clear(); _deleted.Clear(); _clearAll = false;
            }
            lock (_dbLock)
            {
                if (_db == null)
                {
                    // (Fechou no meio: devolve tudo à fila, sem passar por cima de visita mais nova.)
                    lock (_lock)
                    {
                        foreach (var e in dirty) if (!_dirty.ContainsKey(e.Url) && !(_deleted.Contains(e.Url))) _dirty[e.Url] = e;
                        foreach (var u in deleted) _deleted.Add(u);
                        _clearAll |= clear;
                    }
                    ScheduleFlush();
                    return;
                }
                try
                {
                    // Apagar de verdade: por padrão, o SQLite só marca o espaço como livre, e os endereços continuariam legíveis
                    // dentro do arquivo (e no diário dele) até outra coisa ser gravada por cima.
                    bool wipe = clear || deleted.Count > 0;
                    if (wipe) _db.Exec("PRAGMA secure_delete=ON");
                    _db.Exec("BEGIN");
                    if (clear) _db.Exec("DELETE FROM urls");
                    using (var del = _db.Prepare("DELETE FROM urls WHERE url = ?1"))
                        foreach (var u in deleted) { del.Bind(1, u); del.Step(); del.Reset(); }
                    using (var up = _db.Prepare(
                        "INSERT INTO urls(url, title, visits, typed, last) VALUES(?1, ?2, ?3, ?4, ?5) " +
                        "ON CONFLICT(url) DO UPDATE SET title = excluded.title, visits = excluded.visits, typed = excluded.typed, last = excluded.last"))
                        foreach (var e in dirty)
                        {
                            up.Bind(1, e.Url).Bind(2, e.Title ?? "").Bind(3, e.Visits).Bind(4, e.Typed).Bind(5, e.Last);
                            up.Step();
                            up.Reset();
                        }
                    _db.Exec("COMMIT");
                    if (wipe) _db.Exec("VACUUM"); // refaz o arquivo: restos em páginas já divididas o "secure_delete" não alcança
                    if (wipe) _db.Exec("PRAGMA wal_checkpoint(TRUNCATE)");
                }
                catch (Exception ex)
                {
                    Log.Write("Gravar histórico: " + ex.Message);
                    try { _db.Exec("ROLLBACK"); } catch { }
                }
            }
        }

        public void Shutdown()
        {
            _timer?.Dispose();
            // Fechou antes de o histórico carregar: abre o banco só para gravar as visitas desta vez.
            lock (_dbLock)
            {
                bool pending;
                lock (_lock) pending = _dirty.Count > 0 || _deleted.Count > 0 || _clearAll;
                if (_db == null && !_dbFailed && pending)
                    try { _db = OpenDb(); } catch (Exception ex) { Log.Write("Histórico ao fechar: " + ex.Message); }
            }
            Flush();
            lock (_dbLock) { _db?.Dispose(); _db = null; }
        }

        // ------------------------------------------------------------------ Registro

        public static bool Recordable(string url) =>
            url != null && (url.StartsWith("https://", StringComparison.Ordinal) || url.StartsWith("http://", StringComparison.Ordinal)) && url.Length < 2048;

        public void Visit(string url, string title, bool typed)
        {
            if (!Recordable(url)) return;
            lock (_lock)
            {
                if (!_map.TryGetValue(url, out var e))
                {
                    e = new HistEntry();
                    e.SetUrl(url);
                    e.SetTitle(title);
                    _map[url] = e;
                }
                else if (!string.IsNullOrEmpty(title)) e.SetTitle(title);
                e.Visits++;
                if (typed) e.Typed++;
                e.Recalc();
                e.Last = DateTime.UtcNow.Ticks;
                _dirty[url] = e; ScheduleFlush();
                _deleted.Remove(url);
                _version++;
            }
        }

        public void SetTitle(string url, string title)
        {
            if (!Recordable(url) || string.IsNullOrEmpty(title)) return;
            lock (_lock)
            {
                if (_map.TryGetValue(url, out var e) && e.Title != title)
                {
                    e.SetTitle(title);
                    _dirty[url] = e; ScheduleFlush();
                    _version++;
                }
            }
        }

        /// <summary>Junta entradas importadas de outro navegador (sem duplicar contagens se importar duas vezes).</summary>
        public int Merge(IEnumerable<HistEntry> items)
        {
            int n = 0;
            lock (_lock)
            {
                foreach (var it in items)
                {
                    if (!Recordable(it.Url)) continue;
                    if (_map.TryGetValue(it.Url, out var e))
                    {
                        e.Visits = Math.Max(e.Visits, it.Visits);
                        e.Typed = Math.Max(e.Typed, it.Typed);
                        e.Recalc();
                        if (it.Last > e.Last) e.Last = it.Last;
                        if (string.IsNullOrEmpty(e.Title) && !string.IsNullOrEmpty(it.Title)) e.SetTitle(it.Title);
                    }
                    else
                    {
                        e = new HistEntry { Visits = Math.Max(1, it.Visits), Typed = it.Typed, Last = it.Last };
                        e.SetUrl(it.Url);
                        e.SetTitle(it.Title);
                        _map[it.Url] = e;
                    }
                    _dirty[it.Url] = e; ScheduleFlush();
                    n++;
                }
                _version++;
                // Mantém a memória limitada: descarta da memória (não do disco) o que é antigo e pouco visitado.
                if (_map.Count > MaxInMemory * 1.2)
                {
                    var keep = _map.Values.OrderByDescending(Frecency).Take(MaxInMemory).ToList();
                    _map.Clear();
                    foreach (var k in keep) _map[k.Url] = k;
                }
            }
            return n;
        }

        public void Remove(string url)
        {
            lock (_lock)
            {
                _map.Remove(url);
                _dirty.Remove(url);
                _removedWhileLoading?.Add(url);
                _deleted.Add(url); ScheduleFlush();
                _version++;
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _map.Clear(); _dirty.Clear(); _deleted.Clear();
                _clears++;
                _clearAll = true; ScheduleFlush();
                _version++;
            }
            Flush();
        }

        // ------------------------------------------------------------------ Busca

        /// <summary>Chave de comparação: sem esquema, sem "www.", minúscula, sem barra final.</summary>
        public static string KeyOf(string url)
        {
            if (url == null) return "";
            var k = url;
            int s = k.IndexOf("://", StringComparison.Ordinal);
            if (s >= 0) k = k.Substring(s + 3);
            if (k.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) k = k.Substring(4);
            k = k.ToLowerInvariant();
            if (k.EndsWith("/", StringComparison.Ordinal)) k = k.Substring(0, k.Length - 1);
            return k;
        }

        static double Frecency(HistEntry e) => Frecency(e, DateTime.UtcNow.Ticks);

        static double Frecency(HistEntry e, long now)
        {
            if (e.Base == 0) e.Recalc();
            double days = (now - e.Last) / (double)TimeSpan.TicksPerDay;
            if (days < 0) days = 0;
            return e.Base / (1 + days / 30.0);
        }

        static double MatchWeight(string key, string titleNorm, string qKey, string[] tokens)
        {
            if (qKey.Length == 0) return 0;
            if (key.StartsWith(qKey, StringComparison.Ordinal)) return 4;
            int i = key.IndexOf(qKey, StringComparison.Ordinal);
            if (i > 0 && (key[i - 1] == '.' || key[i - 1] == '/')) return 2.5; // início de subdomínio ou de trecho do caminho
            if (i > 0) return 1.5;
            // (Chegando aqui, o endereço não contém o texto todo: a palavra que for igual a ele nem é procurada de novo.)
            foreach (var t in tokens)
                if (titleNorm.IndexOf(t, StringComparison.Ordinal) < 0 && (t == qKey || key.IndexOf(t, StringComparison.Ordinal) < 0)) return 0;
            return 1.2;
        }

        // Cache da última busca: ao continuar digitando ("g" -> "g1" -> "g1."), só os
        // resultados anteriores precisam ser examinados de novo.
        int _version;
        string _lastQ, _lastKey, _lastCq;
        int _lastVersion = -1, _lastCVersion = -1;
        List<HistEntry> _lastMatches, _lastCMatches;
        // O melhor autocompletar encontrado na mesma passada da busca (Complete usa sem varrer o histórico de novo).
        string _bestCq, _bestCKey;
        double _bestCScore;
        int _bestCVersion = -1;

        /// <summary>Sugestões do histórico e dos favoritos para o que foi digitado.</summary>
        public List<Suggestion> Search(string input, int max, FavoritesStore favs, WordFilter filter)
        {
            var qn = WordFilter.Normalize((input ?? "").Trim());
            var qKey = KeyOf(qn);
            var tokens = qn.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var results = new List<Suggestion>();
            if (qKey.Length == 0) return results;

            int k = max * 3;
            var top = new TopK(k);
            long now = DateTime.UtcNow.Ticks;
            lock (_lock)
            {
                // Continuação da busca anterior: só os achados dela podem servir. Vale só se o texto E o endereço
                // procurado continuam o anterior: "www" seguido de "www.g" procura "g" (o "www." sai), e "http:/"
                // seguido de "http://g" também; reaproveitar ali deixava de fora quase tudo.
                IEnumerable<HistEntry> pool = _lastQ != null && _lastVersion == _version && qn.StartsWith(_lastQ, StringComparison.Ordinal) &&
                                              qKey.StartsWith(_lastKey, StringComparison.Ordinal)
                    ? (IEnumerable<HistEntry>)_lastMatches : _map.Values;
                var matches = new List<HistEntry>();
                string bestKey = null;
                double bestC = 0;
                foreach (var e in pool)
                {
                    double w = MatchWeight(e.Key, e.TitleNorm, qKey, tokens);
                    if (w <= 0) continue;
                    matches.Add(e);
                    double fr = Frecency(e, now);
                    double score = w * fr;
                    if (e.Key.IndexOf('/') < 0) score *= 1.6; // a página inicial do site vem antes das internas
                    top.Push(score, e);
                    // Começa pelo que foi digitado (peso 4): candidato ao autocompletar, com a conta do Complete.
                    if (w == 4)
                    {
                        double c = fr * (e.Typed > 0 ? 2 : 1);
                        if (c > bestC) { bestC = c; bestKey = e.Key; }
                    }
                }
                _lastQ = qn; _lastKey = qKey; _lastMatches = matches; _lastVersion = _version;
                _bestCq = qKey; _bestCKey = bestKey; _bestCScore = bestC; _bestCVersion = _version;
            }
            foreach (var kv in top.Items)
            {
                var e = kv.Value;
                if (filter.MatchesNormalized(e.TitleNorm)) continue;
                results.Add(new Suggestion { Kind = Suggestion.Kinds.History, Text = Display(e.Title, e.Url), Sub = e.Url, Url = e.Url, Score = kv.Key });
            }
            if (favs != null)
            {
                // Primeiro os favoritos que combinam; depois, numa trava só, as visitas de cada um (antes: uma trava
                // e uma leitura do relógio por favorito, a cada tecla).
                List<KeyValuePair<FavNode, double>> favHits = null;
                foreach (var f in favs.AllLinks())
                {
                    var key = FavKey(f);
                    var tn = FavTitle(f);
                    double w = MatchWeight(key, tn, qKey, tokens);
                    if (w <= 0 || filter.MatchesNormalized(tn)) continue;
                    (favHits ?? (favHits = new List<KeyValuePair<FavNode, double>>())).Add(new KeyValuePair<FavNode, double>(f, w));
                }
                if (favHits != null)
                    lock (_lock)
                        foreach (var hit in favHits)
                        {
                            var f = hit.Key;
                            _map.TryGetValue(f.Url, out var h);
                            double score = hit.Value * (h != null ? Frecency(h, now) : 1.5) * 2.5;
                            results.Add(new Suggestion { Kind = Suggestion.Kinds.Favorite, Text = Display(f.Title, f.Url), Sub = f.Url, Url = f.Url, Score = score });
                        }
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            return results.OrderByDescending(r => r.Score)
                          .Where(r => seen.Add(KeyOf(r.Url)))
                          .Take(max).ToList();
        }

        static string Display(string title, string url) => string.IsNullOrWhiteSpace(title) ? KeyOf(url) : title;

        /// <summary>Guarda só os K melhores; quase sempre descarta com uma única comparação.</summary>
        sealed class TopK
        {
            public readonly List<KeyValuePair<double, HistEntry>> Items;
            readonly int _k;
            int _worst;
            double _worstScore = double.MaxValue;
            public TopK(int k) { _k = k; Items = new List<KeyValuePair<double, HistEntry>>(k); }

            public void Push(double score, HistEntry e)
            {
                if (Items.Count < _k)
                {
                    Items.Add(new KeyValuePair<double, HistEntry>(score, e));
                    if (Items.Count == _k) FindWorst();
                    return;
                }
                if (score <= _worstScore) return;
                Items[_worst] = new KeyValuePair<double, HistEntry>(score, e);
                FindWorst();
            }

            void FindWorst()
            {
                _worst = 0;
                for (int i = 1; i < Items.Count; i++) if (Items[i].Key < Items[_worst].Key) _worst = i;
                _worstScore = Items[_worst].Key;
            }
        }

        /// <summary>
        /// Autocompletar da barra: "g1" vira "g1.globo.com". Devolve o texto completo
        /// (começando exatamente pelo que foi digitado) ou null.
        /// </summary>
        public string Complete(string typed, FavoritesStore favs)
        {
            if (string.IsNullOrEmpty(typed) || typed.IndexOf(' ') >= 0) return null;
            var q = typed.ToLowerInvariant();
            if (q.StartsWith("http", StringComparison.Ordinal) && q.Contains("://")) return null;
            if (q.StartsWith("www.", StringComparison.Ordinal)) q = q.Substring(4);
            if (q.Length == 0) return null;

            string best = null;
            double bestScore = 0;
            long now = DateTime.UtcNow.Ticks;
            void Consider(string key, double score)
            {
                int slash = key.IndexOf('/');
                var host = slash < 0 ? key : key.Substring(0, slash);
                var completion = q.Length <= host.Length ? host : key; // completa até o site; depois, o caminho
                if (score > bestScore) { bestScore = score; best = completion; }
            }
            lock (_lock)
            {
                if (_bestCq == q && _bestCVersion == _version)
                {
                    // A busca das sugestões (feita antes, para o mesmo texto) já achou o melhor: sem outra passada.
                    if (_bestCKey != null) Consider(_bestCKey, _bestCScore);
                }
                else
                {
                    IEnumerable<HistEntry> pool = _lastCq != null && _lastCVersion == _version && q.StartsWith(_lastCq, StringComparison.Ordinal)
                        ? (IEnumerable<HistEntry>)_lastCMatches : _map.Values;
                    var matches = new List<HistEntry>();
                    foreach (var e in pool)
                    {
                        if (!e.Key.StartsWith(q, StringComparison.Ordinal)) continue;
                        matches.Add(e);
                        double sc = Frecency(e, now) * (e.Typed > 0 ? 2 : 1);
                        if (sc > bestScore) Consider(e.Key, sc);
                    }
                    _lastCq = q; _lastCMatches = matches; _lastCVersion = _version;
                }
            }
            if (favs != null)
                foreach (var f in favs.AllLinks())
                {
                    var key = FavKey(f);
                    if (key.StartsWith(q, StringComparison.Ordinal)) Consider(key, 3);
                }
            if (best == null) return null;
            // Preserva o que a pessoa digitou (inclusive "www." e maiúsculas) e só acrescenta o resto.
            int skip = typed.ToLowerInvariant().StartsWith("www.", StringComparison.Ordinal) ? 4 : 0;
            var rest = best.Substring(typed.Length - skip);
            return rest.Length == 0 ? null : typed + rest;
        }

        /// <summary>Lista para a janela de histórico.</summary>
        public List<HistEntry> Recent(string filterText, int max)
        {
            var qn = WordFilter.Normalize((filterText ?? "").Trim());
            lock (_lock)
            {
                IEnumerable<HistEntry> q = _map.Values;
                if (qn.Length > 0) q = q.Where(e => e.Key.Contains(qn) || e.TitleNorm.Contains(qn));
                return q.OrderByDescending(e => e.Last).Take(max).ToList();
            }
        }
    }
}
