// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

// As DLLs do Windows que o Akauan chama vêm só da pasta do sistema. Sem isto, uma "winsqlite3.dll" plantada ao lado do
// Akauan.exe (na pasta Downloads, por exemplo) seria carregada no lugar da verdadeira, com acesso a tudo o que ele lê.
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
[assembly: System.Reflection.AssemblyTitle("Akauan")]
[assembly: System.Reflection.AssemblyProduct("Akauan")]
[assembly: System.Reflection.AssemblyDescription("Navegador leve sobre o motor WebView2")]
[assembly: System.Reflection.AssemblyVersion("1.5.157.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.5.157.0")]

namespace Pluma
{
    static class Program
    {
        public static string Version => typeof(Program).Assembly.GetName().Version.ToString(3);

        // Main é curto de propósito. O .NET traduz um método inteiro na primeira vez que ele roda, mesmo as partes que não
        // vão ser usadas, e aqui cada milissegundo adia o motor, que é o que mais demora. Por isso cada etapa é um método,
        // na ordem do que a primeira página precisa: motor; depois configurações e listas; depois a janela.
        [STAThread]
        static void Main(string[] args)
        {
            Startup.Mark("início do Akauan");
            // Um Akauan só: se já há um aberto (visível ou esperando escondido), ele é chamado e esta cópia sai. Vem antes de
            // tudo (uns 3 ms): nesse caso, nada do resto precisa ser feito.
            bool background = args.Length > 0 && Array.IndexOf(args, SingleInstance.BackgroundArg) >= 0;
            bool owner = SingleInstance.Claim();
            if (!owner && (background || CallRunning(args, ref owner))) return; // (no login com o Akauan já rodando: nada a fazer)
            Startup.Mark("só este Akauan");
            // O que não depende de nada vai para outros núcleos, e a linha principal segue direto para o motor.
            // Primeiro o que ela vai esperar (num computador de dois núcleos, a fila só anda de duas em duas).
            var forms = Task.Run((Action)Looks);
            var cfg = Task.Run((Func<Config>)Config.Load);
            EngineBoot.Preload();
            // Mexer nos arquivos do motor só quando nenhum outro Akauan está com ele aberto.
            if (owner && EngineBoot.PendingWork()) ApplyPending();
            var engine = CreateEngine(cfg, out string quickArgs, out bool quickExt);
            if (!background) WarmUp(); // depois do ambiente, para não disputar com ele (esperando escondido desde o login não há pressa)
            Prepare(forms);
            Startup.Mark("Windows Forms pronto");
            if (!background) EarlyEngine.Start(engine);
            Open(args, background, owner, engine, cfg.Result, quickArgs, quickExt);
        }

        static void WarmUp()
        {
            Task.Run((Action)EngineBoot.LoadWindowsLibraries);
            OpeningWarm.Start();
        }

        /// <summary>
        /// Antes de qualquer janela (Prepare espera por isto). EnableVisualStyles lê e interpreta um arquivo do Windows Forms:
        /// feito em outro núcleo, enquanto a linha principal prepara o motor.
        /// </summary>
        static void Looks()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Task.Run((Action)FirstWindow); // (ninguém espera por esta)
        }

        /// <summary>Uma janela invisível criada e desfeita: registra a classe de janela e carrega o que a primeira janela carregaria.</summary>
        static void FirstWindow()
        {
            try
            {
                var w = new NativeWindow();
                w.CreateHandle(new CreateParams { Caption = "", Parent = (IntPtr)(-3) }); // -3: só recebe mensagens, nunca aparece
                w.DestroyHandle();
            }
            catch (Exception ex) { Log.Write("Adiantar a janela: " + ex.Message); }
        }

        /// <summary>
        /// Já há um Akauan: mostra a janela dele (e abre os links). False se esta cópia deve seguir e abrir a própria janela.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool CallRunning(string[] args, ref bool owner)
        {
            // O que está rodando é outra instalação (outra pasta, versão nova) esperando escondida: ela sai e esta assume.
            owner = SingleInstance.TakeOverHidden();
            // Se o aberto não responder (travado ou fechando), esta abre uma janela própria.
            return !owner && SingleInstance.SendToRunning(args);
        }

