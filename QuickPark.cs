// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Pluma
{
    /// <summary>
    /// Inicialização rápida, parte 2: fechar a janela não encerra o Akauan. Ele volta ao estado do login (escondido,
    /// com o motor pronto), e a abertura seguinte leva uns 0,3 s em vez de 0,8 a 1 s.
    ///
    /// O que some ao fechar é o mesmo de um fechamento de verdade: as abas, o que as páginas guardavam na memória e
    /// os cookies de sessão (logins que valem "até fechar o navegador", como os de banco). Para isso, o motor do
    /// navegador é fechado de vez e aberto de novo, limpo; só o Akauan em si (a janela e o código já carregado)
    /// continua de pé. "Sair do Akauan", no menu, encerra tudo.
    /// </summary>
    partial class MainForm
    {
        ToolStripMenuItem _miQuit;
        bool _quickParked;      // fechada com a inicialização rápida: escondida, esperando ser chamada de novo
        bool _exitRequested;    // "Sair do Akauan" ou outra cópia assumindo: fecha de verdade
        int _parkGen;           // cada fechamento/reabertura invalida o trabalho em andamento do anterior

        /// <summary>Fechou para outra cópia do Akauan (outra pasta ou versão) assumir: o Program espera o motor sair.</summary>
        public static bool TakeOverExit;

        bool QuickParkInsteadOfClosing(FormClosingEventArgs e)
        {
            if (_private || !_cfg.QuickStart || _exitRequested || _reallyClose || RestartRequested || !_shownOnce || _quickParked) return false;
            if (e.CloseReason != CloseReason.UserClosing) return false; // Windows desligando, Gerenciador de Tarefas: fecha
            if (PrivateWindows.Any(w => !w.IsDisposed)) return false;   // janelas anônimas abertas: o caminho de Private.cs
            e.Cancel = true;
            ParkQuick();
            return true;
        }

        /// <summary>O processo principal do motor (para esperar ele fechar). 0: não deu para saber.</summary>
        int CurrentBrowserPid()
        {
            foreach (var v in _tabs.Select(t => t.View).Concat(new[] { _prewarm }))
                try { var pid = (int)(v?.CoreWebView2?.BrowserProcessId ?? 0); if (pid > 0) return pid; } catch { }
            try
            {
                if (_env != null)
                    foreach (var pi in _env.GetProcessInfos())
                        if (pi.Kind == CoreWebView2ProcessKind.Browser) return pi.ProcessId;
            }
            catch { }
            return 0;
        }

        void ParkQuick()
        {
            _parked = false;
            int pid = CurrentBrowserPid();
            // Títulos que ainda esperavam vão ao histórico, como no fechamento normal (OnFormClosing): logo abaixo as
            // abas somem, e o último título de uma página que acabou de mudar se perderia.
            if (!_private) CommitTitles(true);
            _saveSession.Stop();
            if (_tabs.Count > 0) SaveSession();
            else { SaveQueue.Flush(); try { File.Delete(Paths.Session); } catch { } } // (gravação na fila não recria o arquivo)
            if (_saveConfig.Enabled) { _saveConfig.Stop(); _cfg.Save(); }
            SaveQueue.Flush(); // a reabertura lê a sessão do disco
            PriceBook.Flush();
            _suggest.HideList();
            // Janelas abertas (configurações, histórico...) fecham. A lista de sugestões do endereço não: ela é a mesma
            // a vida toda da janela, e fechada (descartada) dava erro ao digitar depois de reabrir o Akauan.
            foreach (var f in OwnedForms.ToList()) { if (f is SuggestPopup) continue; try { f.Close(); } catch { } }
            if (_fullscreen) SetFullscreen(false);
            _quickParked = true;
            Hide();
            _housekeeping.Stop(); // esperando: nada a fazer a cada 15 s
            ClearTabsForPark();
            UpdateAway();
            Log.Write("Janela fechada com a inicialização rápida: o motor fecha e abre de novo, limpo, e o Akauan fica esperando");
            _ = RestartEngineWhileParkedAsync(++_parkGen, pid);
        }

        /// <summary>Tudo o que a janela mostrava some (como num fechamento de verdade).</summary>
        void ClearTabsForPark()
        {
            _splitA = _splitB = null;
            _fsTab = null;
            if (_splitBar != null) _splitBar.Visible = _splitMark.Visible = false;
            foreach (var t in _tabs.ToList())
            {
                DisposeView(t);
                try { t.Favicon?.Dispose(); } catch { }
                t.Favicon = null;
            }
            _tabs.Clear();
            _active = null;
            _optimizer.Forget();
            _optimizerRefused.Clear();
            DropExtensionPages(); // senão a ponte seguraria o motor aberto
            _closed.Clear(); // "Reabrir aba fechada" não atravessa o fechamento
            _startPrepared = false;
            _startTab = null;
            var p = _prewarm;
            _prewarm = null;
            _prewarmTask = null;
            _preparedView = null;
            if (p != null) { try { _content.Controls.Remove(p); p.Dispose(); } catch { } }
            if (_notice != null) _notice.Visible = false;
            _strip.Active = null;
            _strip.Invalidate();
            _address.Box.Text = "";
            UpdateToolbar();
        }

        /// <summary>
        /// Espera o motor fechar (ele sai sozinho quando a última página some), abre um novo, limpo, e deixa um motor
        /// escondido pronto para virar a primeira aba. Enquanto isso, quem pedir o motor (você reabrindo o Akauan
        /// no meio) espera pelo novo.
        /// </summary>
        async Task RestartEngineWhileParkedAsync(int gen, int pid)
        {
            var oldTask = _envTask;
            var fresh = new TaskCompletionSource<CoreWebView2Environment>();
            _envTask = fresh.Task;
            try
            {
                bool exited = await Task.Run(() => WaitExit(pid, 15000));
                if (!exited)
                {
                    // Alguma página ainda segura o motor: segue com ele (aquecido, mas sem a limpeza da sessão).
                    Log.Write("Inicialização rápida: o motor não fechou em 15 s; continua o mesmo");
                    fresh.TrySetResult(await oldTask);
                }
                else
                {
                    // Motor fechado: a hora de aplicar extensões novas e senhas apagadas (como na abertura).
                    try { Extensions.ApplyPendingOnStartup(); } catch (Exception ex) { Log.Write("Extensões pendentes: " + ex.Message); }
                    try { Passwords.ApplyDeletesOnStartup(); } catch (Exception ex) { Log.Write("Senhas apagadas: " + ex.Message); }
                    var env = await EngineBoot.CreateEnvironmentAsync(_cfg); // as opções do motor mudadas nas configurações valem já
                    _cfg.SaveEngineArgs();
                    _env = env;
                    // Motor novo, estado novo: o que valia para o anterior não vale para este. Sem isto, extensões
                    // atualizadas ficavam paradas, e com "Bloquear dentro do motor" desligado nas Configurações, o
                    // Akauan achava que o motor ainda bloqueava (e nenhum dos dois bloqueava).
                    _pendingExtensionsDone = false;
                    _listsGate = null;
                    ResetAltEngines();
                    _engine.Deactivate(L.T("aguardando teste (motor reaberto)"));
                    _engine.RuntimeVersion = env.BrowserVersionString;
                    fresh.TrySetResult(env);
                    WatchEngineUpdates();
                    // Motor novo já é o mais recente instalado: o aviso "reabra o Akauan" deixa de valer.
                    _pendingEngine = null;
                    if (_updateBar != null) _updateBar.Visible = false;
                }
            }
            catch (Exception ex)
            {
                Log.Write("Inicialização rápida (motor): " + ex.Message);
                fresh.TrySetException(ex);
                return;
            }
            // Motor escondido para a próxima abertura, uns segundos depois (sem disputar com o fechamento).
            await Task.Delay(3000);
            if (gen != _parkGen || !_quickParked || IsDisposed || _prewarm != null || _prewarmTask != null) return;
            try
            {
                await (_prewarmTask = WarmViewAsync());
                if (gen != _parkGen || !_quickParked) return;
                RestWarm();
                Log.Write("Inicialização rápida: motor limpo pronto, esperando");
            }
            catch (Exception ex) { Log.Write("Inicialização rápida (motor escondido): " + ex.Message); }
        }

        static bool WaitExit(int pid, int ms)
        {
            if (pid <= 0) return false;
            try { using (var p = Process.GetProcessById(pid)) return p.WaitForExit(ms); }
            catch (ArgumentException) { return true; } // já saiu
            catch { return false; }
        }

        /// <summary>Motor escondido esperando: memória no mínimo (ele volta ao normal ao virar aba).</summary>
        void RestWarm()
        {
            try { if (_prewarm?.CoreWebView2 != null) _prewarm.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low; } catch { }
            TrimMemory();
        }

        [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

        /// <summary>Esperando escondido: devolve ao Windows a memória que o Akauan não está usando.</summary>
        static void TrimMemory()
        {
            // A coleta roda em segundo plano: as outras threads seguem trabalhando. (A bloqueante para todas, a da
            // janela inclusive, em qualquer thread que a peça; mudar só de thread não adiantaria.) Devolver a memória
            // ao Windows fica para depois que ela termina, fora da janela, e só se o Akauan continuar escondido: se
            // você o chamou nesse meio-tempo, ele não perde as páginas que acabou de voltar a usar.
            try { GC.Collect(2, GCCollectionMode.Forced, false); } catch { }
            Task.Run(async () =>
            {
                await Task.Delay(2000).ConfigureAwait(false);
                if (!Idle.Away) return;
                try
                {
                    GC.WaitForPendingFinalizers();
                    using (var me = Process.GetCurrentProcess()) SetProcessWorkingSetSize(me.Handle, (IntPtr)(-1), (IntPtr)(-1));
                }
                catch { }
            });
        }

        /// <summary>Chamado de novo (ícone, link) depois de fechado com a inicialização rápida: abre como numa abertura.</summary>
        async Task UnparkQuickAsync(List<string> urls)
        {
            _quickParked = false;
            _parkGen++;
            _housekeeping.Start();
            Startup.Restart("janela pedida", true);
            _opening = new TaskCompletionSource<bool>();
            _asked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _startupUrls.Clear();
            _startupUrls.AddRange(urls);
            PrepareStartTabs();
            StartEarlyView(); // (se o motor escondido ainda não ficou pronto)
            // Motor pronto: a página é pedida antes de a janela aparecer, e vem enquanto ela é desenhada.
            var page = RequestStartPage();
            await PageStartedAsync(page);
            if (IsDisposed || _quickParked) return;
            if (WindowState == FormWindowState.Minimized) WindowState = _lastState;
            Show();
            Activate();
            BringToFront();
            UpdateAway();
            Startup.Mark("janela na tela");
            _ = OpenStartTabAsync(page);
        }

        /// <summary>
        /// A primeira página, pedida já, se o motor escondido está pronto para ela. (Ligando ainda, ou primeira aba de
        /// outra conta: null, e fica o caminho de sempre, depois da janela.)
        /// </summary>
        Task RequestStartPage()
        {
            var t = _startTab;
            var v = _prewarm;
            if (t == null || t.Account != null || t.View != null || v == null || !ReferenceEquals(v, _preparedView) || !_envTask.IsCompleted) return null;
            v.Size = _content.ClientSize; // no tamanho certo desde o primeiro desenho
            return EnsureView(t, true);
        }

        TaskCompletionSource<bool> _pageStarted;

        /// <summary>
        /// O motor pergunta ao Akauan se pode abrir a página, e só vai buscá-la depois da resposta, que vem da mesma linha
        /// de execução que desenha a janela. Então a janela espera essa pergunta (uns poucos ms; no máximo 30) antes de
        /// aparecer. Antes, a página é que esperava a janela inteira ser desenhada.
        /// </summary>
        async Task PageStartedAsync(Task page)
        {
            if (page == null) return;
            _pageStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); // (a janela aparece depois da resposta, não no meio dela)
            await Task.WhenAny(_pageStarted.Task, Task.Delay(30));
            _pageStarted = null;
        }

        /// <summary>
        /// Primeira vez na tela, depois de esperar escondido desde o login. (Outro pedido que chegue nesse instante vira
        /// uma aba nova: as da abertura já foram montadas.)
        /// </summary>
        async Task FirstShowAsync(List<string> urls)
        {
            if (_firstShow) { await OpenLinksAsync(urls); return; }
            _firstShow = true;
            Startup.Restart("janela pedida");
            _startupUrls.AddRange(urls);
            PrepareStartTabs();
            _startPage = RequestStartPage(); // (OnShown espera por ela)
            await PageStartedAsync(_startPage); // motor pronto: a página é pedida antes de a janela aparecer
            _startHidden = false;
            if (IsDisposed) return;
            Show();
            Activate();
        }
        bool _firstShow;

        /// <summary>
        /// As peças da janela (abas, botões, barra) criadas no Windows antes de ela aparecer. Na abertura, uma por vez, com o
        /// motor atendido entre elas (pump). Escondido desde o login, todas de uma vez: o primeiro clique do dia não espera.
        /// </summary>
        void CreatePieces(Action pump)
        {
            void Touch(Control c) { foreach (Control k in c.Controls.Cast<Control>().ToList()) { if (k is WebView2) continue; _ = k.Handle;
                    pump?.Invoke(); Touch(k); } }
            try { Touch(this); } catch (Exception ex) { Log.Write("Adiantar a janela: " + ex.Message); }
        }

        async Task OpenStartTabAsync(Task page)
        {
            var t = _startTab;
            if (t != null && Url.Display(t.Url).Length == 0) { _address.Box.Text = ""; FocusAddress(); }
            try { _env = await _envTask; }
            catch (Exception ex)
            {
                Log.Write("Reabrir o motor: " + ex);
                MessageBox.Show(this, L.T("Não foi possível abrir o motor do navegador.\n\n") + ex.Message, L.T("Akauan"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                _exitRequested = true;
                Close();
                return;
            }
            if (page != null) await page; // (a aba já montada: Activate só a mostra)
            if (t == null || !_tabs.Contains(t)) await NewTab(null, true);
            else { _strip.Invalidate(); await Activate(t); }
            CatchUp();
            _opening.TrySetResult(true);
            _ = RefreshEngineBlockAsync(); // confere o bloqueio no motor novo (como na abertura)
        }

        /// <summary>"Sair do Akauan" (menu): fecha de verdade, junto com as janelas anônimas.</summary>
        void QuitForReal()
        {
            _exitRequested = true;
            _reallyClose = true;
            foreach (var w in PrivateWindows.ToList()) { try { if (!w.IsDisposed) w.Close(); } catch { } }
            Close();
        }

        /// <summary>
        /// Outra cópia do Akauan (outra pasta, versão nova) foi aberta enquanto esta esperava escondida: esta sai e
        /// a outra assume (antes, aparecia esta, a versão antiga). Com a janela na tela, nada muda: ela só aparece.
        /// </summary>
        bool ExitForOtherCopy()
        {
            bool hidden = (_startHidden && !_shownOnce) || _quickParked;
            if (!hidden || PrivateWindows.Any(w => !w.IsDisposed)) return false;
            Log.Write("Outra cópia do Akauan foi aberta: esta, que esperava escondida, sai para ela assumir");
            BrowserPid = CurrentBrowserPid(); // o Program espera este motor fechar antes de liberar a vez
            TakeOverExit = true;
            _exitRequested = true;
            _reallyClose = true;
            Close();
            return true;
        }
    }
}
