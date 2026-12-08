// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace Pluma
{
    /// <summary>
    /// Tradução de páginas pelo Google Tradutor (o mesmo serviço do Chrome): a página abre pelo endereço
    /// "site-com.translate.goog", já em português, e os links clicados lá continuam traduzidos. Nada roda no
    /// computador além da própria página. (O tradutor embutido no motor existe no WebView2, mas sem nenhum
    /// idioma: todos os pares respondem "unavailable".)
    /// </summary>
    sealed partial class MainForm
    {
        const string TranslateSuffix = ".translate.goog";

        static string LangBase(string lang)
        {
            var l = (lang ?? "").Trim().ToLowerInvariant();
            int i = l.IndexOfAny(new[] { '-', '_' });
            return i > 0 ? l.Substring(0, i) : l;
        }

        static readonly Dictionary<string, string> LangNames = new Dictionary<string, string>
        {
            { "en", "inglês" }, { "es", "espanhol" }, { "fr", "francês" }, { "de", "alemão" }, { "it", "italiano" },
            { "nl", "holandês" }, { "ru", "russo" }, { "uk", "ucraniano" }, { "pl", "polonês" }, { "tr", "turco" },
            { "ja", "japonês" }, { "zh", "chinês" }, { "ko", "coreano" }, { "ar", "árabe" }, { "he", "hebraico" },
            { "hi", "híndi" }, { "sv", "sueco" }, { "da", "dinamarquês" }, { "no", "norueguês" }, { "nb", "norueguês" },
            { "fi", "finlandês" }, { "cs", "tcheco" }, { "el", "grego" }, { "hu", "húngaro" }, { "ro", "romeno" },
            { "id", "indonésio" }, { "vi", "vietnamita" }, { "th", "tailandês" }, { "ca", "catalão" }, { "la", "latim" },
        };

        static string LangName(string code)
        {
            if (!L.Pt)
            {
                // Inglês: o nome do idioma que o próprio Windows conhece ("French", "Japanese").
                try { var c = System.Globalization.CultureInfo.GetCultureInfo(LangBase(code)); if (!string.IsNullOrEmpty(c.EnglishName) && !c.EnglishName.StartsWith("Unknown")) return c.EnglishName; }
                catch { }
                return "\"" + code + "\"";
            }
            return LangNames.TryGetValue(LangBase(code), out var n) ? n : "\"" + code + "\"";
        }

        /// <summary>Página em outro idioma (pelo que ela declara)?</summary>
        static bool ForeignPage(BrowserTab t) =>
            t != null && t.PageLang.Length > 0 && t.PageLang != L.TranslateTarget;

        static bool IsTranslatedUrl(string url) =>
            Url.Host(url ?? "").EndsWith(TranslateSuffix, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Endereço da página no tradutor: "pt.wikipedia.org" vira "pt-wikipedia-org.translate.goog" (hífens
        /// originais viram "--"). Null para o que o tradutor não abre (endereços locais, IPs, sem domínio).
        /// </summary>
        static string TranslatedUrl(string url)
        {
            if (!Uri.TryCreate(url ?? "", UriKind.Absolute, out var u)) return null;
            if (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp) return null;
            var host = u.IdnHost.ToLowerInvariant();
            if (u.HostNameType != UriHostNameType.Dns || host.IndexOf('.') < 0 || host.EndsWith(".local")) return null;
            if (host.EndsWith(TranslateSuffix)) return url;
            var enc = host.Replace("-", "--").Replace('.', '-');
            var q = u.Query.Length > 1 ? u.Query + "&" : "?";
            return "https://" + enc + TranslateSuffix + u.AbsolutePath + q +
                   "_x_tr_sl=auto&_x_tr_tl=" + L.TranslateTarget + "&_x_tr_hl=" + (L.Pt ? "pt-BR" : "en") + "&_x_tr_pto=wapp" + u.Fragment;
        }

        /// <summary>Volta do endereço do tradutor para o do site.</summary>
        static string OriginalUrl(string url)
        {
            if (!Uri.TryCreate(url ?? "", UriKind.Absolute, out var u)) return null;
            var host = u.Host;
            if (!host.EndsWith(TranslateSuffix, StringComparison.OrdinalIgnoreCase)) return url;
            var enc = host.Substring(0, host.Length - TranslateSuffix.Length);
            var orig = enc.Replace("--", "\u0001").Replace('-', '.').Replace('\u0001', '-');
            var kept = u.Query.TrimStart('?').Split('&')
                .Where(p => p.Length > 0 && !p.StartsWith("_x_tr_", StringComparison.Ordinal)).ToList();
            return "https://" + orig + u.AbsolutePath + (kept.Count > 0 ? "?" + string.Join("&", kept) : "") + u.Fragment;
        }

        void ToggleTranslate(BrowserTab t)
        {
            var core = t?.View?.CoreWebView2;
            if (core == null || t.Protected) return;
            if (IsTranslatedUrl(t.Url))
            {
                var orig = OriginalUrl(t.Url);
                if (orig == null) return;
                t.TrSkipUrl = orig; // "Sempre traduzir" não traduz de novo o que você pediu para ver no original
                try { core.Navigate(orig); } catch (Exception ex) { Log.Write("Mostrar original: " + ex.Message); }
                return;
            }
            var tr = TranslatedUrl(t.Url);
            if (tr == null) { if (t == _active) ShowNotice(L.T("Esta página não pode ser traduzida (endereço local ou sem domínio)."), 5); return; }
            var lang = t.PageLang;
            try { core.Navigate(tr); } catch (Exception ex) { Log.Write("Traduzir: " + ex.Message); return; }
            if (t != _active) return;
            var name = lang.Length > 0 ? LangName(lang) : "";
            if (lang.Length > 0 && ForeignPage(t) && !_cfg.AutoTranslateLangs.Contains(lang))
                ShowNotice(L.T("Traduzindo pelo Google Tradutor…"), 8, (L.T("Sempre traduzir ") + name, () =>
                {
                    _cfg.AutoTranslateLangs.Add(lang);
                    ScheduleConfigSave();
                    ShowNotice(L.T("Páginas em ") + name + L.T(" vão abrir traduzidas. Para mudar: Configurações > Geral."), 6);
                }));
        }

        void OnPageLang(BrowserTab t, string lang)
        {
            t.PageLang = LangBase(lang);
            if (t == _active) UpdateTranslateIndicator();
            // "Sempre traduzir": páginas que declaram o idioma abrem direto no tradutor.
            if (_cfg.TranslateOffer && ForeignPage(t) && _cfg.AutoTranslateLangs.Contains(t.PageLang) && !t.Protected &&
                !IsTranslatedUrl(t.Url) && t.TrSkipUrl != t.Url)
            {
                var tr = TranslatedUrl(t.Url);
                if (tr != null) try { t.View.CoreWebView2.Navigate(tr); } catch { }
            }
        }

        void UpdateTranslateIndicator()
        {
            if (_address == null) return;
            var t = _active;
            bool on = t != null && IsTranslatedUrl(t.Url);
            bool show = t != null && !t.Protected && Url.IsWeb(t.Url ?? "") && (on || (_cfg.TranslateOffer && ForeignPage(t)));
            if (_address.Translate.Visible != show) { _address.Translate.Visible = show; _address.PerformLayout(); }
            if (!show) return;
            _address.Translate.GlyphColor = on ? _theme.Accent : (Color?)null;
            _address.Translate.SetTip(on ? L.T("Mostrar o original") : L.T("Traduzir para o português pelo Google Tradutor (") + LangName(t.PageLang) + ")");
            _address.Translate.Invalidate();
        }
    }
}
