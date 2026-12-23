// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Pluma
{
    /// <summary>O que um código Pix (copia e cola, o mesmo conteúdo do QR) diz sobre o pagamento.</summary>
    sealed class PixInfo
    {
        public bool CrcOk;
        public string Name = "", City = "", Key = "", Url = "", TxId = "", Country = "", Currency = "";
        public decimal Amount;               // 0: quem paga digita o valor
        public string KeyKind = "";          // cpf, cnpj, telefone, email, aleatoria, "" (cobrança por endereço)
        public bool Dynamic => Url.Length > 0;
    }

    /// <summary>O que a linha digitável de um boleto diz.</summary>
    sealed class BoletoInfo
    {
        public bool Valid;                   // os dígitos verificadores conferem
        public bool Utility;                 // conta de consumo ou tributo (48 dígitos, começa com 8)
        public string Bank = "", BankCode = "", Segment = "";
        public decimal Amount;               // 0: sem valor na linha
        public DateTime? Due;
    }

    /// <summary>
    /// Conferir antes de pagar. Quando uma página mostra (ou você copia) um Pix copia e cola ou a linha digitável de
    /// um boleto, o Akauan lê o que está escrito ali dentro e mostra: quem o código diz que recebe, a cidade, o valor,
    /// o tipo da chave, o banco e o vencimento. Tudo é calculado neste computador; nada é enviado a lugar nenhum.
    /// Limite honesto: o nome dentro do código Pix é escrito por quem gerou o código. Quem confirma o nome de verdade
    /// é o aplicativo do banco, na hora de pagar. O que o código não consegue esconder é o tipo da chave (CPF, telefone
    /// e e-mail são de pessoa; loja de verdade costuma usar CNPJ ou cobrança gerada pelo banco) e se foi adulterado.
    /// </summary>
    static class PayCheck
    {
        static readonly CultureInfo Pt = new CultureInfo("pt-BR");

        // ------------------------------------------------------------------ Pix

        /// <summary>Lê os campos do código (formato "número do campo, tamanho, valor", um atrás do outro).</summary>
        static Dictionary<string, string> Fields(string s)
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            int i = 0;
            while (i + 4 <= s.Length)
            {
                var id = s.Substring(i, 2);
                if (!int.TryParse(s.Substring(i + 2, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int len)) return null;
                i += 4;
                if (len < 0 || i + len > s.Length) return null;
                d[id] = s.Substring(i, len);
                i += len;
            }
            return i == s.Length ? d : null;
        }

        public static string Crc16(string s)
        {
            int crc = 0xFFFF;
            foreach (var b in Encoding.UTF8.GetBytes(s))
            {
                crc ^= b << 8;
                for (int k = 0; k < 8; k++) crc = (crc & 0x8000) != 0 ? ((crc << 1) ^ 0x1021) & 0xFFFF : (crc << 1) & 0xFFFF;
            }
            return crc.ToString("X4");
        }

        /// <summary>null: não é um código Pix.</summary>
        public static PixInfo ParsePix(string code)
        {
            code = (code ?? "").Trim();
            if (code.Length < 50 || code.Length > 1000 || !code.StartsWith("000201", StringComparison.Ordinal)) return null;
            var f = Fields(code);
            if (f == null || !f.TryGetValue("63", out var crc)) return null;
            // A conta bancária do recebedor fica num dos campos 26 a 51; o do Pix se identifica por "br.gov.bcb.pix".
            Dictionary<string, string> acc = null;
            for (int id = 26; id <= 51 && acc == null; id++)
            {
                if (!f.TryGetValue(id.ToString("00"), out var v)) continue;
                var sub = Fields(v);
                if (sub != null && sub.TryGetValue("00", out var gui) && gui.Equals("br.gov.bcb.pix", StringComparison.OrdinalIgnoreCase)) acc = sub;
            }
            if (acc == null) return null;
            var p = new PixInfo();
            p.CrcOk = code.EndsWith("6304" + crc, StringComparison.Ordinal) &&
                      Crc16(code.Substring(0, code.Length - 4)).Equals(crc, StringComparison.OrdinalIgnoreCase);
            string G(Dictionary<string, string> d, string k) => d.TryGetValue(k, out var v) ? v.Trim() : "";
            p.Key = G(acc, "01");
            p.Url = G(acc, "25");
            p.Name = G(f, "59");
            p.City = G(f, "60");
            p.Country = G(f, "58");
            p.Currency = G(f, "53");
            decimal.TryParse(G(f, "54"), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out p.Amount);
            if (f.TryGetValue("62", out var add)) { var sub = Fields(add); if (sub != null) p.TxId = G(sub, "05"); }
            p.KeyKind = KindOfKey(p.Key);
            return p;
        }

        static string KindOfKey(string k)
        {
            if (k.Length == 0) return "";
            if (k.IndexOf('@') > 0) return "email";
            if (k[0] == '+' && k.Skip(1).All(char.IsDigit)) return "telefone";
            if (k.Length == 11 && k.All(char.IsDigit)) return "cpf";
            if (k.Length == 14 && k.All(char.IsDigit)) return "cnpj";
            if (k.Length == 36 && k.Count(c => c == '-') == 4) return "aleatoria";
            return "outra";
        }

        /// <summary>A chave como aparece para você: CPF, telefone e e-mail com parte escondida.</summary>
        public static string KeyText(PixInfo p)
        {
            var k = p.Key;
            switch (p.KeyKind)
            {
                case "cpf": return "CPF ***." + k.Substring(3, 3) + "." + k.Substring(6, 3) + "-**";
                case "cnpj": return "CNPJ " + k.Substring(0, 2) + "." + k.Substring(2, 3) + "." + k.Substring(5, 3) + "/" + k.Substring(8, 4) + "-" + k.Substring(12, 2);
                case "telefone": return L.T("telefone ") + (k.Length > 7 ? k.Substring(0, 5) + " ****-" + k.Substring(k.Length - 4) : k);
                case "email":
                {
                    int at = k.IndexOf('@');
                    return L.T("e-mail ") + k.Substring(0, Math.Min(2, at)) + "***" + k.Substring(at);
                }
                case "aleatoria": return L.T("chave aleatória");
                case "": return p.Dynamic ? L.T("cobrança gerada por ") + HostOf(p.Url) : L.T("sem chave");
                default: return L.T("chave em formato desconhecido");
            }
        }

        static string HostOf(string url)
        {
            int sch = url.IndexOf("://", StringComparison.Ordinal);
            if (sch >= 0) url = url.Substring(sch + 3);
            int slash = url.IndexOf('/');
            return (slash > 0 ? url.Substring(0, slash) : url).ToLowerInvariant();
        }

        /// <summary>Os sinais de alerta do código (vazio: nenhum).</summary>
        public static List<string> PixWarnings(PixInfo p)
        {
            var w = new List<string>();
            if (!p.CrcOk) w.Add(L.T("O código não confere com o próprio verificador: foi alterado ou copiado pela metade. Não pague com ele."));
            if (p.KeyKind == "cpf") w.Add(L.T("A chave é um CPF: quem recebe é uma pessoa, não uma empresa. Loja de verdade costuma receber por CNPJ ou por cobrança gerada pelo banco."));
            else if (p.KeyKind == "telefone" || p.KeyKind == "email") w.Add(L.T("A chave é um ") + (p.KeyKind == "telefone" ? L.T("telefone") : L.T("e-mail")) + L.T(", comum em conta pessoal. Numa compra em loja, desconfie."));
            if (p.Currency.Length > 0 && p.Currency != "986") w.Add(L.T("A moeda do código não é o real (código ") + p.Currency + L.T("): o valor mostrado em R$ pode não ser o cobrado."));
            if (p.Country.Length > 0 && p.Country != "BR") w.Add(L.T("O país do recebedor no código não é o Brasil (") + p.Country + ").");
            return w;
        }

        public static string Money(decimal v) => v.ToString("C", Pt);

        public static string PixShort(PixInfo p, bool warn)
        {
            return (warn ? L.T("⚠ Atenção neste Pix: ") : "Pix: ") + (p.Amount > 0 ? Money(p.Amount) : L.T("valor a digitar")) +
                   (p.Name.Length > 0 ? L.T(" para \"") + p.Name + "\"" : "") + " · " + KeyText(p) +
                   (warn ? "." : L.T(". Confira o nome no app do banco antes de confirmar."));
        }

        public static string PixDetails(PixInfo p, string site)
        {
            var sb = new StringBuilder();
            var w = PixWarnings(p);
            if (w.Count > 0) { sb.AppendLine(L.T("ATENÇÃO")); foreach (var x in w) sb.AppendLine("• " + x); sb.AppendLine(); }
            sb.AppendLine(L.T("O que está escrito no código Pix") + (site.Length > 0 ? L.T(" mostrado por ") + site : "") + ":");
            sb.AppendLine();
            sb.AppendLine(L.T("Valor: ") + (p.Amount > 0 ? Money(p.Amount) : L.T("não definido (quem paga digita)")));
            sb.AppendLine(L.T("Recebedor informado: ") + (p.Name.Length > 0 ? p.Name : L.T("(em branco)")) + (p.City.Length > 0 ? " · " + p.City : ""));
            sb.AppendLine(L.T("Chave: ") + KeyText(p));
            if (p.Dynamic && p.KeyKind.Length > 0) sb.AppendLine(L.T("Cobrança gerada por: ") + HostOf(p.Url));
            if (p.TxId.Length > 0 && p.TxId != "***") sb.AppendLine(L.T("Identificador: ") + p.TxId);
            sb.AppendLine(L.T("Verificador do código: ") + (p.CrcOk ? L.T("confere") : L.T("NÃO confere")));
            sb.AppendLine();
            sb.AppendLine(L.T("O nome dentro do código é escrito por quem o gerou. Quem mostra o nome de verdade é o aplicativo do seu banco, ") +
                          L.T("na tela de confirmar: se for diferente do que você espera, não confirme."));
            return sb.ToString();
        }

        // ------------------------------------------------------------------ Boleto

        static readonly Dictionary<string, string> Banks = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "001", "Banco do Brasil" }, { "033", "Santander" }, { "104", "Caixa Econômica Federal" }, { "237", "Bradesco" },
            { "341", "Itaú" }, { "077", "Banco Inter" }, { "260", "Nubank" }, { "336", "C6 Bank" }, { "212", "Banco Original" },
            { "422", "Banco Safra" }, { "748", "Sicredi" }, { "756", "Sicoob" }, { "041", "Banrisul" }, { "070", "BRB" },
            { "208", "BTG Pactual" }, { "290", "PagBank (PagSeguro)" }, { "323", "Mercado Pago" }, { "380", "PicPay" },
            { "403", "Cora" }, { "197", "Stone" }, { "461", "Asaas" }, { "364", "Efí (Gerencianet)" }, { "655", "Banco Votorantim (BV)" },
            { "745", "Citibank" }, { "389", "Banco Mercantil" }, { "085", "Ailos" }, { "136", "Unicred" }, { "218", "Banco BS2" },
            { "004", "Banco do Nordeste" }, { "003", "Banco da Amazônia" }, { "021", "Banestes" }, { "047", "Banese" },
            { "246", "Banco ABC Brasil" }, { "318", "Banco BMG" }, { "623", "Banco Pan" }, { "707", "Daycoval" }, { "274", "BMP" },
        };

        internal static int Mod10(string digits)
        {
            int sum = 0, w = 2;
            for (int i = digits.Length - 1; i >= 0; i--)
            {
                int v = (digits[i] - '0') * w;
                sum += v > 9 ? v - 9 : v;
                w = w == 2 ? 1 : 2;
            }
            return (10 - sum % 10) % 10;
        }

        internal static int Mod11Rest(string digits)
        {
            int sum = 0, w = 2;
            for (int i = digits.Length - 1; i >= 0; i--)
            {
                sum += (digits[i] - '0') * w;
                w = w == 9 ? 2 : w + 1;
            }
            return sum % 11;
        }

        /// <summary>null: não tem o tamanho de uma linha digitável (47 ou 48 dígitos).</summary>
        public static BoletoInfo ParseBoleto(string text, DateTime today)
        {
            var d = new string((text ?? "").Where(char.IsDigit).ToArray());
            if (d.Length == 48 && d[0] == '8') return ParseUtility(d);
            if (d.Length != 47) return null;
            var b = new BoletoInfo { BankCode = d.Substring(0, 3) };
            b.Bank = Banks.TryGetValue(b.BankCode, out var name) ? name : L.T("banco ") + b.BankCode;
            string f1 = d.Substring(0, 9), f2 = d.Substring(10, 10), f3 = d.Substring(21, 10);
            bool fields = Mod10(f1) == d[9] - '0' && Mod10(f2) == d[20] - '0' && Mod10(f3) == d[31] - '0';
            // O código de barras por trás da linha: banco, moeda, verificador geral, vencimento, valor e o campo do banco.
            string rest = d.Substring(33, 14);
            string bar = d.Substring(0, 4) + rest + d.Substring(4, 5) + f2 + f3;
            int r = 11 - Mod11Rest(bar);
            int dv = r == 0 || r == 10 || r == 11 ? 1 : r;
            b.Valid = fields && dv == d[32] - '0' && d[3] == '9';
            int factor = int.Parse(rest.Substring(0, 4), CultureInfo.InvariantCulture);
            b.Amount = long.Parse(rest.Substring(4), CultureInfo.InvariantCulture) / 100m;
            if (factor >= 1000)
            {
                // O contador de dias do vencimento deu a volta em 22/02/2025 (recomeçou do 1000): vale a data mais próxima de hoje.
                var d1 = new DateTime(1997, 10, 7).AddDays(factor);
                var d2 = new DateTime(2025, 2, 22).AddDays(factor - 1000);
                b.Due = Math.Abs((d2 - today).TotalDays) < Math.Abs((d1 - today).TotalDays) ? d2 : d1;
            }
            return b;
        }

        static BoletoInfo ParseUtility(string d)
        {
            var b = new BoletoInfo { Utility = true };
            char kind = d[2];
            if (kind < '6' || kind > '9') return null;
            bool ok = true;
            var bar = new StringBuilder(44);
            for (int i = 0; i < 4; i++)
            {
                string block = d.Substring(i * 12, 11);
                int dv = d[i * 12 + 11] - '0', calc;
                if (kind == '6' || kind == '7') calc = Mod10(block);
                else { int r = Mod11Rest(block); calc = r == 0 || r == 1 ? 0 : r == 10 ? 1 : 11 - r; }
                if (calc != dv) ok = false;
                bar.Append(block);
            }
            // Dígito verificador geral (4ª posição do código de barras), sobre os outros 43 dígitos.
            var full = bar.ToString();
            var rest43 = full.Remove(3, 1);
            int gdv;
            if (kind == '6' || kind == '7') gdv = Mod10(rest43);
            else { int r = Mod11Rest(rest43); gdv = r <= 1 ? 0 : 11 - r; }
            if (gdv != full[3] - '0') ok = false;
            b.Valid = ok;
            switch (d[1])
            {
                case '1': b.Segment = L.T("prefeitura"); break;
                case '2': b.Segment = L.T("água e saneamento"); break;
                case '3': b.Segment = L.T("energia elétrica ou gás"); break;
                case '4': b.Segment = L.T("telefone e internet"); break;
                case '5': b.Segment = L.T("órgão do governo"); break;
                case '7': b.Segment = L.T("multa de trânsito"); break;
                default: b.Segment = L.T("conta ou carnê"); break;
            }
            if (kind == '6' || kind == '8') b.Amount = long.Parse(bar.ToString(4, 11), CultureInfo.InvariantCulture) / 100m;
            return b;
        }

        public static string BoletoShort(BoletoInfo b)
        {
            if (!b.Valid) return L.T("⚠ Atenção: a linha digitável deste boleto não confere com os próprios verificadores. Pode ter sido alterada: não pague.");
            return (b.Utility ? L.T("Conta (") + b.Segment + ")" : L.T("Boleto do ") + b.Bank) + ": " +
                   (b.Amount > 0 ? Money(b.Amount) : L.T("valor não definido na linha")) +
                   (b.Due.HasValue ? L.T(" · vence em ") + b.Due.Value.ToString("d", L.Culture) : "") +
                   L.T(". Confira se o banco e o valor são os que você espera.");
        }

        public static string BoletoDetails(BoletoInfo b, string site)
        {
            var sb = new StringBuilder();
            if (!b.Valid)
            {
                sb.AppendLine(L.T("ATENÇÃO"));
                sb.AppendLine(L.T("• Os dígitos verificadores da linha digitável não conferem. Ela foi alterada ou copiada errado. Não pague com ela: ") +
                              L.T("peça uma segunda via pelo site ou aplicativo oficial de quem cobra."));
                sb.AppendLine();
            }
            sb.AppendLine(L.T("O que está escrito na linha digitável") + (site.Length > 0 ? L.T(" mostrada por ") + site : "") + ":");
            sb.AppendLine();
            if (b.Utility) sb.AppendLine(L.T("Tipo: conta de consumo ou tributo (") + b.Segment + ")");
            else sb.AppendLine(L.T("Banco que emitiu: ") + b.Bank + L.T(" (código ") + b.BankCode + ")");
            sb.AppendLine(L.T("Valor: ") + (b.Amount > 0 ? Money(b.Amount) : L.T("não definido na linha")));
            if (b.Due.HasValue) sb.AppendLine(L.T("Vencimento: ") + b.Due.Value.ToString("d", L.Culture));
            sb.AppendLine(L.T("Dígitos verificadores: ") + (b.Valid ? L.T("conferem") : L.T("NÃO conferem")));
            sb.AppendLine();
            sb.AppendLine(L.T("A linha digitável não traz o nome de quem recebe. Golpe comum: boleto com o banco ou o valor trocados. Se o banco ") +
                          L.T("acima não é o que a empresa costuma usar, ou o valor é diferente, não pague. O nome do beneficiário aparece no ") +
                          L.T("aplicativo do seu banco antes de confirmar: confira."));
            return sb.ToString();
        }
    }

    partial class MainForm
    {
        /// <summary>A página mostrou (ou você copiou) um Pix copia e cola ou uma linha digitável (agent.js, seção 0d).</summary>
        void OnPayMessage(BrowserTab tab, Dictionary<string, object> m)
        {
            var site = ShownHost(tab); // o da tela, não o que ela acabou de pedir
            if (!_cfg.PaymentCheck || _cfg.IsProtected(site)) return;
            string S(string k) => m.TryGetValue(k, out var v) && v is string x ? x : "";
            string kind = S("kind"), code = S("code");
            bool fromPage = S("how") == "page";
            if (code.Length < 44 || code.Length > 1000 || kind.Length == 0 || tab != _active) return;
            // Um aviso por código em cada aba (a página e o botão de copiar mandam o mesmo).
            var id = kind[0] + PayCheck.Crc16(code);
            if (tab.PaySeen.Contains(id)) return;
            string text, details;
            if (kind == "pix")
            {
                var p = PayCheck.ParsePix(code);
                if (p == null) return;
                bool warn = PayCheck.PixWarnings(p).Count > 0;
                if (!p.CrcOk && fromPage) return; // texto solto na página que só parecia um código
                text = PayCheck.PixShort(p, warn);
                details = PayCheck.PixDetails(p, site);
            }
            else
            {
                var b = PayCheck.ParseBoleto(code, DateTime.Today);
                if (b == null) return;
                // Número comprido qualquer (sem a forma de linha digitável) ou achado no texto da página: só vale se conferir.
                if (!b.Valid && (kind != "boleto" || fromPage)) return;
                text = PayCheck.BoletoShort(b);
                details = PayCheck.BoletoDetails(b, site);
            }
            // Marca como visto só o que virou aviso: um código adulterado ignorado no texto da página ainda avisa
            // quando você o copia.
            if (tab.PaySeen.Count > 40) tab.PaySeen.Clear();
            tab.PaySeen.Add(id);
            ShowNotice(text, 40,
                (L.T("Ver detalhes"), () => MessageBox.Show(this, details, L.T("Conferir antes de pagar"), MessageBoxButtons.OK, MessageBoxIcon.Information)),
                (L.T("Entendi"), null));
        }
    }
}