        static void Prepare(Task forms)
        {
            try { forms.Wait(); } catch (AggregateException ex) { Log.Write("Aparência dos controles: " + ex.GetBaseException().Message); }
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Report(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Report(e.ExceptionObject as Exception);
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ApplyPending()
        {
            Extensions.ApplyPendingOnStartup(); // versões novas de extensões entram antes do motor abrir
            Passwords.ApplyDeletesOnStartup();  // senhas apagadas na tela Senhas saem do motor antes dele abrir o arquivo
        }

        /// <summary>
        /// O ambiente do motor, criado antes de ler as configurações: as opções dele ficam num arquivo de texto à parte
        /// (motor.txt). Na primeira vez (sem o arquivo), espera as configurações. Isto ainda não liga o motor: quem liga é
        /// EarlyEngine.Start, logo em seguida, ou, esperando escondido desde o login, a janela, uns segundos depois.
        /// </summary>
        static Task<CoreWebView2Environment> CreateEngine(Task<Config> cfg, out string args, out bool extensions) =>
            Config.TryReadEngineArgs(out args, out extensions)
                ? EngineBoot.CreateEnvironmentAsync(args, extensions) : EngineBoot.CreateEnvironmentAsync(cfg.Result);

        static void Open(string[] args, bool background, bool owner, Task<CoreWebView2Environment> engine, Config cfg, string quickArgs, bool quickExt)
        {
            Startup.Mark("configurações lidas");
            if (owner) SingleInstance.RecordOwner();
            if (quickArgs != null && (quickArgs != cfg.EngineArgs() || quickExt != cfg.ExtensionsNeeded()))
                Log.Write("Opções do motor mudaram fora do Akauan: valem na próxima abertura");
            cfg.SaveEngineArgs(); // cria o arquivo na primeira vez (ou o corrige)
            engine.ContinueWith(t => { }, TaskContinuationOptions.OnlyOnFaulted); // erro é tratado ao abrir a janela
            EarlyEngine.Pump();
            var form = new MainForm(args, cfg, engine, background);
            EarlyEngine.Pump();
            // Arrumação da abertura, na fila de folga (antes: uma no caminho da janela, a outra disputando o processador
            // com o motor): a pasta do Akauan mudou de lugar? O registro de navegador (se houver) passa a apontar para
            // cá. E sai o arquivo que a versão 1.2.6 deixava.
            _ = Idle.Enqueue("arrumação da abertura", () =>
            {
                DefaultBrowser.RefreshIfMoved();
                RemoveOldExe();
                foreach (var old in new[] { "abertura.jit", "abertura.perfil" }) try { File.Delete(Path.Combine(Paths.Root, old)); } catch { } // de versões de teste
            }, 15000);
            bool listening = false; // a janela recria a alça ao entrar em tela cheia: o ouvinte começa uma vez só
            form.HandleCreated += (s, e) =>
            {
                if (listening) return;
                listening = true;
                SingleInstance.Listen(urls =>
                {
                    try { form.BeginInvoke((Action)(() => form.ActivateFromOtherInstance(urls))); } catch { }
                });
            };
            if (!background) form.BeginOpening(EarlyEngine.Pump);
            EarlyEngine.OpeningDone();
            Application.Run(form);
            SaveQueue.Flush(); // (janelas anônimas que gravaram configurações por último)
            if (MainForm.RestartRequested) Restart();
            else if (MainForm.TakeOverExit) HandOver();
        }

        /// <summary>
        /// Até a versão 1.5.59 o navegador se chamava Pluma e o executável era Pluma.exe. Quem descompactou a versão
        /// nova por cima da antiga fica com os dois na pasta, e um atalho antigo (barra de tarefas, Iniciar) abriria a
        /// versão velha com os mesmos dados. Sai o Pluma.exe que sobrou ao lado deste (só nesta pasta, só ele e o
        /// arquivo de configuração dele). O atalho antigo passa a avisar que o programa sumiu: é fixar o Akauan de novo.
        /// </summary>
        static void RemoveOldExe()
        {
            if (Packaged.Yes) return;
            try
            {
                var me = Application.ExecutablePath;
                var dir = Path.GetDirectoryName(me);
                var old = Path.Combine(dir, "Pluma.exe");
                if (string.Equals(Path.GetFileName(me), "Pluma.exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(old)) return;
                File.Delete(old);
                try { File.Delete(old + ".config"); } catch { }
                Log.Write("Pluma.exe antigo removido da pasta (o navegador agora é o Akauan.exe)");
            }
            catch (Exception ex) { Log.Write("Remover o Pluma.exe antigo: " + ex.Message); } // aberto ou sem permissão: fica para a próxima
        }

        /// <summary>Saiu para outra cópia assumir: espera o motor fechar de vez antes de liberar a vez para ela.</summary>
        static void HandOver()
        {
            try
            {
                if (MainForm.BrowserPid > 0)
                {
                    try { using (var p = System.Diagnostics.Process.GetProcessById(MainForm.BrowserPid)) p.WaitForExit(15000); }
                    catch (ArgumentException) { } // já fechou
                }
            }
            catch (Exception ex) { Log.Write("Passar a vez: " + ex.Message); }
            SingleInstance.Release();
        }

        /// <summary>
        /// Reabre o Akauan (atualização do motor). Espera o motor antigo fechar de vez: senão a janela nova
        /// se juntaria a ele e continuaria na versão velha.
        /// </summary>
        static void Restart()
        {
            try
            {
                if (MainForm.BrowserPid > 0)
                {
                    try { using (var p = System.Diagnostics.Process.GetProcessById(MainForm.BrowserPid)) p.WaitForExit(10000); }
                    catch (ArgumentException) { } // já fechou
                }
                SingleInstance.Release(); // a cópia nova passa a ser a dona
                System.Diagnostics.Process.Start(Application.ExecutablePath);
            }
            catch (Exception ex) { Log.Write("Reabrir: " + ex.Message); }
        }

        static int _reported;

        static void Report(Exception ex)
        {
            Log.Write("Erro não tratado: " + ex);
            // Mostra a mensagem só na primeira vez, para não virar uma avalanche de janelas.
            if (Interlocked.Exchange(ref _reported, 1) == 0)
                MessageBox.Show(L.T("Algo deu errado no Akauan:\n\n") + ex?.Message +
                                L.T("\n\nOs detalhes foram salvos em:\n") + Paths.LogFile,
                                L.T("Akauan"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
