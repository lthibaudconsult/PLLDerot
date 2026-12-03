using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ASCOM.PLLDerot
{
    /// <summary>Fenêtre du serveur : état en direct de la dérotation et dernières lignes du journal.</summary>
    public class StatusForm : Form
    {
        private readonly Label lbl = new Label { AutoSize = false, Dock = DockStyle.Top, Height = 150, Font = new Font(FontFamily.GenericMonospace, 9f), Padding = new Padding(6) };
        private readonly TextBox log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font(FontFamily.GenericMonospace, 8.5f) };
        private readonly Timer timer = new Timer { Interval = 1000 };
        private string lastLine = null;

        public StatusForm()
        {
            Text = "PLLDerot — serveur ASCOM ESATTO / ARCO";
            Size = new Size(760, 480);
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34 };
            var setup = new Button { Text = "Réglages…", AutoSize = true };
            setup.Click += (s, e) => SetupForm.ShowModal();
            var toggle = new Button { Text = "Activer / désactiver la dérotation", AutoSize = true };
            toggle.Click += (s, e) => SwitchState.SetEnabled(!Settings.Current.DerotationEnabled);
            bar.Controls.Add(setup);
            bar.Controls.Add(toggle);
            Controls.Add(log);
            Controls.Add(lbl);
            Controls.Add(bar);
            timer.Tick += (s, e) => Refresh2();
            timer.Start();
            Refresh2();
        }

        private void Refresh2()
        {
            var e = Hub.Engine;
            var s = Settings.Current;
            var ci = CultureInfo.InvariantCulture;
            string mount = e.LastMount == null ? "?" :
                string.Format(ci, "suivi={0} pointage={1} Alt={2:0.0}° Az={3:0.0}°", e.LastMount.IsTracking, e.LastMount.IsSlewing, e.LastMount.AltDeg, e.LastMount.AzDeg);
            string arco = e.LastArco == null ? "?" :
                string.Format(ci, "position={0:0.000}° mécanique={1:0.000}° moteur={2}", e.LastArco.PositionDeg, e.LastArco.MechanicalDeg, e.LastArco.Mst);
            lbl.Text =
                "Port " + (Hub.Link.IsOpen ? Hub.Link.PortName + " ouvert" : "fermé") + "   " + (Hub.ModelName ?? "") + " fw " + (Hub.Firmware ?? "") +
                "   Focuser:" + (Hub.FocuserConnected ? "oui" : "non") + "  Rotator:" + (Hub.RotatorConnected ? "oui" : "non") + "\r\n" +
                "Dérotation " + (s.DerotationEnabled ? "ACTIVÉE" : "désactivée") + (s.ReverseDerotation ? " (sens inversé)" : "") + "  —  mode " + e.Mode + "\r\n" +
                "État : " + e.Status +
                (e.UnwindPending ? string.Format(ci, "   — RETOUR ANTI-CÂBLE EN ATTENTE de « Fin de pose » (reste {0:0.0}°)", e.RemainingDeg) : "") + "\r\n" +
                "Monture : " + mount + "\r\n" +
                "ARCO : " + arco + "\r\n" +
                string.Format(ci, "Erreur {0:0.0}\"   Vitesse {1:0.00}\"/s   Course {2:0.00}° / ±180°   Position initiale {3}   Retours anti-câble : {4}",
                    e.ErrorArcsec, e.SpeedArcsecPerSec, e.TravelDeg,
                    e.InitialMechanicalDeg.HasValue ? e.InitialMechanicalDeg.Value.ToString("0.00", ci) + "°" : "—", e.UnwindCount);

            string[] lines = Log.Recent();
            string last = lines.Length > 0 ? lines[lines.Length - 1] : "";
            if (last != lastLine)
            {
                lastLine = last;
                log.Lines = lines;
                log.SelectionStart = log.TextLength;
                log.ScrollToCaret();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (Hub.FocuserConnected || Hub.RotatorConnected)
            {
                var r = MessageBox.Show("Des applications (NINA…) sont encore connectées. Fermer quand même le serveur ?", "PLLDerot", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (r != DialogResult.Yes) { e.Cancel = true; return; }
            }
            base.OnFormClosing(e);
        }
    }
}
