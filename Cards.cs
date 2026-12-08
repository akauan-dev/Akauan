// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Pluma
{
    sealed class SavedCard
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Number { get; set; } = "";   // só dígitos
        public string Holder { get; set; } = "";   // nome como está no cartão
        public int ExpMonth { get; set; }
        public int ExpYear { get; set; }           // 4 dígitos
        public string Nickname { get; set; } = "";
        public DateTime Added { get; set; } = DateTime.Now;
        public DateTime LastUsed { get; set; }

        public string Last4 => Number.Length >= 4 ? Number.Substring(Number.Length - 4) : Number;
        public string Brand => Cards.BrandOf(Number);
        public bool Expired => ExpYear >= 1 && ExpYear <= 9998 && new DateTime(ExpYear, Math.Max(1, Math.Min(12, ExpMonth)), 1).AddMonths(1) <= DateTime.Today;
        /// <summary>"Nubank (Mastercard •••• 1234)" ou "Mastercard •••• 1234": nunca o número inteiro.</summary>
        public string Label => (Nickname.Length > 0 ? Nickname + " (" : "") + Brand + " •••• " + Last4 + (Nickname.Length > 0 ? ")" : "");
        public string Expiry => ExpMonth.ToString("00") + "/" + ExpYear;
    }

    /// <summary>
    /// Cartões guardados pelo Akauan (o motor não salva cartões: no WebView2 essa função vem desligada e não pode ser
    /// ligada). Ficam num arquivo protegido pela conta do Windows. O código de segurança (CVV) nunca é guardado.
    /// Nada fica na memória além do necessário: cada uso lê o arquivo e solta em seguida.
    /// </summary>
    static class Cards
    {
        static string FilePath => Path.Combine(Paths.Root, "cartoes.bin");
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Pluma · cartões");
        static readonly object Gate = new object();

        /// <summary>Há algum cartão? Só olha se o arquivo existe (não descriptografa nada).</summary>
        public static bool Any => File.Exists(FilePath);

        public static List<SavedCard> Load()
        {
            lock (Gate)
            {
                try
                {
                    if (!File.Exists(FilePath)) return new List<SavedCard>();
                    var plain = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);
                    try { return Json.S.Deserialize<List<SavedCard>>(Encoding.UTF8.GetString(plain)) ?? new List<SavedCard>(); }
                    finally { Array.Clear(plain, 0, plain.Length); }
                }
                catch (Exception ex) { Log.Write("Cartões ilegíveis: " + ex.Message); return new List<SavedCard>(); }
            }
        }

        public static void Save(List<SavedCard> list)
        {
            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(Paths.Root);
                    if (list.Count == 0) { if (File.Exists(FilePath)) File.Delete(FilePath); return; }
                    var plain = Encoding.UTF8.GetBytes(Json.S.Serialize(list));
                    var bytes = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
                    Array.Clear(plain, 0, plain.Length);
                    var tmp = FilePath + ".tmp";
                    File.WriteAllBytes(tmp, bytes);
                    if (File.Exists(FilePath)) File.Delete(FilePath);
                    File.Move(tmp, FilePath);
                }
                catch (Exception ex) { Log.Write("Salvar cartões: " + ex.Message); throw; }
            }
        }

        /// <summary>Acrescenta ou troca (mesmo Id, ou mesmo número).</summary>
        public static void Put(SavedCard c)
        {
            lock (Gate)
            {
                var list = Load();
                list.RemoveAll(x => x.Id == c.Id || x.Number == c.Number);
                list.Add(c);
                Save(list);
            }
        }

        public static void Remove(string id)
        {
            lock (Gate)
            {
                var list = Load();
                list.RemoveAll(x => x.Id == id);
                Save(list);
            }
        }

        public static void Touch(string id)
        {
            lock (Gate)
            {
                var list = Load();
                var c = list.FirstOrDefault(x => x.Id == id);
                if (c == null) return;
                c.LastUsed = DateTime.Now;
                try { Save(list); } catch { }
            }
        }

        public static bool Contains(string number)
        {
            var n = Digits(number);
            return n.Length > 0 && Load().Any(c => c.Number == n);
        }

        // ------------------------------------------------------------------ Número

        public static string Digits(string s) => new string((s ?? "").Where(ch => ch >= '0' && ch <= '9').ToArray());

        /// <summary>Confere o dígito verificador (Luhn): descarta número digitado errado e campos que não são cartão.</summary>
        public static bool Valid(string number)
        {
            var n = Digits(number);
            if (n.Length < 13 || n.Length > 19) return false;
            int sum = 0;
            bool dbl = false;
            for (int i = n.Length - 1; i >= 0; i--)
            {
                int d = n[i] - '0';
                if (dbl) { d *= 2; if (d > 9) d -= 9; }
                sum += d;
                dbl = !dbl;
            }
            return sum % 10 == 0;
        }

        static bool StartsIn(string n, int len, int from, int to)
        {
            if (n.Length < len) return false;
            int p = int.Parse(n.Substring(0, len));
            return p >= from && p <= to;
        }

        public static string BrandOf(string number)
        {
            var n = Digits(number);
            if (n.Length < 4) return L.T("Cartão");
            // Elo e Hipercard antes dos outros: alguns começam igual a Visa/Mastercard/Discover.
            string[] elo = { "401178", "401179", "431274", "438935", "451416", "457393", "457631", "457632", "504175", "627780", "636297", "636368" };
            if (n.Length >= 6 && (elo.Contains(n.Substring(0, 6)) || StartsIn(n, 6, 506699, 506778) || StartsIn(n, 6, 509000, 509999) ||
                StartsIn(n, 6, 650031, 650033) || StartsIn(n, 6, 650035, 650051) || StartsIn(n, 6, 650405, 650439) ||
                StartsIn(n, 6, 650485, 650538) || StartsIn(n, 6, 650541, 650598) || StartsIn(n, 6, 650700, 650718) ||
                StartsIn(n, 6, 650720, 650727) || StartsIn(n, 6, 650901, 650978) || StartsIn(n, 6, 651652, 651679) ||
                StartsIn(n, 6, 655000, 655058))) return "Elo";
            if (n.StartsWith("606282") || n.StartsWith("3841")) return "Hipercard";
            if (StartsIn(n, 2, 34, 34) || StartsIn(n, 2, 37, 37)) return "Amex";
            if (StartsIn(n, 2, 51, 55) || StartsIn(n, 4, 2221, 2720)) return "Mastercard";
            if (n[0] == '4') return "Visa";
            if (StartsIn(n, 2, 36, 36) || StartsIn(n, 3, 300, 305) || StartsIn(n, 2, 38, 39)) return "Diners";
            if (n.StartsWith("6011") || n.StartsWith("65") || StartsIn(n, 3, 644, 649)) return "Discover";
            if (StartsIn(n, 4, 3528, 3589)) return "JCB";
            return L.T("Cartão");
        }
    }
}
