using System;
using System.Collections.Generic;
using System.IO;

namespace ASCOM.PLLDerot
{
    /// <summary>Journal texte dans Documents\ASCOM\Logs PLLDerot\, plus un tampon mémoire affiché dans la fenêtre d'état.</summary>
    public static class Log
    {
        private static readonly object sync = new object();
        private static readonly LinkedList<string> recent = new LinkedList<string>();
        private static string path;

        /// <summary>Écrit toujours (événements importants).</summary>
        public static void Write(string source, string message) { Append(source, message); }

        /// <summary>Écrit seulement si la trace détaillée est activée dans les réglages.</summary>
        public static void Trace(string source, string message)
        {
            if (Settings.Current.TraceEnabled) Append(source, message);
        }

        public static string[] Recent()
        {
            lock (sync) { var a = new string[recent.Count]; recent.CopyTo(a, 0); return a; }
        }

        private static void Append(string source, string message)
        {
            string line = DateTime.Now.ToString("HH:mm:ss.fff") + "  [" + source + "] " + message;
            lock (sync)
            {
                recent.AddLast(line);
                while (recent.Count > 300) recent.RemoveFirst();
                try
                {
                    if (path == null)
                    {
                        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ASCOM", "Logs PLLDerot");
                        Directory.CreateDirectory(dir);
                        path = Path.Combine(dir, "PLLDerot-" + DateTime.Now.ToString("yyyy-MM-dd_HHmmss") + ".log");
                    }
                    File.AppendAllText(path, line + Environment.NewLine);
                }
                catch { /* le journal ne doit jamais faire planter le driver */ }
            }
        }
    }
}
