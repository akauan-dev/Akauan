// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Pluma
{
    /// <summary>Um servidor de DNS testado e o que se mediu nele.</summary>
    sealed class DnsCandidate
    {
        public string Name;
        public IPAddress Primary, Secondary;
        public string Note = "";
        public bool IsCurrent;
        public bool Recommendable = true;
        public readonly List<double> Times = new List<double>();
        public int Queries, Failures;
        public bool GaveUp;
        /// <summary>Endereço que este DNS indicou para cada site dos servidores de conteúdo (vídeo, imagens).</summary>
        public readonly Dictionary<string, IPAddress> Cdn = new Dictionary<string, IPAddress>(StringComparer.Ordinal);
        public double CdnMs = double.NaN;   // média do tempo de conexão aos servidores indicados

        public double Median
        {
            get
            {
                if (Times.Count == 0) return double.NaN;
                var t = Times.OrderBy(x => x).ToList();
                return t.Count % 2 == 1 ? t[t.Count / 2] : (t[t.Count / 2 - 1] + t[t.Count / 2]) / 2;
            }
        }
        public double FailRate => Queries == 0 ? 1 : (double)Failures / Queries;
        public bool Usable => Times.Count > 0 && FailRate < 0.05 && !GaveUp;
    }

    sealed class DnsReport
    {
        public List<DnsCandidate> All = new List<DnsCandidate>();
        public DnsCandidate Current, Recommended;
        public string Verdict = "";
        public bool VpnActive;
        public string VpnName = "";
    }

    /// <summary>
    /// Teste de DNS (menu ⋯ > Mais ferramentas > Testar DNS). Roda só quando pedido: alguns segundos de mensagens pequenas pela
    /// rede, quase nada de CPU. Mede o DNS que o computador usa hoje contra os públicos, em duas coisas:
    ///  1) quanto cada um demora para responder (sites comuns no Brasil);
    ///  2) quão perto ficam os servidores de conteúdo que ele indica (YouTube, Globo, Meta, Mercado Livre).
    ///     As operadoras costumam ter servidores de vídeo dentro da própria rede, e o DNS delas é o que manda
    ///     você para eles: um DNS que responde mais rápido pode mandar para servidores mais longe.
    /// Não muda nada sozinho: só recomenda, e só quando a diferença vale a pena.
    /// </summary>
    static class DnsBench
    {
        internal static readonly string[] Sites =
        {
            "www.google.com", "www.youtube.com", "g1.globo.com", "www.uol.com.br",
            "web.whatsapp.com", "www.instagram.com", "www.mercadolivre.com.br", "www.gov.br",
        };
        internal static readonly string[] CdnHosts =
        {
            "i.ytimg.com", "s2.glbimg.com", "static.xx.fbcdn.net", "http2.mlstatic.com",
        };

        public const int Rounds = 3;
        public static int TimeoutMs = 1000;
        public static int Port = 53; // trocado nos testes

        static IPAddress Ip(string s) => IPAddress.Parse(s);

        public static List<DnsCandidate> PublicResolvers() => new List<DnsCandidate>
        {
            new DnsCandidate { Name = "Cloudflare", Primary = Ip("1.1.1.1"), Secondary = Ip("1.0.0.1") },
            new DnsCandidate { Name = "Google", Primary = Ip("8.8.8.8"), Secondary = Ip("8.8.4.4") },
            new DnsCandidate { Name = "Quad9", Primary = Ip("9.9.9.9"), Secondary = Ip("149.112.112.112"), Note = L.T("bloqueia sites maliciosos") },
            new DnsCandidate { Name = "OpenDNS", Primary = Ip("208.67.222.222"), Secondary = Ip("208.67.220.220"), Note = L.T("da Cisco") },
            new DnsCandidate { Name = "Control D", Primary = Ip("76.76.2.0"), Secondary = Ip("76.76.10.0"), Note = L.T("sem filtro") },
            new DnsCandidate { Name = "DNS.SB", Primary = Ip("185.222.222.222"), Secondary = Ip("45.11.45.11"), Note = L.T("foco em privacidade") },
            new DnsCandidate { Name = L.T("AdGuard sem filtro"), Primary = Ip("94.140.14.140"), Secondary = Ip("94.140.14.141"), Note = L.T("não bloqueia nada") },
            new DnsCandidate { Name = "CleanBrowsing", Primary = Ip("185.228.168.9"), Secondary = Ip("185.228.169.9"), Note = L.T("bloqueia sites maliciosos") },
            new DnsCandidate { Name = "Comodo", Primary = Ip("8.26.56.26"), Secondary = Ip("8.20.247.20"), Note = L.T("bloqueia sites maliciosos") },
            new DnsCandidate { Name = "AdGuard", Primary = Ip("94.140.14.14"), Secondary = Ip("94.140.15.15"),
                               Note = L.T("bloqueia anúncios no PC todo"), Recommendable = false },
        };

        /// <summary>Servidores de DNS que o Windows usa agora (das conexões ativas).</summary>
        public static List<IPAddress> SystemServers()
        {
            var list = new List<IPAddress>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    IPInterfaceProperties p;
                    try { p = ni.GetIPProperties(); } catch { continue; }
                    // Só conexões que saem para a internet (com roteador); a VPN entra mesmo sem roteador.
                    bool gateway = p.GatewayAddresses.Any(g => g.Address != null && !g.Address.Equals(IPAddress.Any));
                    if (!gateway && !LooksLikeVpn(ni)) continue;
                    foreach (var a in p.DnsAddresses)
                    {
                        if (a.AddressFamily == AddressFamily.InterNetworkV6 && (a.IsIPv6SiteLocal || a.IsIPv6LinkLocal)) continue; // fec0::… e fe80::… (sobras do Windows)
                        if (!list.Contains(a)) list.Add(a);
                    }
                }
            }
            catch (Exception ex) { Log.Write("DNS do sistema: " + ex.Message); }
            // IPv4 primeiro: é o caminho mais comum e o que a comparação usa.
            return list.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).ToList();
        }

        static bool LooksLikeVpn(NetworkInterface ni)
        {
            if (ni.NetworkInterfaceType == NetworkInterfaceType.Ppp || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) return true;
            var d = ((ni.Description ?? "") + " " + (ni.Name ?? "")).ToLowerInvariant();
            return d.Contains("vpn") || d.Contains("check point") || d.Contains("checkpoint") || d.Contains("tap-") || d.Contains("wireguard") ||
                   d.Contains("fortinet") || d.Contains("anyconnect") || d.Contains("pangp") || d.Contains("globalprotect");
        }

        public static string ActiveVpn()
        {
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                    if (ni.OperationalStatus == OperationalStatus.Up && LooksLikeVpn(ni)) return ni.Description ?? ni.Name;
            }
            catch { }
            return null;
        }

        // ------------------------------------------------------------------ Mensagens de DNS

        internal static byte[] BuildQuery(string name, ushort id)
        {
            var b = new List<byte> { (byte)(id >> 8), (byte)id, 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 }; // pede recursão; 1 pergunta
            foreach (var label in name.TrimEnd('.').Split('.'))
            {
                var bytes = Encoding.ASCII.GetBytes(label);
                if (bytes.Length == 0 || bytes.Length > 63) throw new ArgumentException("nome inválido: " + name);
                b.Add((byte)bytes.Length);
                b.AddRange(bytes);
            }
            b.Add(0);
            b.AddRange(new byte[] { 0, 1, 0, 1 }); // tipo A, classe IN
            return b.ToArray();
        }

        static bool SkipName(byte[] r, ref int i)
        {
            for (int guard = 0; guard < 128; guard++)
            {
                if (i >= r.Length) return false;
                int len = r[i];
                if (len == 0) { i++; return true; }
                if ((len & 0xC0) == 0xC0) { i += 2; return i <= r.Length; } // ponteiro de compressão
                i += len + 1;
            }
            return false;
        }

        /// <summary>Endereços IPv4 da resposta. Null se a resposta não é desta pergunta ou veio quebrada.</summary>
        internal static List<IPAddress> ParseAnswer(byte[] r, ushort id, out int rcode)
        {
            rcode = -1;
            if (r == null || r.Length < 12) return null;
            if (((r[0] << 8) | r[1]) != id || (r[2] & 0x80) == 0) return null; // outra pergunta / não é resposta
            rcode = r[3] & 0x0F;
            int qd = (r[4] << 8) | r[5], an = (r[6] << 8) | r[7];
            int i = 12;
            for (int q = 0; q < qd; q++) { if (!SkipName(r, ref i)) return null; i += 4; }
            var ips = new List<IPAddress>();
            for (int a = 0; a < an; a++)
            {
                if (!SkipName(r, ref i) || i + 10 > r.Length) return ips.Count > 0 ? ips : null;
                int type = (r[i] << 8) | r[i + 1];
                int rdlen = (r[i + 8] << 8) | r[i + 9];
                i += 10;
                if (i + rdlen > r.Length) break;
                if (type == 1 && rdlen == 4) ips.Add(new IPAddress(new[] { r[i], r[i + 1], r[i + 2], r[i + 3] }));
                i += rdlen;
            }
            return ips;
        }

        static int _id = Environment.TickCount;

        /// <summary>Uma pergunta: tempo em ms e endereços, ou null (sem resposta no prazo, ou erro).</summary>
        internal static async Task<Tuple<double, List<IPAddress>>> QueryAsync(IPAddress server, string name)
        {
            var id = (ushort)Interlocked.Increment(ref _id);
            var q = BuildQuery(name, id);
            using (var udp = new UdpClient(server.AddressFamily))
            {
                var sw = Stopwatch.StartNew();
                try
                {
                    await udp.SendAsync(q, q.Length, new IPEndPoint(server, Port)).ConfigureAwait(false);
                    while (true)
                    {
                        var left = TimeoutMs - (int)sw.ElapsedMilliseconds;
                        if (left <= 0) return null;
                        var recv = udp.ReceiveAsync();
                        var done = await Task.WhenAny(recv, Task.Delay(left)).ConfigureAwait(false);
                        if (done != recv)
                        {
                            _ = recv.ContinueWith(t => { var _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                            return null;
                        }
                        var res = await recv.ConfigureAwait(false);
                        var ips = ParseAnswer(res.Buffer, id, out int rcode);
                        if (ips == null) continue; // resposta atrasada de outra pergunta: espera a certa
                        double ms = sw.Elapsed.TotalMilliseconds;
                        if (rcode != 0 && rcode != 3) return null; // falha do servidor (3 = nome não existe: respondeu)
                        return Tuple.Create(ms, ips);
                    }
                }
                catch { return null; }
            }
        }

        /// <summary>Tempo de conexão (ms) até um servidor na porta 443; o menor de algumas tentativas.</summary>
        internal static async Task<double> ConnectMsAsync(IPAddress ip, int tries = 3)
        {
            double best = double.NaN;
            for (int t = 0; t < tries; t++)
            {
                using (var s = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp))
                {
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        var c = Task.Factory.FromAsync(s.BeginConnect, s.EndConnect, (EndPoint)new IPEndPoint(ip, 443), null);
                        var done = await Task.WhenAny(c, Task.Delay(TimeoutMs)).ConfigureAwait(false);
                        if (done != c) { _ = c.ContinueWith(x => { var _ = x.Exception; }, TaskContinuationOptions.OnlyOnFaulted); continue; }
                        await c.ConfigureAwait(false);
                        double ms = sw.Elapsed.TotalMilliseconds;
                        if (double.IsNaN(best) || ms < best) best = ms;
                    }
                    catch { }
                }
            }
            return best;
        }

        // ------------------------------------------------------------------ Teste completo

        public static async Task<DnsReport> RunAsync(IProgress<string> progress, CancellationToken ct, List<DnsCandidate> candidates = null)
        {
            var rep = new DnsReport();
            var vpn = ActiveVpn();
            rep.VpnActive = vpn != null;
            rep.VpnName = vpn ?? "";

            var list = candidates ?? PublicResolvers();
            if (candidates == null)
            {
                var sys = SystemServers();
                if (sys.Count > 0)
                {
                    // Já usa um dos públicos: ele mesmo é o "atual".
                    var same = list.FirstOrDefault(c => sys.Contains(c.Primary) || (c.Secondary != null && sys.Contains(c.Secondary)));
                    if (same != null) { same.IsCurrent = true; same.Name += L.T(" (atual)"); }
                    else
                    {
                        var local = IsPrivate(sys[0]);
                        list.Insert(0, new DnsCandidate
                        {
                            Name = L.T("Atual") + (local ? " (roteador)" : ""),
                            Primary = sys[0], Secondary = sys.Count > 1 ? sys[1] : null,
                            Note = local ? L.T("o roteador repassa ao DNS da operadora") : "",
                            IsCurrent = true,
                        });
                    }
                }
            }
            rep.All = list;
            rep.Current = list.FirstOrDefault(c => c.IsCurrent);

            // 1) Tempo de resposta. Cada DNS em paralelo; dentro de cada um, uma pergunta por vez.
            progress?.Report(L.T("Medindo o tempo de resposta de cada DNS…"));
            await Task.WhenAll(list.Select(c => Task.Run(async () =>
            {
                int inARow = 0;
                for (int round = 0; round < Rounds && !c.GaveUp; round++)
                {
                    foreach (var site in Sites)
                    {
                        if (ct.IsCancellationRequested) return;
                        c.Queries++;
                        var r = await QueryAsync(c.Primary, site).ConfigureAwait(false);
                        if (r == null)
                        {
                            c.Failures++;
                            if (++inARow >= 4) { c.GaveUp = true; break; } // não responde: não espera o resto
                            continue;
                        }
                        inARow = 0;
                        c.Times.Add(r.Item1);
                    }
                }
                // Para onde cada um manda você nos servidores de conteúdo.
                if (!c.GaveUp)
                    foreach (var h in CdnHosts)
                    {
                        if (ct.IsCancellationRequested) return;
                        var r = await QueryAsync(c.Primary, h).ConfigureAwait(false);
                        if (r != null && r.Item2.Count > 0) c.Cdn[h] = r.Item2[0];
                    }
            }, ct))).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            // 2) Distância até os servidores de conteúdo indicados (cada endereço medido uma vez só).
            progress?.Report(L.T("Medindo a distância até os servidores de vídeo e imagens…"));
            var ips = list.SelectMany(c => c.Cdn.Values).Distinct().ToList();
            var connect = new Dictionary<IPAddress, double>();
            using (var gate = new SemaphoreSlim(4))
            {
                await Task.WhenAll(ips.Select(async ip =>
                {
                    await gate.WaitAsync(ct).ConfigureAwait(false);
                    try { var ms = await ConnectMsAsync(ip).ConfigureAwait(false); lock (connect) connect[ip] = ms; }
                    finally { gate.Release(); }
                })).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            // Compara só os sites que todos os DNS usáveis resolveram (justo para todos). Servidor indicado que não
            // aceita conexão conta como o pior caso: mandar você para um servidor que não responde é o pior resultado.
            var usable = list.Where(c => c.Usable).ToList();
            var common = CdnHosts.Where(h => usable.All(c => c.Cdn.ContainsKey(h))).ToList();
            foreach (var c in usable)
                if (common.Count > 0)
                    c.CdnMs = common.Average(h => connect.TryGetValue(c.Cdn[h], out var ms) && !double.IsNaN(ms) ? ms : TimeoutMs);
            // Ninguém conseguiu conectar a nada (rede que bloqueia): a distância não diz nada, fica de fora.
            if (usable.Count > 0 && usable.All(c => c.CdnMs >= TimeoutMs)) foreach (var c in usable) c.CdnMs = double.NaN;

            Decide(rep);
            return rep;
        }

        static bool IsPrivate(IPAddress a)
        {
            if (a.AddressFamily == AddressFamily.InterNetworkV6) return a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || (a.GetAddressBytes()[0] & 0xFE) == 0xFC;
            var b = a.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || b[0] == 127;
        }

        /// <summary>
        /// Recomenda trocar só quando vale a pena de verdade: o atual falha, ou outro responde bem mais rápido
        /// (25 ms ou mais) sem mandar você para servidores de conteúdo mais longe.
        /// </summary>
        internal static void Decide(DnsReport rep)
        {
            var cur = rep.Current;
            var choices = rep.All.Where(c => !c.IsCurrent && c.Recommendable && c.Usable).ToList();
            Func<DnsCandidate, double> score = c => c.Median + (double.IsNaN(c.CdnMs) ? 0 : c.CdnMs);
            var best = choices.OrderBy(score).FirstOrDefault();

            if (cur == null)
            {
                rep.Verdict = L.T("Não foi possível descobrir o DNS que o computador usa hoje, então não há com o que comparar.");
                return;
            }
            if (best == null)
            {
                rep.Verdict = cur.Usable ? L.T("Mantenha o DNS atual: nenhum dos outros respondeu de forma confiável daqui.")
                                         : L.T("Nenhum DNS respondeu de forma confiável. Confira a conexão com a internet e teste de novo.");
                return;
            }
            if (!cur.Usable)
            {
                rep.Recommended = best;
                rep.Verdict = L.T("O DNS atual falhou em ") + Pct(cur.FailRate) + L.T(" das consultas. Troque para o ") + best.Name +
                              L.T(": respondeu em ") + Ms(best.Median) + L.T(" sem falhas.");
                return;
            }
            Func<DnsCandidate, double> worseOf = c => double.IsNaN(c.CdnMs) || double.IsNaN(cur.CdnMs) ? 0 : c.CdnMs - cur.CdnMs;
            // O melhor que já cumpre as duas condições (mais rápido e sem afastar o vídeo); se nenhum cumpre, o melhor
            // no geral, só para explicar por que não vale trocar.
            var good = choices.Where(c => cur.Median - c.Median >= 25 && worseOf(c) <= 3).OrderBy(score).FirstOrDefault();
            if (good != null) best = good;
            double gain = cur.Median - best.Median;
            double worse = worseOf(best);
            if (gain >= 25 && worse <= 3)
            {
                rep.Recommended = best;
                rep.Verdict = L.T("Vale trocar para o ") + best.Name + L.T(": responde ") + Ms(gain) + L.T(" mais rápido que o atual") +
                              (worse <= -3 ? L.T(" e ainda indica servidores de conteúdo mais perto de você.") : L.T(", sem afastar os servidores de vídeo."));
                return;
            }
            if (gain >= 25)
                rep.Verdict = L.T("Mantenha o DNS atual. O ") + best.Name + L.T(" responde ") + Ms(gain) + L.T(" mais rápido, mas manda você para servidores de ") +
                              L.T("vídeo e imagens ") + Ms(worse) + L.T(" mais longe: o que se ganha na consulta, perde-se em cada vídeo.");
            else
                rep.Verdict = L.T("Mantenha o DNS atual: está entre os mais rápidos daqui (") + Ms(cur.Median) + L.T("). Trocar ganharia, no máximo, ") +
                              Ms(Math.Max(0, gain)) + L.T(" na primeira visita a cada site.");
        }

        internal static string Ms(double v) => double.IsNaN(v) ? "—" : Math.Round(v).ToString("0", CultureInfo.InvariantCulture) + " ms";
        static string Pct(double v) => Math.Round(v * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
    }

    /// <summary>Janela do teste de DNS.</summary>
    sealed class DnsTestForm : Form
    {
        readonly Button _run, _copy;
        readonly Label _status, _verdict;
        readonly ListView _table;
        readonly TextBox _how;
        CancellationTokenSource _cts;
        DnsReport _report;

        public DnsTestForm()
        {
            Text = L.T("Testar DNS");
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            int S(int px) => Dpi.S(this, px);
            ClientSize = new Size(S(700), S(646));

            Controls.Add(new Label
            {
                Text = L.T("Compara o DNS que o computador usa hoje com dez DNS públicos: quanto cada um demora para responder e ") +
                       L.T("quão perto ficam os servidores de vídeo e imagens que ele indica. Leva poucos segundos e não muda nada sozinho."),
                Location = new Point(S(14), S(12)), Size = new Size(S(672), S(52)),
            });
            _run = new Button { Text = L.T("Testar"), Location = new Point(S(14), S(70)), Size = new Size(S(100), S(30)) };
            _run.Click += async (s, e) => await RunAsync();
            Controls.Add(_run);
            _status = new Label { Location = new Point(S(124), S(76)), Size = new Size(S(560), S(20)), ForeColor = SystemColors.GrayText };
            Controls.Add(_status);

            _table = new ListView
            {
                View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable,
                Location = new Point(S(14), S(110)), Size = new Size(S(672), S(260)),
            };
            _table.Columns.Add("DNS", S(120));
            _table.Columns.Add(L.T("Endereço"), S(112));
            _table.Columns.Add(L.T("Resposta"), S(72), HorizontalAlignment.Right);
            _table.Columns.Add(L.T("Falhas"), S(54), HorizontalAlignment.Right);
            _table.Columns.Add(L.T("Até o vídeo"), S(78), HorizontalAlignment.Right);
            _table.Columns.Add(L.T("Observação"), S(230));
            Controls.Add(_table);

            _verdict = new Label { Location = new Point(S(14), S(380)), Size = new Size(S(672), S(88)), Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };
            Controls.Add(_verdict);
            _how = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Visible = false,
                Location = new Point(S(14), S(472)), Size = new Size(S(672), S(118)), BackColor = SystemColors.Window,
            };
            Controls.Add(_how);
            _copy = new Button { Text = L.T("Copiar endereços"), Visible = false, Location = new Point(S(14), S(602)), Size = new Size(S(130), S(30)) };
            _copy.Click += (s, e) =>
            {
                var r = _report?.Recommended;
                if (r == null) return;
                try { Clipboard.SetText(r.Primary + (r.Secondary != null ? "\r\n" + r.Secondary : "")); _status.Text = L.T("Endereços copiados."); } catch { }
            };
            Controls.Add(_copy);
            var close = new Button { Text = L.T("Fechar"), DialogResult = DialogResult.Cancel, Location = new Point(S(586), S(602)), Size = new Size(S(100), S(30)) };
            Controls.Add(close);
            CancelButton = close;
            FormClosing += (s, e) => { try { _cts?.Cancel(); } catch { } };
        }

        async Task RunAsync()
        {
            _run.Enabled = false;
            _table.Items.Clear();
            _verdict.Text = "";
            _how.Visible = _copy.Visible = false;
            _cts = new CancellationTokenSource();
            var progress = new Progress<string>(t => { if (!IsDisposed) _status.Text = t; });
            try
            {
                var sw = Stopwatch.StartNew();
                _report = await DnsBench.RunAsync(progress, _cts.Token);
                if (IsDisposed) return;
                ShowReport(_report);
                _status.Text = L.T("Teste feito em ") + (sw.ElapsedMilliseconds / 1000.0).ToString("0.0", L.Culture) + " s.";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log.Write("Teste de DNS: " + ex);
                if (!IsDisposed) _status.Text = L.T("O teste falhou: ") + ex.Message;
            }
            finally { if (!IsDisposed) _run.Enabled = true; }
        }

        void ShowReport(DnsReport rep)
        {
            _table.BeginUpdate();
            foreach (var c in rep.All)
            {
                var it = new ListViewItem(c.Name);
                it.SubItems.Add(c.Primary.ToString());
                it.SubItems.Add(c.GaveUp || c.Times.Count == 0 ? L.T("não responde") : DnsBench.Ms(c.Median));
                it.SubItems.Add(c.Queries == 0 ? "—" : c.Failures + "/" + c.Queries);
                it.SubItems.Add(c.CdnMs >= DnsBench.TimeoutMs ? L.T("não conecta") : DnsBench.Ms(c.CdnMs));
                it.SubItems.Add(c.Note);
                if (c == rep.Recommended) it.Font = new Font(_table.Font, FontStyle.Bold);
                if (c.IsCurrent) it.BackColor = Color.FromArgb(235, 243, 252);
                _table.Items.Add(it);
            }
            _table.EndUpdate();

            var v = rep.Verdict;
            if (rep.VpnActive)
                v += L.T("\nVPN ligada (") + rep.VpnName + L.T("): o resultado vale para a VPN. Para decidir sobre a sua internet, teste com ela desligada.");
            _verdict.Text = v;

            var r = rep.Recommended;
            if (r != null)
            {
                _how.Text =
                    L.T("Como trocar no Windows (vale para o computador todo):\r\n") +
                    L.T("1. Tecla Windows + R, digite ncpa.cpl e Enter.\r\n") +
                    L.T("2. Botão direito na conexão que você usa (Wi-Fi ou Ethernet) > Propriedades.\r\n") +
                    L.T("3. \"Protocolo IP Versão 4 (TCP/IPv4)\" > Propriedades > \"Usar os seguintes endereços de servidor DNS\".\r\n") +
                    L.T("4. Preferencial: ") + r.Primary + (r.Secondary != null ? L.T("    Alternativo: ") + r.Secondary : "") + L.T(" > OK.\r\n") +
                    L.T("Para desfazer, volte para \"Obter o endereço dos servidores DNS automaticamente\".");
                _how.Visible = _copy.Visible = true;
            }
        }
    }
}
