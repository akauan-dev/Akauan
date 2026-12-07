// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace Pluma
{
    /// <summary>
    /// Adianta a consulta de DNS de sites que você provavelmente vai abrir (o que está digitando,
    /// os favoritos). Usa o DNS do próprio Windows: respeita VPN e configurações de rede.
    /// Cada site é consultado no máximo uma vez a cada 5 minutos.
    /// </summary>
    static class DnsWarm
    {
        static readonly Dictionary<string, DateTime> Recent = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        static readonly object Gate = new object();
        static readonly SemaphoreSlim Slots = new SemaphoreSlim(4); // no máximo 4 consultas ao mesmo tempo

        static DnsWarm()
        {
            // Rede trocada (outro Wi-Fi, VPN, volta da suspensão): as respostas antigas não valem mais.
            // Esquece quais sites já foram aquecidos, para aquecer de novo na rede nova sem esperar 5 minutos.
            try
            {
                System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += (s, e) => Forget();
                System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += (s, e) => Forget();
            }
            catch { }
        }

        public static void Forget() { lock (Gate) Recent.Clear(); }

        /// <summary>Nome de site válido para consulta (sem IP, sem localhost, só caracteres de domínio).</summary>
        public static bool Valid(string host)
        {
            if (string.IsNullOrEmpty(host) || host.Length < 4 || host.Length > 253 || host.IndexOf('.') <= 0) return false;
            if (host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal) || host.EndsWith(".local", StringComparison.Ordinal)) return false;
            if (IPAddress.TryParse(host, out _)) return false;
            foreach (var c in host)
                if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '-')) return false;
            return true;
        }

        /// <summary>Marca o site como aquecido agora. Devolve false se já foi nos últimos minutos.</summary>
        public static bool Claim(string host, TimeSpan window)
        {
            lock (Gate)
            {
                var now = DateTime.UtcNow;
                if (Recent.TryGetValue(host, out var t) && now - t < window) return false;
                if (Recent.Count > 1000)
                    foreach (var k in Recent.Where(kv => now - kv.Value > window).Select(kv => kv.Key).ToList()) Recent.Remove(k);
                Recent[host] = now;
                return true;
            }
        }

        public static void Warm(string host)
        {
            host = (host ?? "").Trim().ToLowerInvariant();
            if (!Valid(host) || !Claim(host, TimeSpan.FromMinutes(5))) return;
            Task.Run(async () =>
            {
                await Slots.WaitAsync().ConfigureAwait(false);
                try { await Dns.GetHostAddressesAsync(host).ConfigureAwait(false); }
                catch { /* site inexistente ou sem rede: nada a fazer */ }
                finally { Slots.Release(); }
            });
        }

        public static void WarmMany(IEnumerable<string> hosts)
        {
            foreach (var h in hosts) Warm(h);
        }
    }
}
