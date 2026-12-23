// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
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
[assembly: System.Reflection.AssemblyVersion("1.5.139.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.5.139.0")]

namespace Pluma
{
    static class Program
    {
        public static string Version => typeof(Program).Assembly.GetName().Version.ToString(3);

        [STAThread]
        static void Main(string[] args)
        {
            Startup.Mark("início do Akauan");
            // Um Akauan só: se já há um aberto (visível ou esperando escondido), ele é chamado e esta cópia sai.
            bool background = Array.IndexOf(args, SingleInstance.BackgroundArg) >= 0;
            bool owner = SingleInstance.Claim();
            if (!owner)
            {
                if (background) return;                          // login com o Akauan já rodando: nada a fazer
                // O que está rodando é outra instalação (outra pasta, versão nova) esperando escondida: ela sai e esta assume.
                owner = SingleInstance.TakeOverHidden();
                if (!owner && SingleInstance.SendToRunning(args)) return;  // o aberto mostra a janela (e abre os links)
                // O aberto não respondeu (travado ou fechando): abre uma janela própria, como antes.
            }
            if (owner) SingleInstance.RecordOwner();

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Report(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Report(e.ExceptionObject as Exception);

            // Liga o motor do navegador já agora, em paralelo com a montagem da janela
            // (antes ele só começava depois que a janela estava pronta).
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            // Motor ligado antes de ler as configurações: as opções dele ficam num arquivo de texto à parte
            // (motor.txt). Na primeira vez (sem o arquivo), lê as configurações antes, como sempre.
            Task<CoreWebView2Environment> engine = null;
            string quickArgs = null;
            // Mexer nos arquivos do motor só quando nenhum outro Akauan está com ele aberto.
            if (owner)
            {
                Extensions.ApplyPendingOnStartup(); // versões novas de extensões entram antes do motor abrir (nada a fazer = 1 teste de pasta)
                Passwords.ApplyDeletesOnStartup();  // senhas apagadas na tela Senhas saem do motor antes dele abrir o arquivo
            }
            bool quick = Config.TryReadEngineArgs(out quickArgs, out bool quickExt);
            if (quick)
            {
                try { engine = MainForm.CreateEnvironmentAsync(quickArgs, quickExt); }
                catch (Exception ex) { engine = Task.FromException<CoreWebView2Environment>(ex); }
            }
            var cfg = Config.Load();
            Startup.Mark("configurações lidas");
            if (!quick)
            {
                try { engine = MainForm.CreateEnvironmentAsync(cfg); }
                catch (Exception ex) { engine = Task.FromException<CoreWebView2Environment>(ex); }
            }
            else if (quickArgs != MainForm.EngineArgs(cfg) || quickExt != cfg.ExtensionsNeeded())
                Log.Write("Opções do motor mudaram fora do Akauan: valem na próxima abertura");
            cfg.SaveEngineArgs(); // cria o arquivo na primeira vez (ou o corrige)
            engine.ContinueWith(t => { }, TaskContinuationOptions.OnlyOnFaulted); // erro é tratado ao abrir a janela
            Startup.Mark("motor pedido");
            var form = new MainForm(args, cfg, engine, background);
            // Arrumação da abertura, na fila de folga (antes: uma no caminho da janela, a outra disputando o processador
            // com o motor): a pasta do Akauan mudou de lugar? O registro de navegador (se houver) passa a apontar para
            // cá. E sai o arquivo da compilação em vários núcleos (versão 1.2.6), retirada porque gastava mais CPU.
            _ = Idle.Enqueue("arrumação da abertura", () =>
            {
                DefaultBrowser.RefreshIfMoved();
                RemoveOldExe();
                try { File.Delete(Path.Combine(Paths.Root, "abertura.jit")); } catch { }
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
