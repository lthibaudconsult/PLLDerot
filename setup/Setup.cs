// Installateur autonome du driver PLLDerot : contient les fichiers du driver en ressources,
// les copie dans Common Files\ASCOM\Rotator\PLLDerot, enregistre le driver et l'ajoute à "Applications installées".
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Win32;

static class Setup
{
    const string Version = "1.0";
    const string ProductName = "PLLDerot — driver ASCOM ESATTO + ARCO (dérotation)";
    const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PLLDerot";
    const string Prefix = "payload/";
    static readonly string Dest = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86), @"ASCOM\Rotator\PLLDerot");
    static readonly string ServerExe = Path.Combine(Dest, "ASCOM.PLLDerot.exe");
    static readonly string UninstallerExe = Path.Combine(Dest, "PLLDerot-Uninstall.exe");

    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        bool uninstall = args.Any(a => a.TrimStart('-', '/').Equals("uninstall", StringComparison.OrdinalIgnoreCase));
        bool quiet = args.Any(a => a.TrimStart('-', '/').Equals("quiet", StringComparison.OrdinalIgnoreCase));
        try
        {
            if (uninstall)
            {
                if (!quiet && Ask("Désinstaller " + ProductName + " ?") != DialogResult.Yes) return 0;
                if (!CloseRunning(quiet)) return 1;
                Uninstall();
                if (!quiet) Info("Le driver PLLDerot a été désinstallé.");
            }
            else
            {
                if (!quiet && Ask("Installer " + ProductName + " v" + Version + " ?\n\nDossier : " + Dest +
                                  "\n\nLe driver apparaîtra dans NINA comme Focuser « PLLDerot ESATTO », Rotator « PLLDerot ARCO » et Switch « PLLDerot Contrôle dérotation ».") != DialogResult.Yes) return 0;
                if (!AscomPlatformInstalled())
                {
                    Error("ASCOM Platform n'est pas installée. Installez-la depuis ascom-standards.org puis relancez l'installation.");
                    return 1;
                }
                if (!CloseRunning(quiet)) return 1;
                Install();
                if (!quiet) Info("Installation terminée.\n\nDans NINA : Équipement → Rotator → « PLLDerot ARCO » → bouton Réglages pour choisir le port COM et l'adresse PWI4.\n\n" +
                                 "Pensez à ne plus utiliser le driver PrimaLuceLab en même temps (même port COM).");
            }
            return 0;
        }
        catch (Exception ex)
        {
            Error("Échec : " + ex.Message);
            return 1;
        }
    }

    static void Install()
    {
        // Si une version est déjà installée, on la désenregistre d'abord.
        if (File.Exists(ServerExe)) RunServer("/unregister");

        Directory.CreateDirectory(Dest);
        var asm = Assembly.GetExecutingAssembly();
        int n = 0;
        foreach (string res in asm.GetManifestResourceNames().Where(r => r.StartsWith(Prefix)))
        {
            string target = Path.Combine(Dest, res.Substring(Prefix.Length));
            using (Stream s = asm.GetManifestResourceStream(res))
            using (FileStream f = File.Create(target))
                s.CopyTo(f);
            n++;
        }
        if (n == 0 || !File.Exists(ServerExe)) throw new Exception("installateur incomplet (aucun fichier embarqué)");

        // Copie de l'installateur pour servir de désinstalleur.
        string self = Assembly.GetExecutingAssembly().Location;
        if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(UninstallerExe), StringComparison.OrdinalIgnoreCase))
            File.Copy(self, UninstallerExe, true);

        int code = RunServer("/register");
        if (code != 0) throw new Exception("l'enregistrement COM/ASCOM a échoué (code " + code + ")");

        using (RegistryKey k = Registry.LocalMachine.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", "PLLDerot (driver ASCOM ESATTO + ARCO dérotation)");
            k.SetValue("DisplayVersion", Version);
            k.SetValue("Publisher", "PLLDerot");
            k.SetValue("InstallLocation", Dest);
            k.SetValue("DisplayIcon", ServerExe);
            k.SetValue("UninstallString", "\"" + UninstallerExe + "\" /uninstall");
            k.SetValue("QuietUninstallString", "\"" + UninstallerExe + "\" /uninstall /quiet");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            k.SetValue("EstimatedSize", (int)(Directory.GetFiles(Dest).Sum(f => new FileInfo(f).Length) / 1024), RegistryValueKind.DWord);
        }
    }

    static void Uninstall()
    {
        if (File.Exists(ServerExe)) RunServer("/unregister");
        Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false);
        string self = Path.GetFullPath(Assembly.GetExecutingAssembly().Location);
        foreach (string f in Directory.Exists(Dest) ? Directory.GetFiles(Dest) : new string[0])
            if (!string.Equals(Path.GetFullPath(f), self, StringComparison.OrdinalIgnoreCase))
                try { File.Delete(f); } catch { }
        // Le désinstalleur ne peut pas s'effacer lui-même : suppression différée du dossier.
        Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"" + Dest + "\"")
        { CreateNoWindow = true, UseShellExecute = false });
    }

    static int RunServer(string arg)
    {
        var p = Process.Start(new ProcessStartInfo(ServerExe, arg + " /silent") { UseShellExecute = false });
        p.WaitForExit(60000);
        return p.HasExited ? p.ExitCode : -1;
    }

    static bool CloseRunning(bool quiet)
    {
        var nina = Process.GetProcessesByName("NINA");
        if (nina.Length > 0)
        {
            if (quiet) return false;
            Error("NINA est ouvert. Fermez NINA puis relancez.");
            return false;
        }
        foreach (var p in Process.GetProcessesByName("ASCOM.PLLDerot"))
            try { p.Kill(); p.WaitForExit(5000); } catch { }
        return true;
    }

    static bool AscomPlatformInstalled()
    {
        using (var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32).OpenSubKey(@"SOFTWARE\ASCOM\Platform"))
            return k != null;
    }

    static DialogResult Ask(string m) { return MessageBox.Show(m, "Installation PLLDerot", MessageBoxButtons.YesNo, MessageBoxIcon.Question); }
    static void Info(string m) { MessageBox.Show(m, "Installation PLLDerot", MessageBoxButtons.OK, MessageBoxIcon.Information); }
    static void Error(string m) { MessageBox.Show(m, "Installation PLLDerot", MessageBoxButtons.OK, MessageBoxIcon.Error); }
}
