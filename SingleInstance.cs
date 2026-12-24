// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Pluma
{
    /// <summary>
    /// Um Akauan só por usuário. Abrir de novo (ícone, link de outro programa) chama o que já está rodando, em
    /// vez de abrir uma segunda cópia que disputaria a sessão. É também o que permite a inicialização rápida:
    /// o Akauan fica pronto, escondido, desde o login, e o clique no ícone só mostra a janela.
    /// </summary>
    static class SingleInstance
    {
        public const string BackgroundArg = "--segundo-plano";

        static Mutex _mutex;

        /// <summary>Nome único por usuário (a pasta de dados de cada usuário é diferente).</summary>
        static string _id;
        static string Id
        {
            get
            {
                if (_id != null) return _id; // calculado uma vez (antes: a cada uso, já nos primeiros milissegundos)
                var h = Digest(Encoding.UTF8.GetBytes(Paths.Root.ToLowerInvariant()));
                return _id = "Pluma-" + BitConverter.ToString(h, 0, 8).Replace("-", "");
            }
        }

        [DllImport("bcrypt.dll")]
        static extern int BCryptHash(IntPtr algorithm, IntPtr secret, int secretSize, byte[] input, int inputSize, byte[] output, int outputSize);

        /// <summary>
        /// SHA-256 pedido direto ao Windows (10 em diante). SHA256.Create(), antes de escolher a classe, lê o arquivo de
        /// configuração do .NET do disco, e isto roda antes de tudo na abertura. O resultado é o mesmo.
        /// </summary>
        public static byte[] Digest(byte[] data)
        {
            var h = new byte[32];
            try { if (BCryptHash((IntPtr)0x41 /* BCRYPT_SHA256_ALG_HANDLE */, IntPtr.Zero, 0, data, data.Length, h, h.Length) == 0) return h; }
            catch (EntryPointNotFoundException) { }
            catch (DllNotFoundException) { }
            return SlowDigest(data);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static byte[] SlowDigest(byte[] data) { using (var sha = SHA256.Create()) return sha.ComputeHash(data); }

        /// <summary>True se esta é a primeira cópia (e passa a ser a dona do Akauan).</summary>
        public static bool Claim()
        {
            try
            {
                _mutex = new Mutex(true, "Local\\" + Id, out bool first);
                if (!first) { _mutex.Dispose(); _mutex = null; }
                return first;
            }
            catch { return true; } // sem como saber: segue como antes (abre normalmente)
        }

        /// <summary>Deixa de ser a dona (antes de reabrir o Akauan, para a cópia nova assumir).</summary>
        public static void Release()
        {
            try { _mutex?.ReleaseMutex(); } catch { }
            try { _mutex?.Dispose(); } catch { }
            _mutex = null;
        }

        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);

        // ------------------------------------------------------------------ Outra cópia assumindo

        /// <summary>Primeira linha do pedido: "se você só está esperando escondido, saia; eu assumo".</summary>
        public const string TakeOverLine = "\u0001pluma:assumir";

        static string OwnerFile => Path.Combine(Paths.Root, "instancia.txt");

        /// <summary>A dona anota quem ela é (processo e arquivo), para outra cópia saber se é a mesma instalação.</summary>
        public static void RecordOwner()
        {
            try
            {
                Directory.CreateDirectory(Paths.Root);
                using (var me = Process.GetCurrentProcess())
                    File.WriteAllText(OwnerFile, me.Id + "\n" + Application.ExecutablePath + "\n", new UTF8Encoding(false));
            }
            catch { }
        }

        const int PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

        static string ImagePath(int pid)
        {
            var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
            }
            finally { CloseHandle(h); }
        }

        static bool SamePath(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
            catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        }

        /// <summary>
        /// O Akauan que está rodando é outra instalação (outra pasta, versão nova da loja) e só espera escondido (sem
        /// janela na tela)? Pede para ele sair, espera, e esta cópia vira a dona. Antes, abrir a versão nova mostrava
        /// a antiga, que esperava escondida desde o login ou desde o último fechamento.
        /// </summary>
        public static bool TakeOverHidden()
        {
            try
            {
                if (!File.Exists(OwnerFile)) return false;
                var lines = File.ReadAllLines(OwnerFile);
                if (lines.Length < 2 || !int.TryParse(lines[0].Trim(), out int pid) || pid <= 0) return false;
                var otherExe = lines[1].Trim();
                if (otherExe.Length == 0 || SamePath(otherExe, Application.ExecutablePath)) return false; // mesma cópia: só chama
                var running = ImagePath(pid);
                if (running == null || !SamePath(running, otherExe)) return false; // anotação velha (o número é de outro programa)
                using (var p = Process.GetProcessById(pid))
                {
                    if (p.MainWindowHandle != IntPtr.Zero) return false; // com janela na tela: quem você clicou só a chama
                    if (!Deliver(Encoding.UTF8.GetBytes(TakeOverLine + "\n"))) return false;
                    if (!p.WaitForExit(25000)) return false;
                }
                for (int i = 0; i < 50; i++)
                {
                    if (Claim()) { Log.Write("Assumiu no lugar de " + otherExe); return true; }
                    Thread.Sleep(100);
                }
            }
            catch (Exception ex) { Log.Write("Assumir no lugar do outro Akauan: " + ex.Message); }
            return false;
        }

        /// <summary>
        /// Passa os endereços para o Akauan que já está aberto e pede que ele apareça. É o que toda abertura com a
        /// inicialização rápida faz, e você espera por isto: o processo do aberto vem da anotação que ele mesmo deixou
        /// (instancia.txt), sem percorrer todos os programas do Windows, e o recado vai direto pelo Windows.
        /// </summary>
        public static bool SendToRunning(string[] args)
        {
            try
            {
                // Quem foi clicado pode trazer janelas para a frente; repassa essa permissão ao Akauan aberto.
                int pid = OwnerPid();
                if (pid <= 0 || !AllowSetForegroundWindow(pid)) AllowAnyAkauan();
                var sb = new StringBuilder();
                int n = 0;
                if (args != null) foreach (var a in args) if (!a.StartsWith("-", StringComparison.Ordinal) && n++ < 20) sb.Append(a).Append('\n');
                var data = Encoding.UTF8.GetBytes(sb.Append('\n').ToString());
                return data.Length <= 64 * 1024 && Deliver(data);
            }
            catch (Exception ex)
            {
                Log.Write("Chamar o Akauan aberto: " + ex.Message);
                return false;
            }
        }

        /// <summary>O processo da dona, pela anotação dela. 0: sem anotação, ou o número já é de outro programa.</summary>
        static int OwnerPid()
        {
            if (!File.Exists(OwnerFile)) return 0;
            var t = File.ReadAllText(OwnerFile);
            int e = t.IndexOf('\n'), f = e < 0 ? -1 : t.IndexOf('\n', e + 1);
            if (f < 0 || !int.TryParse(t.Substring(0, e).Trim(), out int pid) || pid <= 0) return 0;
            var running = ImagePath(pid);
            return running != null && string.Equals(running, t.Substring(e + 1, f - e - 1).Trim(), StringComparison.OrdinalIgnoreCase) ? pid : 0;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void AllowAnyAkauan()
        {
            using (var mine = Process.GetCurrentProcess())
                // O aberto pode ser uma versão de quando o executável ainda era Pluma.exe.
                foreach (var name in new[] { mine.ProcessName, "Pluma" }.Distinct())
                    foreach (var p in Process.GetProcessesByName(name))
                        using (p) if (p.Id != mine.Id) try { AllowSetForegroundWindow(p.Id); } catch { }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFileW(string name, int access, int share, IntPtr security, int creation, int flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool WriteFile(IntPtr file, byte[] data, int size, out int written, IntPtr overlapped);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool WaitNamedPipeW(string name, int timeoutMs);

        static bool Deliver(byte[] data)
        {
            const int GenericWrite = 0x40000000, OpenExisting = 3, PipeBusy = 231, FileNotFound = 2;
            // Quem recebe não pode agir em nome desta cópia (SECURITY_SQOS_PRESENT, anônimo).
            const int Anonymous = 0x00100000;
            var name = @"\\.\pipe\" + Id;
            for (int waited = 0; ; )
            {
                var h = CreateFileW(name, GenericWrite, 0, IntPtr.Zero, OpenExisting, Anonymous, IntPtr.Zero);
                if (h != (IntPtr)(-1))
                    try { return WriteFile(h, data, data.Length, out int n, IntPtr.Zero) && n == data.Length; }
                    finally { CloseHandle(h); }
                int err = Marshal.GetLastWin32Error();
                if (waited >= 3000 || (err != PipeBusy && err != FileNotFound)) { Log.Write("Chamar o Akauan aberto: o canal não respondeu (" + err + ")"); return false; }
                // Atendendo outro pedido, ou ainda abrindo (o canal nasce com a janela): espera um pouco e tenta de novo.
                if (err == PipeBusy) WaitNamedPipeW(name, 200); else Thread.Sleep(50);
                waited += err == PipeBusy ? 200 : 50;
            }
        }

        /// <summary>Espera pedidos de outras cópias (em segundo plano, parado até alguém abrir o Akauan de novo).</summary>
        static PipeSecurity OwnerOnly()
        {
            var ps = new PipeSecurity();
            var me = System.Security.Principal.WindowsIdentity.GetCurrent().User;
            ps.AddAccessRule(new PipeAccessRule(me, PipeAccessRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
            ps.SetOwner(me);
            return ps;
        }

        public static void Listen(Action<string[]> onRequest)
        {
            var t = new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        // Só o usuário do Windows que abriu o Akauan conecta (computador com mais de uma conta: outra
                        // pessoa não manda endereços para o seu Akauan nem ocupa o canal).
                        using (var s = new NamedPipeServerStream(Id, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.None, 0, 0, OwnerOnly()))
                        {
                            s.WaitForConnection();
                            var buf = new MemoryStream();
                            var b = new byte[4096];
                            int n;
                            while (buf.Length <= 64 * 1024 && (n = s.Read(b, 0, b.Length)) > 0) buf.Write(b, 0, n);
                            var lines = Encoding.UTF8.GetString(buf.ToArray()).Split('\n')
                                .Select(x => x.Trim()).Where(x => x.Length > 0 && x.Length < 4096).Take(20).ToArray();
                            onRequest(lines);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Write("Pedido de outra cópia do Akauan: " + ex.Message);
                        Thread.Sleep(1000);
                    }
                }
            }) { IsBackground = true, Name = "Akauan: outra cópia" };
            t.Start();
        }

        // ------------------------------------------------------------------ Abrir com o Windows

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        /// <summary>Liga ou desliga a abertura escondida no login (só para este usuário, sem administrador).</summary>
        public static void SetAutoStart(bool on)
        {
            // Versão da Loja: a chave Run ficaria na cópia particular do pacote, e o Windows nunca a leria. Lá, a
            // abertura com o Windows vem do manifesto e se liga em Configurações > Aplicativos > Inicialização.
            if (Packaged.Yes) return;
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    // Nome interno (Akauan) no valor: assim a entrada gravada por versões antigas é a mesma, só atualizada.
                    if (on) k.SetValue(Channel.DataName, "\"" + Application.ExecutablePath + "\" " + BackgroundArg);
                    else if (k.GetValue(Channel.DataName) != null) k.DeleteValue(Channel.DataName, false);
                }
            }
            catch (Exception ex) { Log.Write("Abrir com o Windows: " + ex.Message); }
        }

        public static bool AutoStartRegistered()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return (k?.GetValue(Channel.DataName) as string ?? "").IndexOf(BackgroundArg, StringComparison.Ordinal) >= 0;
            }
            catch { return false; }
        }
    }
}
