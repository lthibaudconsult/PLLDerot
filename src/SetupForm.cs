using System;
using System.Drawing;
using System.Globalization;
using System.IO.Ports;
using System.Linq;
using System.Windows.Forms;

namespace ASCOM.PLLDerot
{
    /// <summary>Fenêtre de réglages (bouton "Properties"/"Réglages" dans NINA ou le sélecteur ASCOM).</summary>
    public class SetupForm : Form
    {
        private readonly ComboBox cbPort = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = 140 };
        private readonly TextBox tbPwi = new TextBox { Width = 260 };
        private readonly CheckBox chkEnable = new CheckBox { AutoSize = true, Text = "Activer la dérotation (démarre automatiquement dès que la monture suit)" };
        private readonly CheckBox chkReverse = new CheckBox { AutoSize = true, Text = "Inverser le sens de la dérotation" };
        private readonly CheckBox chkTrace = new CheckBox { AutoSize = true, Text = "Journal détaillé (Documents\\ASCOM\\Logs PLLDerot)" };
        private readonly NumericUpDown nPeriod = Num(250, 5000, 0, 50);
        private readonly NumericUpDown nKp = Num(0, 5, 3, 0.05m);
        private readonly NumericUpDown nKi = Num(0, 1, 3, 0.005m);
        private readonly NumericUpDown nMax = Num(10, 200, 0, 10);
        private readonly NumericUpDown nReset = Num(60, 7200, 0, 30);
        private readonly CheckBox chkBetween = new CheckBox { AutoSize = true, Text = "Retour anti-câble entre deux poses (signal « Fin de pose » envoyé par NINA)" };
        private readonly NumericUpDown nMaxExp = Num(1, 3600, 0, 30);
        private readonly NumericUpDown nBacklash = Num(0, 10000, 0, 10);
        private readonly CheckBox chkDark = new CheckBox { AutoSize = true, Text = "Mode nuit : éteindre les LEDs de l'ESATTO" };
        private readonly Label lblFoc = new Label { AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Color.DimGray };
        private int loadedBacklash = -1;
        private bool loadedDark;
        private bool focuserReadOk;
        private readonly TextBox tbTest = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Width = 520, Height = 120, Font = new Font(FontFamily.GenericMonospace, 8.5f) };

        public static void ShowModal()
        {
            using (var f = new SetupForm()) f.ShowDialog();
        }

        public SetupForm()
        {
            Text = "PLLDerot — réglages ESATTO / ARCO / dérotation";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(10);

            var root = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
            Controls.Add(root);

            // --- Connexion
            var gConn = Group("Connexion");
            var tConn = Grid();
            cbPort.Items.AddRange(SerialPort.GetPortNames().OrderBy(x => x).Cast<object>().ToArray());
            tConn.Controls.Add(Lbl("Port COM de l'ESATTO"), 0, 0); tConn.Controls.Add(cbPort, 1, 0);
            tConn.Controls.Add(Lbl("Adresse API PWI4"), 0, 1); tConn.Controls.Add(tbPwi, 1, 1);
            var btnTest = new Button { Text = "Tester PWI4", AutoSize = true };
            btnTest.Click += (s, e) => TestPwi4();
            tConn.Controls.Add(btnTest, 1, 2);
            gConn.Controls.Add(tConn);
            root.Controls.Add(gConn);

            // --- Dérotation
            var gDer = Group("Dérotation");
            var fDer = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Location = new Point(10, 22) };
            fDer.Controls.Add(chkEnable);
            fDer.Controls.Add(chkReverse);
            fDer.Controls.Add(chkBetween);
            var pExp = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
            pExp.Controls.Add(Lbl("Durée de la pose la plus longue (s)"));
            pExp.Controls.Add(nMaxExp);
            fDer.Controls.Add(pExp);
            fDer.Controls.Add(new Label
            {
                AutoSize = true,
                MaximumSize = new Size(520, 0),
                ForeColor = Color.DimGray,
                Text = "Dans la séquence NINA, ajoutez après chaque pose « Set Switch Value » → « Fin de pose » = 1. Le driver anticipe " +
                       "la limite pour que la pose en cours se termine, puis fait le retour à ce signal : NINA attend la fin du retour avant la pose suivante."
            });
            fDer.Controls.Add(new Label
            {
                AutoSize = true,
                MaximumSize = new Size(520, 0),
                ForeColor = Color.DarkRed,
                Text = "Sécurité câbles (non modifiable) : après 180° de rotation depuis la position initiale, ou à l'approche des ±180° " +
                       "mécaniques, l'ARCO s'arrête et revient à sa position initiale, même en pleine pose. Avec le retour entre deux poses " +
                       "bien configuré, cette limite dure ne devrait jamais être atteinte."
            });
            gDer.Controls.Add(fDer);
            root.Controls.Add(gDer);

            // --- Focuser (réglages enregistrés dans l'ESATTO lui-même)
            var gFoc = Group("Focuser ESATTO (réglages stockés dans l'ESATTO)");
            var tFoc = Grid();
            tFoc.Controls.Add(Lbl("Backlash (pas)"), 0, 0); tFoc.Controls.Add(nBacklash, 1, 0);
            tFoc.Controls.Add(chkDark, 0, 1); tFoc.SetColumnSpan(chkDark, 2);
            tFoc.Controls.Add(lblFoc, 0, 2); tFoc.SetColumnSpan(lblFoc, 2);
            gFoc.Controls.Add(tFoc);
            root.Controls.Add(gFoc);

            // --- Avancé
            var gAdv = Group("Réglages avancés de l'asservissement");
            var tAdv = Grid();
            tAdv.Controls.Add(Lbl("Période de la boucle (ms)"), 0, 0); tAdv.Controls.Add(nPeriod, 1, 0);
            tAdv.Controls.Add(Lbl("Gain proportionnel Kp"), 0, 1); tAdv.Controls.Add(nKp, 1, 1);
            tAdv.Controls.Add(Lbl("Gain intégral Ki"), 0, 2); tAdv.Controls.Add(nKi, 1, 2);
            tAdv.Controls.Add(Lbl("Vitesse max ARCO (arcsec/s, PLAY : 200)"), 0, 3); tAdv.Controls.Add(nMax, 1, 3);
            tAdv.Controls.Add(Lbl("Erreur de réinitialisation (arcsec)"), 0, 4); tAdv.Controls.Add(nReset, 1, 4);
            tAdv.Controls.Add(chkTrace, 0, 5); tAdv.SetColumnSpan(chkTrace, 2);
            gAdv.Controls.Add(tAdv);
            root.Controls.Add(gAdv);

            root.Controls.Add(tbTest);

            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Width = 520 };
            var ok = new Button { Text = "Enregistrer", AutoSize = true, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Annuler", AutoSize = true, DialogResult = DialogResult.Cancel };
            ok.Click += (s, e) => SaveSettings();
            buttons.Controls.Add(cancel); buttons.Controls.Add(ok);
            root.Controls.Add(buttons);
            AcceptButton = ok; CancelButton = cancel;

            LoadSettings();
        }

        private void LoadSettings()
        {
            var s = Settings.Current;
            cbPort.Text = s.ComPort;
            tbPwi.Text = s.Pwi4Url;
            chkEnable.Checked = s.DerotationEnabled;
            chkReverse.Checked = s.ReverseDerotation;
            chkTrace.Checked = s.TraceEnabled;
            chkBetween.Checked = s.UnwindBetweenFrames;
            nMaxExp.Value = Clamp(nMaxExp, s.MaxExposureSec);
            nPeriod.Value = Clamp(nPeriod, s.LoopPeriodMs);
            nKp.Value = Clamp(nKp, s.Kp);
            nKi.Value = Clamp(nKi, s.Ki);
            nMax.Value = Clamp(nMax, s.MaxSpeedArcsecPerSec);
            nReset.Value = Clamp(nReset, s.ResetErrorArcsec);
            if (Hub.Link.IsOpen) { cbPort.Enabled = false; cbPort.Text = s.ComPort + " (connecté)"; }
            LoadFocuserSettings();
        }

        private void LoadFocuserSettings()
        {
            focuserReadOk = false;
            if (Hub.Link.IsOpen)
            {
                try
                {
                    loadedBacklash = Hub.Link.GetBacklash();
                    loadedDark = Hub.Link.GetDarkMode();
                    nBacklash.Value = Clamp(nBacklash, loadedBacklash);
                    chkDark.Checked = loadedDark;
                    focuserReadOk = true;
                    lblFoc.Text = "Valeurs lues dans l'ESATTO. La compensation de température se pilote depuis NINA (TempComp) si elle a été calibrée dans PLAY.";
                }
                catch (Exception ex) { lblFoc.Text = "Lecture impossible : " + ex.Message; }
            }
            else lblFoc.Text = "Connectez le focuser ou le rotateur dans NINA pour lire et modifier ces réglages.";
            nBacklash.Enabled = chkDark.Enabled = focuserReadOk;
        }

        private void SaveSettings()
        {
            var s = Settings.Current.Clone();
            if (cbPort.Enabled) s.ComPort = cbPort.Text.Trim();
            s.Pwi4Url = tbPwi.Text.Trim();
            s.DerotationEnabled = chkEnable.Checked;
            s.ReverseDerotation = chkReverse.Checked;
            s.TraceEnabled = chkTrace.Checked;
            s.UnwindBetweenFrames = chkBetween.Checked;
            s.MaxExposureSec = (int)nMaxExp.Value;
            s.LoopPeriodMs = (int)nPeriod.Value;
            s.Kp = (double)nKp.Value;
            s.Ki = (double)nKi.Value;
            s.MaxSpeedArcsecPerSec = (double)nMax.Value;
            s.ResetErrorArcsec = (double)nReset.Value;
            s.Save();

            if (focuserReadOk && Hub.Link.IsOpen)
            {
                try
                {
                    if ((int)nBacklash.Value != loadedBacklash) { Hub.Link.SetBacklash((int)nBacklash.Value); Log.Write("focuser", "backlash = " + nBacklash.Value); }
                    if (chkDark.Checked != loadedDark) { Hub.Link.SetDarkMode(chkDark.Checked); Log.Write("focuser", "mode nuit = " + chkDark.Checked); }
                }
                catch (Exception ex) { MessageBox.Show("Réglages ESATTO non appliqués : " + ex.Message, "PLLDerot"); }
            }
        }

        private void TestPwi4()
        {
            try
            {
                var m = new Pwi4Client(tbPwi.Text.Trim()).Read();
                double lmst = !double.IsNaN(m.LmstHours) ? m.LmstHours : Astro.LmstHours(DateTime.UtcNow, m.LongitudeDeg);
                string q = m.HasEquatorial && m.HasSite
                    ? Astro.ParallacticAngleDeg(m.RaHours, m.DecDeg, lmst, m.LatitudeDeg).ToString("0.000", CultureInfo.InvariantCulture) + "°"
                    : "n/a";
                tbTest.Text =
                    "PWI4 OK (" + m.Raw.Count + " valeurs)\r\n" +
                    "Monture connectée : " + m.IsConnected + "   Suivi : " + m.IsTracking + "   Pointage : " + m.IsSlewing + "\r\n" +
                    "RA " + F(m.RaHours) + " h   Dec " + F(m.DecDeg) + "°   Alt " + F(m.AltDeg) + "°   Az " + F(m.AzDeg) + "°\r\n" +
                    "Latitude " + F(m.LatitudeDeg) + "°   Longitude " + F(m.LongitudeDeg) + "°   LMST " + F(lmst) + " h\r\n" +
                    "Angle parallactique : " + q + "\r\n" +
                    "Clés mount.* reçues : " + string.Join(", ", m.Raw.Keys.Where(k => k.StartsWith("mount.") && !k.Contains(".axis")).Take(30));
            }
            catch (Exception ex)
            {
                tbTest.Text = "Échec : " + ex.Message + "\r\nVérifiez que PWI4 est lancé et que son serveur HTTP est actif (port 8220 par défaut).";
            }
        }

        private static string F(double v) { return double.IsNaN(v) ? "?" : v.ToString("0.0000", CultureInfo.InvariantCulture); }

        private static GroupBox Group(string text) { return new GroupBox { Text = text, AutoSize = true, Padding = new Padding(8), MinimumSize = new Size(540, 0) }; }
        private static TableLayoutPanel Grid() { return new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Location = new Point(10, 22) }; }
        private static Label Lbl(string t) { return new Label { Text = t, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 6, 0, 0) }; }

        private static NumericUpDown Num(decimal min, decimal max, int decimals, decimal step)
        {
            return new NumericUpDown { Minimum = min, Maximum = max, DecimalPlaces = decimals, Increment = step, Width = 100 };
        }

        private static decimal Clamp(NumericUpDown n, double v)
        {
            decimal d = (decimal)v;
            return Math.Max(n.Minimum, Math.Min(n.Maximum, d));
        }
    }
}
