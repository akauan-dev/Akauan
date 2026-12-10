// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace Pluma
{
    /// <summary>
    /// Bloqueio de rede dentro do próprio motor (ideia dos bloqueadores do Safari). O Akauan escreve as
    /// regras das listas num formato que o motor entende (uma extensão invisível, só com regras) e o motor
    /// bloqueia sozinho, sem consultar o Akauan.exe a cada pedido. Antes de confiar nisso, o Akauan testa:
    /// se o motor não bloquear de verdade, continua o bloqueio antigo, sem você perder nada.
    /// </summary>
    sealed class EngineBlock
    {
        public const string ExtensionName = "Pluma · bloqueio";
        public const string TestHost = "pluma-teste-bloqueio.invalid";
        const int Chunk = 10000; // domínios por regra

        public static string Folder => Path.Combine(Paths.Root, "extensao-bloqueio");
        static string StampFile => Path.Combine(Paths.Root, "extensao-bloqueio.assinatura");
        static string KeyFile => Path.Combine(Paths.Root, "extensao-bloqueio.chave");
        static string TestedFile => Path.Combine(Paths.Root, "extensao-bloqueio.testada");

        /// <summary>Versão do motor em uso (o teste da abertura anterior só vale para a mesma versão).</summary>
        public string RuntimeVersion;

        /// <summary>
        /// Chave curta do que as regras dependem: listas (nome, tamanho e data de cada arquivo, mais a versão
        /// do Akauan), sites protegidos e sem bloqueio, embeds sob demanda e a lista fixa. Igual à da última
        /// vez: as regras são as mesmas, e o Akauan não precisa remontá-las (centenas de ms de CPU) para saber.
        /// </summary>
        /// <summary>Versão do formato das regras do motor (muda quando BuildRules passa a gerar outra coisa).</summary>
        public const int RulesVersion = 2; // 2: regras de endereço das listas e vídeo vazio

        public static string QuickKey(string listSignature, IEnumerable<string> starter, Config cfg)
        {
            if (string.IsNullOrEmpty(listSignature)) return null;
            return Hash("regras " + RulesVersion + "|" + listSignature + "|" + string.Join(",", cfg.ProtectedSites) + "|" + string.Join(",", cfg.BlockingDisabledSites) +
                        "|" + cfg.EmbedsOnDemand + "|" + string.Join(",", starter) + "|" + TestHost);
        }

        /// <summary>Assinatura das regras já escritas para esta chave, ou null se for preciso montar de novo.</summary>
        public static string StampFor(string quickKey)
        {
            if (quickKey == null) return null;
            try
            {
                var lines = File.ReadAllLines(KeyFile);
                if (lines.Length < 2 || lines[0] != quickKey) return null;
                var stamp = lines[1].Trim();
                if (!File.Exists(Path.Combine(Folder, "manifest.json")) || File.ReadAllText(StampFile).Trim() != stamp) return null;
                return stamp;
            }
            catch { return null; }
        }

        public static void RememberKey(string quickKey, string stamp, string netKey = null)
        {
            if (quickKey == null) return;
            try { File.WriteAllText(KeyFile, quickKey + "\n" + stamp + "\n" + (netKey ?? "")); } catch { }
        }

        /// <summary>
        /// As listas mudaram, mas só fora da parte que vai para o motor (netKey: QuickKey com a assinatura da rede)?
        /// Então as regras escritas continuam valendo: nem lê os domínios do disco, nem remonta nada.
        /// </summary>
        public static string StampForNet(string netKey)
        {
            if (string.IsNullOrEmpty(netKey)) return null;
            try
            {
                var lines = File.ReadAllLines(KeyFile);
                if (lines.Length < 3 || lines[2] != netKey) return null;
                var stamp = lines[1].Trim();
                if (!File.Exists(Path.Combine(Folder, "manifest.json")) || File.ReadAllText(StampFile).Trim() != stamp) return null;
                return stamp;
            }
            catch { return null; }
        }

        /// <summary>
        /// O motor passou no teste numa abertura anterior? (Palpite rápido, sem versão: decide só se a lista de
        /// domínios pode ficar no disco na abertura. Se o motor não começar bloqueando, ela é lida na hora.)
        /// </summary>
        public static bool LikelyActive() { try { return File.Exists(TestedFile); } catch { return false; } }

        /// <summary>Estas regras passaram no teste, com esta mesma versão do motor, numa abertura anterior?</summary>
        public static bool WasTested(string stamp, string runtime)
        {
            try { return File.ReadAllText(TestedFile).Trim() == stamp + "|" + runtime; } catch { return false; }
        }

        /// <summary>
        /// Começa já bloqueando pelo motor (sem o filtro duplicado do Akauan na primeira página), porque estas
        /// mesmas regras passaram no teste da última vez. O teste roda de novo em segundo plano, por garantia.
        /// </summary>
        public void Preactivate(string stamp)
        {
            Active = true;
            PreactivatedStamp = stamp;
            Status = L.T("ativo (testado na abertura anterior; conferindo de novo)");
        }

        public string PreactivatedStamp { get; private set; }

        /// <summary>Quantos dias o teste de uma abertura anterior vale sem repetir (com as mesmas regras e o mesmo motor).</summary>
        public const int TrustDays = 7;

        /// <summary>O teste que valeu na abertura anterior ainda é recente?</summary>
        public static bool TestIsRecent()
        {
            try { return File.Exists(TestedFile) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(TestedFile)).TotalDays < TrustDays; }
            catch { return false; }
        }

        /// <summary>Começou ativo, a extensão está lá como esperado e o teste é recente: dispensa repetir.</summary>
        public void ConfirmPreactivated()
        {
            Status = L.T("ativo (testado numa abertura anterior, com estas mesmas regras e esta versão do motor)");
        }

        /// <summary>O motor está bloqueando (autoteste passou). Enquanto false, vale o bloqueio antigo.</summary>
        public bool Active { get; private set; }
        public bool Installed { get; private set; }
        public string Status { get; private set; } = L.T("ainda não testado");

        static readonly string[] AllButPage =
        {
            "sub_frame", "stylesheet", "script", "image", "font", "object", "xmlhttprequest", "ping",
            "csp_report", "media", "websocket", "other",
        };

        // ------------------------------------------------------------------ Regras

        /// <summary>Monta as regras a partir das listas e das suas escolhas (sites protegidos, sem bloqueio).</summary>
        public static string BuildRules(FilterSet set, IEnumerable<string> starter, Config cfg)
        {
            var starterSet = new HashSet<string>(starter, StringComparer.Ordinal);
            // Sites onde nada é bloqueado: liberados pelas listas ($document), protegidos e os que você desligou.
            var allowPages = new SortedSet<string>(set.PageAllowed, StringComparer.Ordinal);
            foreach (var s in cfg.ProtectedSites.Concat(cfg.BlockingDisabledSites))
            {
                var k = Url.SiteKey(Url.AsciiHost((s ?? "").Trim().ToLowerInvariant()));
                // Só ASCII: um nome com acento faria o motor recusar o arquivo de regras inteiro.
                if (k.Length > 0 && Ascii(k)) allowPages.Add(k);
                else if (k.Length > 0) Log.Write("Regras do motor: site fora do formato ignorado (" + k + ")");
            }
            var listBlocked = set.Blocked.Where(d => !starterSet.Contains(d)).OrderBy(d => d, StringComparer.Ordinal).ToList();
            var allowed = set.Allowed.OrderBy(d => d, StringComparer.Ordinal).ToList();

            var sb = new StringBuilder(listBlocked.Count * 24 + 4096);
            int id = 0;
            bool firstRule = true;
            void Rule(int priority, string action, IList<string> domains, string[] types, string extra = null)
            {
                if (domains != null && domains.Count == 0) return;
                sb.Append(firstRule ? "[\n" : ",\n");
                firstRule = false;
                sb.Append("{\"id\":").Append(++id).Append(",\"priority\":").Append(priority).Append(",\"action\":").Append(action)
                  .Append(",\"condition\":{");
                bool sep = false;
                if (domains != null) { sb.Append("\"requestDomains\":"); Arr(sb, domains); sep = true; }
                if (extra != null) { if (sep) sb.Append(','); sb.Append(extra); sep = true; }
                if (sep) sb.Append(',');
                sb.Append("\"resourceTypes\":"); Arr(sb, types);
                sb.Append("}}");
            }
            const string Block = "{\"type\":\"block\"}";
            const string AllowAll = "{\"type\":\"allowAllRequests\"}";
            const string Allow = "{\"type\":\"allow\"}";
            const string Noop = "{\"type\":\"redirect\",\"redirect\":{\"extensionPath\":\"/noop.js\"}}";
            const string Pixel = "{\"type\":\"redirect\",\"redirect\":{\"extensionPath\":\"/pixel.gif\"}}";

            // 100: página liberada → nada nela é bloqueado.
            Rule(100, AllowAll, allowPages.ToList(), new[] { "main_frame", "sub_frame" });
            // 90: domínio do autoteste (não existe; serve só para ver se o motor bloqueia).
            Rule(90, Block, new[] { TestHost }, AllButPage);
            // 50: lista fixa do Akauan (anúncios e rastreadores grandes). Vence as exceções das listas.
            //     Script e imagem recebem resposta vazia (sem erro, que denunciaria o bloqueio).
            var st = starterSet.OrderBy(d => d, StringComparer.Ordinal).ToList();
            Rule(50, Noop, st, new[] { "script" });
            Rule(50, Pixel, st, new[] { "image" });
            Rule(50, Block, st, AllButPage.Where(t => t != "script" && t != "image").ToArray());
            // 20: exceções das listas.
            for (int i = 0; i < allowed.Count; i += Chunk) Rule(20, Allow, allowed.GetRange(i, Math.Min(Chunk, allowed.Count - i)), AllButPage);
            // 10: bloqueios das listas.
            for (int i = 0; i < listBlocked.Count; i += Chunk) Rule(10, Block, listBlocked.GetRange(i, Math.Min(Chunk, listBlocked.Count - i)), AllButPage);
            // 10, 20 e 30: regras de endereço das listas ("||servidor.com/library/*.mp4"), no formato do próprio motor.
            // Exceções (20) vencem bloqueios (10); as marcadas $important (30) vencem as exceções.
            const string Blank = "{\"type\":\"redirect\",\"redirect\":{\"extensionPath\":\"/vazio.mp4\"}}";
            int urlRules = 0, skipped = 0;
            // O motor garante 30 mil regras por extensão: acima disso, ficam de fora as últimas (o filtro do Akauan
            // continua com todas, se o motor for desligado). Exceções primeiro: são as que evitam quebrar sites.
            const int MaxRules = 29000;
            var parsed = set.UrlRules.Select(UrlMatcher.Parse).Where(x => x != null && (x.Types & ReqType.AllRequests) != 0)
                                     .OrderBy(x => x.Exception ? 0 : x.Important ? 1 : 2).ToList();
            int paced = 0;
            foreach (var r in parsed)
            {
                if ((++paced & 63) == 0) Idle.Pace(); // na fila de folga: em ritmo lento
                if (id >= MaxRules) { skipped++; continue; }
                var cond = DnrCondition(r, out var types);
                if (cond == null) continue;
                int pri = r.Exception ? 20 : r.Important ? 30 : 10;
                if (r.Exception) { RawRule(pri, Allow, cond, types); urlRules++; continue; }
                // Vídeo de propaganda: o player recebe um vídeo vazio de 1 s (com erro, alguns ficam esperando).
                var media = r.Mp4 && types.Contains("media");
                var rest = media ? types.Where(t => t != "media").ToArray() : types;
                if (media) { RawRule(pri, Blank, cond, new[] { "media" }); urlRules++; }
                if (rest.Length > 0) { RawRule(pri, Block, cond, rest); urlRules++; }
            }
            void RawRule(int priority, string action, string condition, string[] types)
            {
                sb.Append(firstRule ? "[\n" : ",\n");
                firstRule = false;
                sb.Append("{\"id\":").Append(++id).Append(",\"priority\":").Append(priority).Append(",\"action\":").Append(action)
                  .Append(",\"condition\":{");
                if (condition.Length > 0) sb.Append(condition).Append(',');
                sb.Append("\"resourceTypes\":"); Arr(sb, types);
                sb.Append("}}");
            }
            LastUrlRuleCount = urlRules;
            if (skipped > 0) Log.Write("Bloqueio no motor: " + skipped + " regras de endereço ficaram fora do motor (limite de 29 mil; " +
                                       "as cortadas são as últimas da fila, quase todas endereços de malware da URLhaus)");
            // 10: vídeos e posts embutidos (X/Twitter) só carregam quando você clica, fora do próprio X.
            if (cfg.EmbedsOnDemand)
                Rule(10, Block, FilterEngine.EmbedScriptHosts, new[] { "script" }, "\"excludedInitiatorDomains\":[\"twitter.com\",\"x.com\"]");
            sb.Append(firstRule ? "[]" : "\n]");
            return sb.ToString();
        }

        /// <summary>Quantas regras de endereço foram para o motor na última montagem (diagnóstico).</summary>
        public static int LastUrlRuleCount;

        static readonly (ReqType t, string name)[] DnrTypes =
        {
            (ReqType.Script, "script"), (ReqType.Image, "image"), (ReqType.Stylesheet, "stylesheet"), (ReqType.Xhr, "xmlhttprequest"),
            (ReqType.Subdocument, "sub_frame"), (ReqType.Media, "media"), (ReqType.Font, "font"), (ReqType.Websocket, "websocket"),
            (ReqType.Ping, "ping"), (ReqType.Object, "object"), (ReqType.Other, "other"),
        };

        static bool Ascii(string s) { foreach (var c in s) if (c < 0x20 || c > 0x7e) return false; return true; }

        /// <summary>
        /// A condição da regra no formato do motor (sem os tipos), ou null se ela não cabe nele. Uma regra inválida
        /// faria o motor recusar o arquivo inteiro: na dúvida, a regra fica só no bloqueio do Akauan.
        /// </summary>
        static string DnrCondition(UrlRule r, out string[] types)
        {
            types = DnrTypes.Where(x => (r.Types & x.t) != 0).Select(x => x.name).ToArray();
            if (types.Length == 0) return null;
            var parts = new List<string>();
            if (r.Segs.Length > 0)
            {
                var f = (r.HostAnchor ? "||" : r.StartAnchor ? "|" : "") + string.Join("*", r.Segs) + (r.EndAnchor ? "|" : "");
                if (!Ascii(f) || f.Length > 2000) return null;
                var sb = new StringBuilder("\"urlFilter\":");
                Str(sb, f);
                parts.Add(sb.ToString());
                parts.Add("\"isUrlFilterCaseSensitive\":" + (r.MatchCase ? "true" : "false"));
            }
            if (r.OnDomains != null)
            {
                if (r.OnDomains.Any(d => d.EndsWith(".*", StringComparison.Ordinal) || !Ascii(d))) return null; // "site.*": o motor não entende
                var sb = new StringBuilder("\"initiatorDomains\":");
                Arr(sb, r.OnDomains);
                parts.Add(sb.ToString());
            }
            if (r.NotDomains != null)
            {
                if (r.NotDomains.Any(d => d.EndsWith(".*", StringComparison.Ordinal) || !Ascii(d))) return null;
                var sb = new StringBuilder("\"excludedInitiatorDomains\":");
                Arr(sb, r.NotDomains);
                parts.Add(sb.ToString());
            }
            if (r.Party == 3) parts.Add("\"domainType\":\"thirdParty\"");
            else if (r.Party == 1) parts.Add("\"domainType\":\"firstParty\"");
            if (parts.Count == 0) return null; // valeria para tudo
            return string.Join(",", parts);
        }

        static void Str(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (var c in s)
            {
                if (c == '"' || c == '\\') sb.Append('\\');
                if (c >= ' ') sb.Append(c);
            }
            sb.Append('"');
        }

        static void Arr(StringBuilder sb, IEnumerable<string> items)
        {
            sb.Append('[');
            bool first = true;
            foreach (var s in items)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append('"');
                foreach (var c in s)
                {
                    if (c == '"' || c == '\\') sb.Append('\\');
                    if (c >= ' ') sb.Append(c);
                }
                sb.Append('"');
            }
            sb.Append(']');
        }

        static string Hash(string s)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-", "").Substring(0, 16);
        }

        /// <summary>Escreve a extensão na pasta (se as regras mudaram). Devolve a assinatura das regras.</summary>
        public static string Write(string rules)
        {
            var stamp = Hash(rules);
            var manifestPath = Path.Combine(Folder, "manifest.json");
            if (File.Exists(manifestPath) && File.Exists(StampFile) && File.ReadAllText(StampFile).Trim() == stamp) return stamp;
            Directory.CreateDirectory(Folder);
            // Versão muda junto com as regras (o motor exige números de 0 a 65535).
            int a = Convert.ToInt32(stamp.Substring(0, 4), 16), b = Convert.ToInt32(stamp.Substring(4, 4), 16);
            var manifest =
                "{\n  \"manifest_version\": 3,\n  \"name\": \"" + ExtensionName + "\",\n  \"version\": \"1." + a + "." + b + "\",\n" +
                "  \"description\": \"Regras de bloqueio geradas pelo navegador Pluma.\",\n" +
                "  \"permissions\": [\"declarativeNetRequest\"],\n  \"host_permissions\": [\"<all_urls>\"],\n" +
                "  \"declarative_net_request\": {\"rule_resources\": [{\"id\": \"pluma\", \"enabled\": true, \"path\": \"regras.json\"}]},\n" +
                "  \"web_accessible_resources\": [{\"resources\": [\"noop.js\", \"pixel.gif\", \"vazio.mp4\"], \"matches\": [\"<all_urls>\"]}]\n}\n";
            File.WriteAllText(Path.Combine(Folder, "regras.json"), rules, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(Folder, "noop.js"), "", new UTF8Encoding(false));
            File.WriteAllBytes(Path.Combine(Folder, "vazio.mp4"), Convert.FromBase64String(MainForm.BlankMp4Base64));
            File.WriteAllBytes(Path.Combine(Folder, "pixel.gif"), Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7"));
            File.WriteAllText(manifestPath, manifest, new UTF8Encoding(false));
            File.WriteAllText(StampFile, stamp);
            return stamp;
        }

        // ------------------------------------------------------------------ Instalação no motor

        string _installedStamp;

        /// <summary>A extensão no perfil já tem estas regras?</summary>
        public bool IsCurrent(string stamp) => Installed && _installedStamp == stamp;

        /// <summary>Instala (ou reinstala, se as regras mudaram) a extensão de regras no perfil.</summary>
        /// <returns>true se precisou instalar de novo (a extensão não estava lá com estas regras).</returns>
        public async Task<bool> InstallAsync(CoreWebView2Profile profile, string stamp)
        {
            try
            {
                var list = await profile.GetBrowserExtensionsAsync();
                var mine = list.Where(x => x.Name == ExtensionName).ToList();
                // Já instalada com estas mesmas regras (nesta execução ou numa anterior): nada a fazer.
                if (mine.Count == 1 && mine[0].IsEnabled && (_installedStamp == stamp || (_installedStamp == null && WasInstalled(stamp))))
                {
                    _installedStamp = stamp; Installed = true; return false;
                }
                foreach (var x in mine) { try { await x.RemoveAsync(); } catch { } }
                await profile.AddBrowserExtensionAsync(Folder);
                MarkInstalled(stamp);
                _installedStamp = stamp;
                Installed = true;
                return true;
            }
            catch (Exception ex)
            {
                Installed = false;
                Active = false;
                Status = L.T("não foi possível instalar as regras no motor (") + ex.Message + ")";
                Log.Write("Bloqueio no motor: " + ex.Message);
                return true;
            }
        }

        // Marca fora da pasta da extensão (mexer nos arquivos dela a desinstala).
        static void MarkInstalled(string stamp)
        {
            try { File.WriteAllText(Path.Combine(Paths.Root, "extensao-bloqueio.instalada"), stamp); } catch { }
        }

        public static bool WasInstalled(string stamp)
        {
            try { return File.ReadAllText(Path.Combine(Paths.Root, "extensao-bloqueio.instalada")).Trim() == stamp; } catch { return false; }
        }

        // ------------------------------------------------------------------ Autoteste

        /// <summary>
        /// Pede à página um endereço que só as regras do motor bloqueiam e observa, pelas ferramentas de
        /// desenvolvedor do próprio motor, como o pedido terminou. "Bloqueado pelo cliente" = funciona.
        /// </summary>
        public Task<bool?> SelfTestAsync(CoreWebView2 core) => Installed ? TestAsync(core) : Task.FromResult<bool?>(false);

        /// <summary>As regras que estão instaladas no perfil principal (null: nenhuma).</summary>
        public string InstalledStamp => Installed ? _installedStamp : null;

        /// <summary>O teste em si, em qualquer perfil (Accounts.cs usa nas outras contas e na janela anônima).</summary>
        public static async Task<bool?> TestAsync(CoreWebView2 core)
        {
            string reqId = null;
            var done = new TaskCompletionSource<bool>();
            var sent = core.GetDevToolsProtocolEventReceiver("Network.requestWillBeSent");
            var failed = core.GetDevToolsProtocolEventReceiver("Network.loadingFailed");
            var finished = core.GetDevToolsProtocolEventReceiver("Network.loadingFinished");
            EventHandler<CoreWebView2DevToolsProtocolEventReceivedEventArgs> onSent = (s, e) =>
            {
                var j = e.ParameterObjectAsJson;
                if (reqId != null || j == null || j.IndexOf(TestHost, StringComparison.Ordinal) < 0) return;
                reqId = JsonField(j, "requestId");
            };
            EventHandler<CoreWebView2DevToolsProtocolEventReceivedEventArgs> onFailed = (s, e) =>
            {
                var j = e.ParameterObjectAsJson;
                if (reqId == null || j == null || JsonField(j, "requestId") != reqId) return;
                done.TrySetResult(j.IndexOf("BLOCKED_BY_CLIENT", StringComparison.Ordinal) >= 0);
            };
            EventHandler<CoreWebView2DevToolsProtocolEventReceivedEventArgs> onFinished = (s, e) =>
            {
                var j = e.ParameterObjectAsJson;
                if (reqId != null && j != null && JsonField(j, "requestId") == reqId) done.TrySetResult(false);
            };
            sent.DevToolsProtocolEventReceived += onSent;
            failed.DevToolsProtocolEventReceived += onFailed;
            finished.DevToolsProtocolEventReceived += onFinished;
            try
            {
                await core.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
                await core.ExecuteScriptAsync("fetch('https://" + TestHost + "/teste.js',{mode:'no-cors',cache:'no-store'}).catch(function(){})");
                var first = await Task.WhenAny(done.Task, Task.Delay(4000));
                if (first != done.Task) return null; // inconclusivo (ex.: a página proíbe esse tipo de pedido): tenta em outra
                return done.Task.Result;
            }
            catch (Exception ex) { Log.Write("Autoteste do bloqueio no motor: " + ex.Message); return null; }
            finally
            {
                sent.DevToolsProtocolEventReceived -= onSent;
                failed.DevToolsProtocolEventReceived -= onFailed;
                finished.DevToolsProtocolEventReceived -= onFinished;
                try { await core.CallDevToolsProtocolMethodAsync("Network.disable", "{}"); } catch { }
            }
        }

        public void SetResult(bool ok, string why = null)
        {
            Active = ok;
            PreactivatedStamp = null;
            Status = ok ? L.T("ativo: o motor bloqueia sozinho, sem consultar o Akauan a cada pedido") : (why ?? L.T("o motor não bloqueou no teste; usando o bloqueio do Akauan"));
            try
            {
                if (ok && _installedStamp != null && !string.IsNullOrEmpty(RuntimeVersion)) File.WriteAllText(TestedFile, _installedStamp + "|" + RuntimeVersion);
                else if (!ok) File.Delete(TestedFile);
            }
            catch { }
        }

        public void Deactivate(string why) { Active = false; PreactivatedStamp = null; Status = why; }

        /// <summary>Valor de um campo de texto simples num JSON pequeno (sem montar o objeto inteiro).</summary>
        static string JsonField(string json, string name)
        {
            var key = "\"" + name + "\":\"";
            int i = json.IndexOf(key, StringComparison.Ordinal);
            if (i < 0) return null;
            i += key.Length;
            int j = json.IndexOf('"', i);
            return j > i ? json.Substring(i, j - i) : null;
        }
    }
}
