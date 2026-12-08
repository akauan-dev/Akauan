// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Pluma
{
    /// <summary>
    /// Registro do Akauan como navegador no Windows (só para este usuário, sem administrador). O Windows não deixa
    /// programa nenhum se declarar padrão sozinho: o Akauan se apresenta na lista de navegadores e abre a tela
    /// "Aplicativos padrão", onde a pessoa escolhe. Nada disso roda em segundo plano.
    /// </summary>
    static class DefaultBrowser
    {
        /// <summary>Nome que o Windows mostra (lista de navegadores, "Abrir com").</summary>
        static string Name => Channel.Name;
        /// <summary>
        /// Chaves no registro: continuam com o nome interno (Pluma), para que o registro feito por versões antigas
        /// seja reconhecido e só atualizado (caminho do executável e nome mostrado), sem duplicar o navegador na lista.
        /// </summary>
        static string Key => Channel.DataName;
        static string ProgId => Channel.Test ? "PlumaTesteHTML" : "PlumaHTML";
        static string ClientKey => @"Software\Clients\StartMenuInternet\" + Key;
        static string CapKey => ClientKey + @"\Capabilities";
        static string ClassKey => @"Software\Classes\" + ProgId;

        static string Exe => Application.ExecutablePath;
        static string OpenCommand => "\"" + Exe + "\" \"%1\"";

        static readonly string[] Protocols = { "http", "https" };
        static readonly string[] Files = { ".htm", ".html", ".xhtml", ".shtml" };

        /// <summary>O Akauan já aparece na lista de navegadores do Windows? (Na versão da Loja, sempre: vem no pacote.)</summary>
        public static bool Registered()
        {
            if (Packaged.Yes) return true;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications"))
                    return k?.GetValue(Key) != null;
            }
            catch { return false; }
        }

        /// <summary>O Windows abre links com o Akauan? (a escolha fica em UserChoice, que só o Windows grava)</summary>
        public static bool IsDefault()
        {
            try
            {
                string choice;
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice"))
                    choice = k?.GetValue("ProgId") as string;
                if (string.IsNullOrEmpty(choice)) return false;
                if (!Packaged.Yes) return string.Equals(choice, ProgId, StringComparison.OrdinalIgnoreCase);
                // Pacote da Loja: o Windows inventa o nome ("AppX..."); quem ele é fica na identidade do aplicativo.
                using (var k = Registry.ClassesRoot.OpenSubKey(choice + @"\Application"))
                    return string.Equals(k?.GetValue("AppUserModelID") as string, Packaged.Aumid, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static bool Register()
        {
            if (Packaged.Yes) return true; // o manifesto do pacote já apresenta o Akauan como navegador
            try
            {
                var cu = Registry.CurrentUser;
                var icon = "\"" + Exe + "\",0";
                string desc = L.T("Navegador leve para Windows");

                using (var k = cu.CreateSubKey(ClassKey))
                {
                    k.SetValue("", L.T("Página da web do ") + Name);
                    k.SetValue("FriendlyTypeName", L.T("Página da web do ") + Name);
                    k.SetValue("URL Protocol", "");
                    using (var a = k.CreateSubKey("Application"))
                    {
                        a.SetValue("ApplicationName", Name);
                        a.SetValue("ApplicationDescription", desc);
                        a.SetValue("ApplicationIcon", icon);
                    }
                    using (var d = k.CreateSubKey("DefaultIcon")) d.SetValue("", icon);
                    using (var c = k.CreateSubKey(@"shell\open\command")) c.SetValue("", OpenCommand);
                }

                using (var k = cu.CreateSubKey(ClientKey))
                {
                    k.SetValue("", Name);
                    using (var d = k.CreateSubKey("DefaultIcon")) d.SetValue("", icon);
                    using (var c = k.CreateSubKey(@"shell\open\command")) c.SetValue("", "\"" + Exe + "\"");
                }
                using (var k = cu.CreateSubKey(CapKey))
                {
                    k.SetValue("ApplicationName", Name);
                    k.SetValue("ApplicationDescription", desc);
                    k.SetValue("ApplicationIcon", icon);
                    using (var s = k.CreateSubKey("StartMenu")) s.SetValue("StartMenuInternet", Key);
                    using (var u = k.CreateSubKey("URLAssociations")) foreach (var p in Protocols) u.SetValue(p, ProgId);
                    using (var f = k.CreateSubKey("FileAssociations")) foreach (var e in Files) f.SetValue(e, ProgId);
                }
                // As extensões passam a oferecer o Akauan em "Abrir com", sem tomar o lugar de ninguém.
                foreach (var e in Files)
                    using (var k = cu.CreateSubKey(@"Software\Classes\" + e + @"\OpenWithProgids"))
                        k.SetValue(ProgId, "");

                using (var k = cu.CreateSubKey(@"Software\RegisteredApplications"))
                    k.SetValue(Key, CapKey);

                Notify();
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("Registrar como navegador: " + ex.Message);
                return false;
            }
        }

        /// <summary>Tira o Akauan da lista de navegadores (para quem vai apagar a pasta do Akauan).</summary>
        public static void Unregister()
        {
            if (Packaged.Yes) return; // sai junto com o pacote, ao desinstalar
            try
            {
                var cu = Registry.CurrentUser;
                using (var k = cu.OpenSubKey(@"Software\RegisteredApplications", true))
                    if (k?.GetValue(Key) != null) k.DeleteValue(Key, false);
                foreach (var e in Files)
                    using (var k = cu.OpenSubKey(@"Software\Classes\" + e + @"\OpenWithProgids", true))
                        if (k?.GetValue(ProgId) != null) k.DeleteValue(ProgId, false);
                cu.DeleteSubKeyTree(ClientKey, false);
                cu.DeleteSubKeyTree(ClassKey, false);
                Notify();
            }
            catch (Exception ex) { Log.Write("Desfazer registro de navegador: " + ex.Message); }
        }

        /// <summary>
        /// Se o Akauan já estava registrado e a pasta mudou de lugar (ou chegou versão nova em outra pasta),
        /// aponta o registro para o executável atual. Só lê duas chaves quando não há nada a fazer.
        /// </summary>
        public static void RefreshIfMoved()
        {
            if (Packaged.Yes) return;
            try
            {
                if (!Registered()) return;
                string cmd, shown;
                using (var k = Registry.CurrentUser.OpenSubKey(ClassKey + @"\shell\open\command"))
                    cmd = k?.GetValue("") as string;
                using (var k = Registry.CurrentUser.OpenSubKey(CapKey))
                    shown = k?.GetValue("ApplicationName") as string;
                // Caminho novo, ou registro feito quando o navegador ainda se chamava Pluma: refaz com o nome de agora.
                if (!string.Equals(cmd, OpenCommand, StringComparison.OrdinalIgnoreCase) || shown != Name) Register();
            }
            catch { }
        }

        /// <summary>Abre a tela de aplicativos padrão do Windows, já na página do Akauan quando o Windows permite.</summary>
        public static void OpenWindowsSettings()
        {
            // Windows 11 (22H2 em diante) abre direto a página do aplicativo; o Windows 10 ignora o parâmetro
            // e abre a lista geral, onde se escolhe o "Navegador da Web".
            if (Packaged.Yes)
            {
                Packaged.OpenSettings("ms-settings:defaultapps?registeredAUMID=" + Uri.EscapeDataString(Packaged.Aumid), "ms-settings:defaultapps");
                return;
            }
            var uri = "ms-settings:defaultapps?registeredAppUser=" + Uri.EscapeDataString(Key);
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
            catch
            {
                try { Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true }); }
                catch (Exception ex) { Log.Write("Abrir aplicativos padrão: " + ex.Message); }
            }
        }

        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        static void Notify()
        {
            try { SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0 /* SHCNF_IDLIST */, IntPtr.Zero, IntPtr.Zero); }
            catch { }
        }
    }
}
