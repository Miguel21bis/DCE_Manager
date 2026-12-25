using System;
using System.IO;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using NLua;
using System.Diagnostics;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    static class Program
    {
        // Icône de l'exe, gardée en vie pendant toute la session (WinForms la réutilise pour chaque fenêtre)
        private static Icon _appIcon;

        /// <summary>
        /// Point d'entrée principal de l'application.
        /// Retourne un code de sortie : utile seulement pour le mode "admin ponctuel"
        /// (--dcs-patch...), 0 dans tous les autres cas.
        /// </summary>
        [STAThread]
        static int Main(string[] args)
        {
            // Mode "admin ponctuel" : DCE_Manager normal relance son propre exe en administrateur
            // pour modifier MissionScripting.lua (voir DcsPatcher.RelaunchElevated).
            // On fait le travail et on sort tout de suite : aucune fenêtre, aucune autre init.
            int adminExitCode;
            if (DcsPatcher.RunCli(args, out adminExitCode))
                return adminExitCode;

            // Empêche une exception non gérée sur le thread UI de tuer l'appli sans prévenir :
            // on l'intercepte et on montre notre propre fenêtre (texte copiable), l'utilisateur
            // peut continuer à utiliser DCE_Manager si le reste de l'appli n'est pas affecté.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
            {
                FormUtils.LogRegister("Unhandled UI exception: " + e.Exception);
                ErrorDialogForm.Show("An unexpected error occurred. You can copy the details below and report them.", e.Exception);
            };

            // Filet de sécurité pour les exceptions hors thread UI (rare ici, mais au moins on
            // log et on prévient avant que le process ne s'arrête).
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                var ex = e.ExceptionObject as Exception;
                FormUtils.LogRegister("Unhandled non-UI exception (terminating=" + e.IsTerminating + "): " + ex);
                if (ex != null)
                    ErrorDialogForm.Show("A critical error occurred and DCE_Manager may need to close.", ex);
            };

            // Limiter l'utilisation de la mémoire à 1 Go
            //System.GC.TrySetMemoryLimit(1024 * 1024 * 1024);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Logo DCE sur TOUTES les fenêtres (à faire avant la création de la première Form)
            SetDefaultFormIcon();

            // Mode debriefing appelé par EventsTracker.lua en fin de mission.
            // Si DCE_Manager est déjà ouvert, c'est lui qui s'en charge et on ressort.
            string debriefCampaign;
            if (DebriefCli.IsRequested(out debriefCampaign))
            {
                // LOG DEBRIEF (temporaire) : prouve que DCS a bien lancé DCE_Manager, et avec quoi.
                //FormUtils.LogRegister("Program | lancé en mode debrief | PID " + Process.GetCurrentProcess().Id +
                //    " | ligne de commande : " + Environment.CommandLine);
                //FormUtils.LogRegister("Program | dossier courant : " + Environment.CurrentDirectory);

                if (!DebriefCli.SendToRunningInstance(debriefCampaign))
                {
                    //FormUtils.LogRegister("Program | aucune instance ouverte : debriefing en mode autonome");
                    DebriefCli.Run(debriefCampaign);
                }

                return 0;
            }


            // Surveillance de la mémoire toutes les 30 secondes
            System.Threading.Timer memoryCheckTimer = new System.Threading.Timer(_ =>
            {
                long memoryUsed = Process.GetCurrentProcess().WorkingSet64;
                long memoryLimit = 1024L * 1024L * 1024L; // 1 Go

                if (memoryUsed > memoryLimit)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    Console.WriteLine("Mémoire nettoyée, utilisation actuelle : " + (memoryUsed / (1024 * 1024)) + " Mo");
                }
            }, null, 0, 30000);

            Application.Run(new DCE_Manager.Main_Form());

            return 0;
        }

        // Remplace l'icône WinForms d'origine par celle de l'exe, pour toutes les Forms qui n'ont pas leur propre icône
        // (les fenêtres construites en code, les dialogues, la carte...). WinForms garde l'icône par défaut dans un champ privé
        // statique de Form : on le remplace une seule fois, au démarrage.
        // Sans risque : si le champ n'est pas trouvé (autre version de .NET), on garde simplement l'icône d'origine.
        private static void SetDefaultFormIcon()
        {
            try
            {
                _appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (_appIcon == null) return;

                foreach (string name in new[] { "defaultIcon", "s_defaultIcon" })
                {
                    FieldInfo f = typeof(Form).GetField(name, BindingFlags.NonPublic | BindingFlags.Static);
                    if (f != null && f.FieldType == typeof(Icon))
                    {
                        f.SetValue(null, _appIcon);
                        return;
                    }
                }
                FormUtils.LogRegister("Program | icône par défaut : champ de Form introuvable (icône d'origine gardée)");
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("Program | icône par défaut : " + ex.Message);
            }
        }

    }
}
