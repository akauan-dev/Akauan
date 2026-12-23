// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Pluma
{
    /// <summary>
    /// Confirmação do Windows (PIN, digital ou rosto do Windows Hello) antes de mostrar ou exportar senhas, como o
    /// Edge faz. Chamada direta à API do Windows (UserConsentVerifier), sem bibliotecas extras.
    /// </summary>
    static class WindowsVerify
    {
        public enum Result { Verified, Unavailable, Canceled, Failed }

        [DllImport("combase.dll")] static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string s, int len, out IntPtr h);
        [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr h);
        [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr classId, ref Guid iid, out IntPtr factory);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int RequestFn(IntPtr self, IntPtr hwnd, IntPtr message, ref Guid riid, out IntPtr op);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int GetIntFn(IntPtr self, out int value);

        static readonly Guid InteropIid = new Guid("39E050C3-4E74-441A-8DC0-B81104DF949C");      // IUserConsentVerifierInterop
        static readonly Guid AsyncOpIid = new Guid("fd596ffd-2318-558f-9dbe-d21df43764a5");      // IAsyncOperation<UserConsentVerificationResult>
        static readonly Guid AsyncInfoIid = new Guid("00000036-0000-0000-C000-000000000046");    // IAsyncInfo

        static T Slot<T>(IntPtr obj, int index) where T : class
        {
            var vtbl = Marshal.ReadIntPtr(obj);
            return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtbl, index * IntPtr.Size), typeof(T)) as T;
        }

        public static async Task<Result> AskAsync(IWin32Window owner, string message)
        {
            IntPtr cls = IntPtr.Zero, msg = IntPtr.Zero, factory = IntPtr.Zero, op = IntPtr.Zero, info = IntPtr.Zero;
            try
            {
                const string name = "Windows.Security.Credentials.UI.UserConsentVerifier";
                if (WindowsCreateString(name, name.Length, out cls) != 0) return Result.Unavailable;
                var iid = InteropIid;
                if (RoGetActivationFactory(cls, ref iid, out factory) != 0 || factory == IntPtr.Zero) return Result.Unavailable;
                WindowsCreateString(message, message.Length, out msg);
                var opIid = AsyncOpIid;
                // Slot 6: primeiro método depois de IUnknown (3) e IInspectable (3).
                int hr = Slot<RequestFn>(factory, 6)(factory, owner.Handle, msg, ref opIid, out op);
                if (hr != 0 || op == IntPtr.Zero) return Result.Unavailable;
                var infoIid = AsyncInfoIid;
                if (Marshal.QueryInterface(op, ref infoIid, out info) != 0) return Result.Failed;
                var status = Slot<GetIntFn>(info, 7); // IAsyncInfo.get_Status
                bool done = false;
                for (int i = 0; i < 3000; i++) // até 5 minutos
                {
                    int st = -1;
                    if (status(info, out st) != 0) return Result.Failed;
                    if (st == 1) { done = true; break; }   // concluída
                    if (st == 2) return Result.Canceled;   // cancelada
                    if (st == 3) return Result.Failed;     // erro
                    await Task.Delay(100);
                }
                // Tempo esgotado com a janela ainda aberta: não é verificação (antes, o resultado vazio valia como "verificado").
                if (!done) return Result.Canceled;
                int r = -1;
                if (Slot<GetIntFn>(op, 8)(op, out r) != 0) return Result.Failed; // IAsyncOperation.GetResults
                switch (r)
                {
                    case 0: return Result.Verified;
                    case 1: case 2: case 3: return Result.Unavailable; // sem Windows Hello, não configurado, bloqueado
                    case 6: return Result.Canceled;
                    default: return Result.Failed;
                }
            }
            catch (Exception ex) { Log.Write("Verificação do Windows: " + ex.Message); return Result.Unavailable; }
            finally
            {
                if (info != IntPtr.Zero) Marshal.Release(info);
                if (op != IntPtr.Zero) Marshal.Release(op);
                if (factory != IntPtr.Zero) Marshal.Release(factory);
                if (msg != IntPtr.Zero) WindowsDeleteString(msg);
                if (cls != IntPtr.Zero) WindowsDeleteString(cls);
            }
        }
    }

    /// <summary>Janela "Senhas": lista, busca, mostrar (com confirmação do Windows), copiar, abrir, apagar e exportar.</summary>
    sealed class PasswordsForm : Form
    {
        readonly Action<string> _open;
        readonly TextBox _search = new TextBox();
        readonly ListView _list = new ListView { View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false };
        readonly Label _status = new Label { AutoSize = false };
        readonly Button _show = new Button(), _copyUser = new Button(), _copyPass = new Button(), _openSite = new Button(), _delete = new Button(), _export = new Button();
        bool _unlocked;
        List<SavedLogin> _all = new List<SavedLogin>();
        readonly Timer _clearClip = new Timer { Interval = 45000 };
        string _copied;

        int S(int px) => Dpi.S(this, px);

        public PasswordsForm(Action<string> openInTab)
        {
            _open = openInTab;
            Text = L.T("Senhas");
            Font = new Font("Segoe UI", 9f);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            ClientSize = new Size(S(720), S(500));
            MinimumSize = new Size(S(560), S(380));

            var hint = new Label { Text = L.T("Procurar:"), AutoSize = true, Location = new Point(S(14), S(17)) };
            _search.SetBounds(S(80), S(13), S(300), S(24));
            _search.TextChanged += (s, e) => Fill();
            _status.SetBounds(S(390), S(10), S(316), S(34));
            _status.ForeColor = SystemColors.GrayText;
            _status.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

            _list.SetBounds(S(14), S(48), S(692), S(390));
            _list.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            _list.Columns.Add(L.T("Site"), S(230));
            _list.Columns.Add(L.T("Usuário"), S(260));
            _list.Columns.Add(L.T("Senha"), S(180));
            _list.SelectedIndexChanged += (s, e) => UpdateButtons();
            _list.DoubleClick += async (s, e) => await CopyPassword();

            int x = S(14), y = S(450);
            void Btn(Button b, string text, int w, Func<Task> a)
            {
                b.Text = text; b.SetBounds(x, y, S(w), S(30)); b.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
                b.Click += async (s, e) => await a();
                Controls.Add(b); x += S(w) + S(6);
            }
            Btn(_show, L.T("Mostrar senhas"), 120, ToggleShow);
            Btn(_copyUser, L.T("Copiar usuário"), 110, () => { CopyText(Selected?.User, false); return Task.CompletedTask; });
            Btn(_copyPass, L.T("Copiar senha"), 104, CopyPassword);
            Btn(_openSite, L.T("Abrir site"), 84, () => { var l = Selected; if (l != null) { Close(); _open(l.Origin.Length > 0 ? l.Origin : "https://" + l.Site); } return Task.CompletedTask; });
            Btn(_delete, L.T("Apagar"), 74, DeleteSelected);
            _export.Text = L.T("Exportar…"); _export.SetBounds(S(606), y, S(100), S(30)); _export.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            _export.Click += async (s, e) => await ExportAll();
            Controls.AddRange(new Control[] { hint, _search, _status, _list, _export });

            _clearClip.Tick += (s, e) =>
            {
                _clearClip.Stop();
                try { if (_copied != null && Clipboard.ContainsText() && Clipboard.GetText() == _copied) Clipboard.Clear(); } catch { }
                _copied = null;
            };
            Shown += async (s, e) =>
            {
                _status.Text = L.T("Lendo as senhas…");
                await Task.Run(() => Passwords.Refresh());
                _all = Passwords.Logins;
                UpdateStatus();
                Fill();
            };
            Passwords.ScreenOpen = true;
            FormClosed += (s, e) =>
            {
                // Fechou antes dos 45 s: a senha copiada sai da área de transferência agora.
                try { if (_copied != null && Clipboard.ContainsText() && Clipboard.GetText() == _copied) Clipboard.Clear(); } catch { }
                _copied = null;
                _clearClip.Dispose();
                Passwords.Release();
            };
        }

        SavedLogin Selected => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as SavedLogin : null;

        void UpdateStatus()
        {
            var fail = Passwords.FailingSince;
            if (fail.HasValue)
            {
                _status.ForeColor = Color.FromArgb(0xb0, 0x40, 0x00);
                _status.Text = L.T("O motor mudou a forma de guardar as senhas. Mostrando a cópia do Akauan: senhas salvas depois de ") +
                               fail.Value.ToString("d", L.Culture) + L.T(" não aparecem aqui.");
            }
            else
            {
                _status.ForeColor = SystemColors.GrayText;
                _status.Text = _all.Count + (_all.Count == 1 ? L.T(" senha salva") : L.T(" senhas salvas")) + L.T(". Exporte de vez em quando como cópia de segurança.");
            }
        }

        void Fill()
        {
            var q = _search.Text.Trim();
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var l in _all)
            {
                if (q.Length > 0 && l.Site.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 && l.User.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var it = new ListViewItem(new[] { l.Site, l.User, _unlocked ? l.Password : new string('•', 10) }) { Tag = l };
                _list.Items.Add(it);
            }
            _list.EndUpdate();
            if (_list.Items.Count == 0)
                _list.Items.Add(new ListViewItem(new[] { _all.Count == 0 ? L.T("Nenhuma senha salva ainda.") : L.T("Nada encontrado."), "", "" }) { ForeColor = SystemColors.GrayText });
            UpdateButtons();
        }

        void UpdateButtons()
        {
            bool has = Selected != null;
            _copyUser.Enabled = _copyPass.Enabled = _openSite.Enabled = _delete.Enabled = has;
            _show.Text = _unlocked ? L.T("Ocultar senhas") : L.T("Mostrar senhas");
            _export.Enabled = _all.Count > 0;
        }

        /// <summary>Uma confirmação do Windows vale até a janela fechar (como no Edge).</summary>
        async Task<bool> Unlock(string why)
        {
            if (_unlocked) return true;
            var r = await WindowsVerify.AskAsync(this, why);
            if (r == WindowsVerify.Result.Verified) { _unlocked = true; return true; }
            if (r == WindowsVerify.Result.Unavailable)
            {
                // Sem Windows Hello (PIN, digital ou rosto) configurado: o Windows não tem como confirmar.
                var ok = MessageBox.Show(this, L.T("O Windows não tem PIN, digital ou reconhecimento facial configurado, então não dá para ") +
                    L.T("confirmar que é você. Mostrar as senhas mesmo assim?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
                if (ok) _unlocked = true;
                return ok;
            }
            return false;
        }

        async Task ToggleShow()
        {
            if (_unlocked) { _unlocked = false; Fill(); return; }
            if (await Unlock(L.T("O Akauan quer mostrar as senhas salvas."))) Fill();
        }

        async Task CopyPassword()
        {
            var l = Selected;
            if (l == null) return;
            if (!await Unlock(L.T("O Akauan quer copiar uma senha salva."))) return;
            CopyText(l.Password, true);
            UpdateButtons();
            Fill();
        }

        /// <summary>
        /// Senha copiada com os avisos que o Windows entende: não vai para o histórico da área de transferência (Win+V) nem
        /// é enviada à nuvem para os seus outros aparelhos. Sem eles, apagar depois de 45 s não tirava a senha de lá.
        /// </summary>
        static DataObject Secret(string s)
        {
            var d = new DataObject();
            d.SetText(s);
            System.IO.MemoryStream No() => new System.IO.MemoryStream(new byte[4]); // DWORD 0
            d.SetData("ExcludeClipboardContentFromMonitorProcessing", false, No());
            d.SetData("CanIncludeInClipboardHistory", false, No());
            d.SetData("CanUploadToCloudClipboard", false, No());
            return d;
        }

        void CopyText(string s, bool secret)
        {
            if (string.IsNullOrEmpty(s)) return;
            try { if (secret) Clipboard.SetDataObject(Secret(s), true); else Clipboard.SetText(s); } catch { return; }
            if (secret)
            {
                _copied = s; // some da área de transferência depois de 45 s, se ninguém copiou outra coisa
                _clearClip.Stop(); _clearClip.Start();
            }
        }

        async Task DeleteSelected()
        {
            var l = Selected;
            if (l == null) return;
            if (MessageBox.Show(this, L.T("Apagar a senha de ") + l.User + L.T(" em ") + l.Site + L.T("?\n\nEla some daqui agora e do motor na próxima ") +
                    L.T("vez que o Akauan abrir. Não dá para desfazer."), Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            await Task.Run(() => Passwords.Delete(l));
            _all = Passwords.Logins;
            UpdateStatus();
            Fill();
        }

        async Task ExportAll()
        {
            if (!await Unlock(L.T("O Akauan quer exportar as senhas salvas."))) return;
            using (var d = new SaveFileDialog
            {
                Title = L.T("Exportar senhas"), FileName = L.T("Senhas do Akauan ") + DateTime.Now.ToString("yyyy-MM-dd") + ".csv",
                Filter = "Planilha CSV (*.csv)|*.csv", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    Passwords.Export(d.FileName, _all);
                    MessageBox.Show(this, L.T("Senhas exportadas.\n\nAtenção: o arquivo não é protegido. Guarde num lugar seguro (um pendrive, ") +
                        L.T("por exemplo) ou importe num gerenciador de senhas e apague-o depois."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex) { MessageBox.Show(this, L.T("Não deu para exportar: ") + ex.Message, Text); }
            }
            Fill();
        }
    }
}
