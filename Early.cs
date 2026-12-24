// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Pluma
{
    /// <summary>
    /// Criar o ambiente do motor. Fica numa classe só dela: o .NET traduz e prepara uma classe inteira no primeiro uso, e
    /// na da janela principal isso custava alguns ms antes de o motor começar a ligar.
    /// </summary>
    static class EngineBoot
    {
        /// <summary>O motor desta abertura aceita extensões?</summary>
        public static bool Extensions;
        /// <summary>Nesta abertura, a acessibilidade ficou ligada porque havia um leitor de tela.</summary>
        public static bool ScreenReaderKeptAccessibility;

        // As bibliotecas do WebView2 não vêm traduzidas para o processador (as do próprio .NET vêm): o caminho até a primeira
        // página passa por estes métodos delas, na ordem em que são precisos.
        static readonly string[] ControlCode = { ".ctor", "get_CreateParams", "EnsureCoreWebView2Async", "InitCoreWebView2Async", "OnParentChanged", "OnVisibleChanged", "OnSizeChanged", "WndProc" };
        static readonly string[] EnvironmentCode = { "LoadWebView2LoaderDll", "CreateAsync", "CreateCoreWebView2ControllerAsync" };
        static readonly string[] ControllerCode =
        {
            ".ctor", "get_CoreWebView2", "set_ZoomFactor", "set_DefaultBackgroundColor", "set_Bounds", "set_IsVisible", "set_AllowExternalDrop",
            "add_MoveFocusRequested", "add_AcceleratorKeyPressed", "add_ZoomFactorChanged", "MoveFocus",
        };
        static readonly string[] CoreCode =
        {
            ".ctor", "add_NavigationCompleted", "add_NavigationStarting", "add_SourceChanged", "add_WebMessageReceived", "add_ContentLoading", "add_ProcessFailed",
            "get_Profile", "get_Settings", "AddScriptToExecuteOnDocumentCreatedAsync", "AddWebResourceRequestedFilter", "add_WebResourceRequested", "Navigate",
            "add_HistoryChanged", "add_DocumentTitleChanged", "add_FaviconChanged", "add_NewWindowRequested", "add_FrameCreated", "add_PermissionRequested", "add_ContextMenuRequested",
        };

        /// <summary>
        /// Primeira coisa de Main, em outro núcleo: carrega as bibliotecas do WebView2 e traduz os métodos acima enquanto a
        /// linha principal confere se já há um Akauan aberto. São uns 25 ms que saíam do caminho do motor.
        /// </summary>
        public static void Preload()
        {
            Task.Run((Action)LoadEngineLibrary);
            Task.Run((Action)PreloadLoader);
            Task.Run((Action)PreloadNow);
            Task.Run((Action)PreloadControl);
        }

        /// <summary>A pequena biblioteca que acha o motor (WebView2Loader.dll) carregada, pelo mesmo método que o ambiente chamaria.</summary>
        static void PreloadLoader()
        {
            try { typeof(CoreWebView2Environment).GetMethod("LoadWebView2LoaderDll", BindingFlags.Static | BindingFlags.NonPublic)?.Invoke(null, null); }
            catch (Exception ex) { Log.Write("Adiantar o motor: " + ex.GetBaseException().Message); }
        }

        static void PreloadControl()
        {
            try { Translate(typeof(WebView2), ControlCode); } catch (Exception ex) { Log.Write("Adiantar o motor: " + ex.Message); }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryExW(string file, IntPtr reserved, uint flags);

        /// <summary>
        /// A biblioteca do motor instalado no Windows (uns 5 MB) é trazida do disco em outro núcleo: quando o ambiente é criado,
        /// ela já está na memória. O endereço vem do registro da máquina, de onde o próprio WebView2 o lê (só um administrador
        /// escreve ali). Qualquer falha: o WebView2 a carrega sozinho, como sempre.
        /// </summary>
        static void LoadEngineLibrary()
        {
            try
            {
                string dir;
                using (var hk = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry32))
                using (var k = hk.OpenSubKey(@"SOFTWARE\Microsoft\EdgeUpdate\ClientState\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"))
                    dir = k?.GetValue("EBWebView") as string;
                if (string.IsNullOrEmpty(dir)) return;
                const uint ownFolderAndSystem = 0x100 | 0x800; // (as dependências vêm só da pasta dela e da do Windows)
                var h = LoadLibraryExW(dir + (IntPtr.Size == 8 ? @"\EBWebView\x64" : @"\EBWebView\x86") + @"\EmbeddedBrowserWebView.dll", IntPtr.Zero, ownFolderAndSystem);
            }
            catch { }
        }

        /// <summary>
        /// Do Windows: as bibliotecas que o motor e a janela carregariam uma a uma, na linha da janela. Só depois de o ambiente
        /// estar criado: o Windows carrega uma por vez no processo inteiro, e antes disso elas passavam na frente do motor.
        /// </summary>
        public static void LoadWindowsLibraries()
        {
            foreach (var name in new[] { "ws2_32", "mswsock", "powrprof", "explorerframe", "dwmapi", "msctf", "textinputframework", "CoreMessaging", "CoreUIComponents", "wintypes", "DWrite", "TextShaping" })
                LoadLibraryExW(name + ".dll", IntPtr.Zero, 0x800);
        }

        static void PreloadNow()
        {
            try
            {
                Translate(typeof(CoreWebView2Environment), EnvironmentCode);
                Translate(typeof(CoreWebView2Controller), ControllerCode);
                Translate(typeof(CoreWebView2), CoreCode);
            }
            catch (Exception ex) { Log.Write("Adiantar o motor: " + ex.Message); }
        }

        static void Translate(Type type, string[] names)
        {
            const BindingFlags any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly;
            foreach (var name in names)
                foreach (var m in type.GetMember(name, name == ".ctor" ? MemberTypes.Constructor : MemberTypes.Method, any))
                {
                    var b = (MethodBase)m;
                    if (b.IsAbstract || b.ContainsGenericParameters) continue;
                    try
                    {
                        // O corpo de um método assíncrono fica numa classe à parte. (Primeiro ele: é a parte grande.)
                        var sm = b.GetCustomAttribute<AsyncStateMachineAttribute>();
                        if (sm != null) RuntimeHelpers.PrepareMethod(sm.StateMachineType.GetMethod("MoveNext", any).MethodHandle);
                        RuntimeHelpers.PrepareMethod(b.MethodHandle);
                    }
                    catch { } // traduzido na hora, como sempre
                }
        }

        /// <summary>
        /// Extensões com versão nova baixada, ou senhas apagadas, esperando o motor fechado? Em quase toda abertura não
        /// há nada, e só estas perguntas são feitas (o código que resolve nem é traduzido).
        /// </summary>
        public static bool PendingWork()
        {
            var ext = Paths.Root + "\\extensoes";
            if (Directory.Exists(ext) && !File.Exists(ext + "\\em-dia-" + ExtPatch.Version)) return true;
            return Passwords.HasQueue(Paths.Root);
        }

        public static Task<CoreWebView2Environment> CreateEnvironmentAsync(Config cfg) => CreateEnvironmentAsync(cfg.EngineArgs(), cfg.ExtensionsNeeded());

        public static Task<CoreWebView2Environment> CreateEnvironmentAsync(string args, bool extensions)
        {
            Extensions = extensions;
            try { return Create(args, extensions); }
            catch (Exception ex) { return Task.FromException<CoreWebView2Environment>(ex); } // quem espera o motor trata (avisa e fecha)
        }

        static Task<CoreWebView2Environment> Create(string args, bool extensions)
        {
            if (args != null && args.IndexOf(Config.AccessibilityOffArg, StringComparison.Ordinal) >= 0 && Native.ScreenReaderActive()) args = KeepAccessibility(args);
            var opts = new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = args,
                AreBrowserExtensionsEnabled = extensions, // bloqueio dentro do motor e extensões instaladas
            };
            var lang = L.EngineLanguage;
            if (lang != null) opts.Language = lang; // inglês no automático: o idioma do Windows
            Directory.CreateDirectory(Paths.Profile);
            return Ready(CoreWebView2Environment.CreateAsync(null, Paths.Profile, opts));
        }

        static async Task<CoreWebView2Environment> Ready(Task<CoreWebView2Environment> env)
        {
            var e = await env;
            Startup.Mark("motor pronto");
            return e;
        }

        /// <summary>Leitor de tela ligado: a página precisa da cópia acessível, então a economia fica de fora nesta abertura.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        static string KeepAccessibility(string args)
        {
            ScreenReaderKeptAccessibility = true;
            Log.Write("Leitor de tela ativo: acessibilidade das páginas mantida nesta abertura");
            return string.Join(" ", args.Split(' ').Where(a => a.Length > 0 && a != Config.AccessibilityOffArg));
        }
    }

    /// <summary>
    /// O motor antes da janela. Ligar o motor é a parte mais demorada da abertura (uns 0,35 s num notebook comum) e
    /// acontece em outro processo. Até a 1.5.139 ele só era ligado de verdade depois de a janela estar montada, 0,2 s
    /// depois do início do programa: preparar o ambiente (EngineBoot) não liga nada, quem liga é o pedido da
    /// primeira página. Agora esse pedido é a primeira coisa que o Akauan faz, num controle ainda sem janela (o Windows
    /// Forms o guarda numa janela invisível dele). A janela é montada enquanto o motor liga, e o controle entra nela.
    /// </summary>
    sealed class EarlyEngine
    {
        public WebView2 View { get; private set; }
        public Task Ready { get; private set; }

        static EarlyEngine _current;
        static bool _opening;
        static int _thread;

        public static void Start(Task<CoreWebView2Environment> env)
        {
            try
            {
                var v = new WebView2 { Visible = false, Size = new Size(1, 1) };
                if (v.Handle == IntPtr.Zero) return; // (ler a alça já a cria)
                Startup.Mark("controle criado");
                _opening = true;
                _thread = Thread.CurrentThread.ManagedThreadId;
                _current = new EarlyEngine { View = v, Ready = InitAsync(v, env) };
                _current.Ready.ContinueWith(t => { }, TaskContinuationOptions.OnlyOnFaulted); // o erro é tratado ao abrir a aba
                Startup.Mark("motor ligando");
            }
            catch (Exception ex) { Log.Write("Motor antes da janela: " + ex.Message); _current = null; } // segue como antes
        }

        static async Task InitAsync(WebView2 v, Task<CoreWebView2Environment> env) => await v.EnsureCoreWebView2Async(await env);

        /// <summary>Entrega o controle a quem vai usá-lo (uma vez só; null quando não há).</summary>
        public static EarlyEngine Take()
        {
            var e = _current;
            _current = null;
            return e;
        }

        /// <summary>Não vai ser usado (a primeira aba é de outra conta): sai depois de terminar de ligar, nunca no meio.</summary>
        public void Discard()
        {
            var v = View;
            Ready.ContinueWith(t => { try { v.Dispose(); } catch { } }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        /// <summary>A janela vai aparecer: daqui em diante quem atende tudo é a fila normal dela.</summary>
        public static void OpeningDone()
        {
            Pump();
            _opening = false;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MSG { public IntPtr hwnd; public int message; public IntPtr wParam, lParam; public int time, x, y; }
        [DllImport("user32.dll")] static extern bool PeekMessageW(out MSG m, IntPtr hwnd, int min, int max, int remove);
        [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG m);
        [DllImport("user32.dll")] static extern void PostQuitMessage(int code);

        /// <summary>
        /// Entrega os avisos do motor que já chegaram. Para ligar, o motor troca vários recados com esta linha de execução, e
        /// cada um espera ela atender. Sozinho, ele liga em 0,24 s; com a janela sendo montada de uma vez só, levava 0,32.
        /// Por isso a montagem da janela chama isto a cada peça (Breathe). Só vale durante a abertura, sem janela na tela:
        /// ninguém está clicando em nada, e os recados que chegam são os do motor.
        /// </summary>
        public static void Pump()
        {
            if (!_opening || Thread.CurrentThread.ManagedThreadId != _thread) return;
            for (int i = 0; i < 200 && PeekMessageW(out var m, IntPtr.Zero, 0, 0, 1); i++)
            {
                if (m.message == 0x12) { PostQuitMessage((int)m.wParam); return; } // ordem de fechar (WM_QUIT): é da fila normal
                DispatchMessageW(ref m);
            }
        }
    }

    /// <summary>
    /// Abertura: os métodos do Akauan que a janela usa (abertura-ordem.txt, na ordem em que são precisos) são traduzidos para
    /// o processador por alguns núcleos ao mesmo tempo, enquanto o motor liga: o .NET traduz tudo de novo a cada abertura, e
    /// na linha da janela isso custava uns 100 ms. E o que a primeira pintura precisa do Windows (fontes, GDI+) é preparado
    /// em outro. Um método pedido por dois núcleos é traduzido uma vez só: o segundo espera o primeiro.
    /// (O .NET tem um recurso parecido, com um núcleo só e um arquivo de anotações: ProfileOptimization. Medido nos dois
    /// jeitos e com os dois juntos, em dez/2026: este é mais rápido, e somar o outro só gastava mais processador.)
    /// </summary>
    static class OpeningWarm
    {
        static string[] _lines;
        static int _next = -1;

        public static void Start()
        {
            Task.Run((Action)Drawing);
            Task.Run(() =>
            {
                using (var r = new StreamReader(typeof(OpeningWarm).Assembly.GetManifestResourceStream("Pluma.abertura-ordem.txt"))) _lines = r.ReadToEnd().Split('\n');
                int cores = Math.Min(3, Environment.ProcessorCount / 2); // em computador de dois núcleos, um só
                for (int i = 1; i < cores; i++) Task.Run((Action)Work);
                Work();
            });
        }

        static void Work()
        {
            const BindingFlags any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly;
            var asm = typeof(OpeningWarm).Assembly;
            for (int i; (i = Interlocked.Increment(ref _next)) < _lines.Length;)
            {
                var p = _lines[i].Split(' ');
                var type = asm.GetType("Pluma." + p[0]);
                if (type == null) continue;
                for (int k = 1; k < p.Length; k++)
                    foreach (var m in type.GetMember(p[k], p[k] == ".ctor" ? MemberTypes.Constructor : MemberTypes.Method, any))
                        try
                        {
                            var b = (MethodBase)m;
                            if (b.IsAbstract || b.ContainsGenericParameters) continue;
                            RuntimeHelpers.PrepareMethod(b.MethodHandle);
                            var sm = b.GetCustomAttribute<AsyncStateMachineAttribute>();
                            if (sm != null) RuntimeHelpers.PrepareMethod(sm.StateMachineType.GetMethod("MoveNext", any).MethodHandle);
                        }
                        catch { } // traduzido na hora, como sempre
            }
        }

        /// <summary>As fontes da janela, achadas e medidas uma vez: o Windows guarda o resultado para a primeira pintura.</summary>
        static void Drawing()
        {
            try
            {
                using (var bmp = new Bitmap(32, 32))
                using (var g = Graphics.FromImage(bmp))
                {
                    // Fontes só desta tarefa: as de Fonts.Get são as da janela, e uma fonte não pode ser usada por duas linhas ao mesmo tempo.
                    void Warm(string family, float size, FontStyle style = FontStyle.Regular)
                    {
                        using (var f = new Font(family, size, style))
                            TextRenderer.DrawText(g, "A", f, new Rectangle(0, 0, 32, 32), Color.Black, TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                    }
                    Warm("Segoe UI", 9f); Warm(Theme.IconFont, 10f); Warm("Segoe UI", 11f); Warm(Theme.IconFont, 9f);
                    Warm(Theme.IconFont, 7f); Warm(Theme.IconFont, 7.5f); Warm("Segoe UI", 7.5f, FontStyle.Bold);
                }
            }
            catch (Exception ex) { Log.Write("Adiantar as fontes: " + ex.Message); }
        }
    }

    /// <summary>
    /// Akauan esperando escondido desde o login: o código que a primeira abertura vai usar é traduzido de antemão, na fila
    /// de folga (uma vez, uns 0,1 s de um núcleo). Sem isto, o primeiro clique do dia pagava essa conta na linha da janela.
    /// </summary>
    static class HiddenWarm
    {
        public static void Run()
        {
            const BindingFlags any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly;
            var asm = typeof(HiddenWarm).Assembly;
            string text;
            using (var r = new StreamReader(asm.GetManifestResourceStream("Pluma.abertura.txt"))) text = r.ReadToEnd();
            foreach (var line in text.Split('\n'))
            {
                int c = line.IndexOf(": ", StringComparison.Ordinal);
                var type = c < 0 ? null : asm.GetType("Pluma." + line.Substring(0, c));
                if (type == null) continue;
                var wanted = new System.Collections.Generic.HashSet<string>(line.Substring(c + 2).Trim().Split(' '), StringComparer.Ordinal);
                foreach (var m in type.GetMethods(any))
                {
                    if (!wanted.Contains(m.Name) || m.IsAbstract || m.ContainsGenericParameters) continue;
                    try
                    {
                        RuntimeHelpers.PrepareMethod(m.MethodHandle);
                        var sm = m.GetCustomAttribute<AsyncStateMachineAttribute>();
                        if (sm != null) RuntimeHelpers.PrepareMethod(sm.StateMachineType.GetMethod("MoveNext", any).MethodHandle);
                    }
                    catch { } // um método que não dá para adiantar é traduzido na hora, como sempre
                    Idle.Pace();
                }
            }
        }
    }
}
