// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Pluma
{
    /// <summary>
    /// Alerta de loja recém-criada: na página de um produto (e na hora de preencher um cartão), o Akauan confere quando
    /// o site foi registrado (DomainAge.cs). Loja com menos de 90 dias ganha um aviso: golpe de loja falsa costuma
    /// usar sites criados há poucas semanas. Uma vez por site enquanto o Akauan está aberto.
    /// </summary>
    partial class MainForm
    {
        const int NewStoreDays = 90;
        readonly HashSet<string> _ageWarned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Idade do site da página (em dias), se já se sabe e se é nova; senão null.</summary>
        static int? NewSiteDays(DateTime? created)
        {
            if (!created.HasValue) return null;
            int days = (int)(DateTime.Today - created.Value.Date).TotalDays;
            return days >= 0 && days < NewStoreDays ? days : (int?)null;
        }

        static string AgeText(int days, DateTime created) =>
            (days == 0 ? L.T("hoje") : days == 1 ? L.T("ontem") : L.T("há ") + days + L.T(" dias")) + L.T(" (em ") + created.ToString("d", L.Culture) + ")";

        /// <summary>Página de produto: confere a idade da loja e avisa se ela é nova.</summary>
        async Task CheckStoreAgeAsync(BrowserTab tab, string url)
        {
            if (!_cfg.StoreAgeAlert || ShownProtected(tab)) return;
            var domain = DomainAge.DomainOf(Url.Host(url));
            if (domain.Length == 0 || _ageWarned.Contains(domain)) return;
            DateTime? created;
            try { created = await DomainAge.CreatedAsync(domain); } catch { return; }
            var days = NewSiteDays(created);
            if (days == null || IsDisposed) return;
            if (tab != _active || !ShopCurrent(tab) || !string.Equals(PagePath(tab.ShopUrl), PagePath(url), StringComparison.OrdinalIgnoreCase)) return;
            if (!_ageWarned.Add(domain)) return;
            // Este aviso vale mais que os de preço: eles não vêm por cima dele.
            _shopShown.Add(Url.Registrable(Url.Host(url)));
            if (tab.ShopKey.Length > 0) _priceShown.Add(tab.ShopKey);
            ShowNotice(L.T("⚠ Atenção: o site ") + domain + L.T(" foi registrado ") + AgeText(days.Value, created.Value) +
                       L.T(". Lojas criadas há pouco tempo são comuns em golpes: confira o CNPJ e a reputação antes de pagar."), 0,
                (L.T("Pesquisar a reputação"), () => _ = NewTab(_cfg.SearchUrl(domain + L.T(" reclame aqui golpe")), true, tab)),
                (L.T("Comparar preço em outras lojas"), () => ComparePrice(tab)),
                (L.T("Entendi"), null));
        }

        /// <summary>Para a oferta de cartão: um aviso no começo do texto, se a loja da página é nova (espera no máximo 1,5 s).</summary>
        async Task<string> StoreAgePrefixAsync(BrowserTab tab)
        {
            if (!_cfg.StoreAgeAlert || _private) return ""; // anônima: a consulta ficaria guardada
            string src = "";
            try { src = tab.View?.CoreWebView2?.Source ?? ""; } catch { }
            var domain = DomainAge.DomainOf(Url.Host(src));
            if (domain.Length == 0) return "";
            var t = DomainAge.CreatedAsync(domain);
            if (await Task.WhenAny(t, Task.Delay(1500)) != t) return "";
            DateTime? created;
            try { created = t.Result; } catch { return ""; }
            var days = NewSiteDays(created);
            return days == null ? "" : L.T("⚠ Este site (") + domain + L.T(") foi registrado ") + AgeText(days.Value, created.Value) +
                                         L.T(": lojas novas demais são comuns em golpes. ");
        }
    }
}
