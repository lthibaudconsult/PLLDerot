using System;
using System.Globalization;
using ASCOM.Utilities;

namespace ASCOM.PLLDerot
{
    /// <summary>Réglages persistants, stockés dans le Profile ASCOM du Rotator.</summary>
    public class Settings
    {
        public const string ProfileProgId = "ASCOM.PLLDerot.Rotator";

        // Règle anti-arrachement des câbles : CODÉE EN DUR, non modifiable par l'utilisateur.
        // Dès que l'ARCO a parcouru 180° depuis sa position initiale, il y retourne.
        public const double HardTravelLimitDeg = 180.0;
        // Butée logicielle absolue de l'ARCO (le firmware est limité à ±180° mécaniques).
        public const double HardAbsoluteLimitDeg = 179.5;

        public string ComPort = "";
        public string Pwi4Url = "http://127.0.0.1:8220";
        public bool DerotationEnabled = false;   // coché = démarre tout seul dès que la monture suit
        public bool ReverseDerotation = false;   // inverse le sens de la dérotation
        public int LoopPeriodMs = 1000;          // période de la boucle (PLAY : 1 s)
        public double Kp = 0.35;                 // gain proportionnel (arcsec/s par arcsec d'erreur)
        public double Ki = 0.02;                 // gain intégral
        public double MaxSpeedArcsecPerSec = 200; // vitesse max ARCO utilisée par PLAY
        public double ResetErrorArcsec = 600;    // au-delà, on réinitialise la référence (PLAY : 180")
        public bool TraceEnabled = false;
        public bool UnwindBetweenFrames = true;  // le retour 180° attend le signal "Fin de pose" de NINA (limite dure conservée)
        public int MaxExposureSec = 300;         // pose la plus longue de la séquence, sert à anticiper la limite

        private static Settings current;
        private static readonly object sync = new object();

        public static Settings Current
        {
            get { lock (sync) { return current ?? (current = Load()); } }
        }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                using (var p = new Profile { DeviceType = "Rotator" })
                {
                    if (!p.IsRegistered(ProfileProgId)) return s;
                    s.ComPort = p.GetValue(ProfileProgId, "ComPort", "", s.ComPort);
                    s.Pwi4Url = p.GetValue(ProfileProgId, "Pwi4Url", "", s.Pwi4Url);
                    s.DerotationEnabled = Bool(p.GetValue(ProfileProgId, "DerotationEnabled", "", s.DerotationEnabled.ToString()));
                    s.ReverseDerotation = Bool(p.GetValue(ProfileProgId, "ReverseDerotation", "", s.ReverseDerotation.ToString()));
                    s.LoopPeriodMs = (int)Num(p.GetValue(ProfileProgId, "LoopPeriodMs", "", s.LoopPeriodMs.ToString()), s.LoopPeriodMs);
                    s.Kp = Num(p.GetValue(ProfileProgId, "Kp", "", D(s.Kp)), s.Kp);
                    s.Ki = Num(p.GetValue(ProfileProgId, "Ki", "", D(s.Ki)), s.Ki);
                    s.MaxSpeedArcsecPerSec = Num(p.GetValue(ProfileProgId, "MaxSpeed", "", D(s.MaxSpeedArcsecPerSec)), s.MaxSpeedArcsecPerSec);
                    s.ResetErrorArcsec = Num(p.GetValue(ProfileProgId, "ResetErrorArcsec", "", D(s.ResetErrorArcsec)), s.ResetErrorArcsec);
                    s.TraceEnabled = Bool(p.GetValue(ProfileProgId, "Trace", "", s.TraceEnabled.ToString()));
                    s.UnwindBetweenFrames = Bool(p.GetValue(ProfileProgId, "UnwindBetweenFrames", "", s.UnwindBetweenFrames.ToString()));
                    s.MaxExposureSec = (int)Num(p.GetValue(ProfileProgId, "MaxExposureSec", "", s.MaxExposureSec.ToString()), s.MaxExposureSec);
                }
            }
            catch (Exception ex) { Log.Write("Settings", "lecture du profil impossible: " + ex.Message); }
            s.Sanitize();
            return s;
        }

        public void Save()
        {
            Sanitize();
            try
            {
                using (var p = new Profile { DeviceType = "Rotator" })
                {
                    p.WriteValue(ProfileProgId, "ComPort", ComPort);
                    p.WriteValue(ProfileProgId, "Pwi4Url", Pwi4Url);
                    p.WriteValue(ProfileProgId, "DerotationEnabled", DerotationEnabled.ToString());
                    p.WriteValue(ProfileProgId, "ReverseDerotation", ReverseDerotation.ToString());
                    p.WriteValue(ProfileProgId, "LoopPeriodMs", LoopPeriodMs.ToString());
                    p.WriteValue(ProfileProgId, "Kp", D(Kp));
                    p.WriteValue(ProfileProgId, "Ki", D(Ki));
                    p.WriteValue(ProfileProgId, "MaxSpeed", D(MaxSpeedArcsecPerSec));
                    p.WriteValue(ProfileProgId, "ResetErrorArcsec", D(ResetErrorArcsec));
                    p.WriteValue(ProfileProgId, "Trace", TraceEnabled.ToString());
                    p.WriteValue(ProfileProgId, "UnwindBetweenFrames", UnwindBetweenFrames.ToString());
                    p.WriteValue(ProfileProgId, "MaxExposureSec", MaxExposureSec.ToString());
                }
            }
            catch (Exception ex) { Log.Write("Settings", "écriture du profil impossible: " + ex.Message); }
            lock (sync) { current = this; }
        }

        private void Sanitize()
        {
            if (LoopPeriodMs < 250) LoopPeriodMs = 250;
            if (LoopPeriodMs > 5000) LoopPeriodMs = 5000;
            if (MaxSpeedArcsecPerSec <= 0 || MaxSpeedArcsecPerSec > 200) MaxSpeedArcsecPerSec = 200;
            if (ResetErrorArcsec < 60) ResetErrorArcsec = 60;
            if (MaxExposureSec < 1) MaxExposureSec = 1;
            if (MaxExposureSec > 3600) MaxExposureSec = 3600;
            if (Kp < 0) Kp = 0;
            if (Ki < 0) Ki = 0;
            if (string.IsNullOrWhiteSpace(Pwi4Url)) Pwi4Url = "http://127.0.0.1:8220";
            Pwi4Url = Pwi4Url.Trim().TrimEnd('/');
        }

        public Settings Clone() { return (Settings)MemberwiseClone(); }

        private static string D(double v) { return v.ToString("R", CultureInfo.InvariantCulture); }
        private static bool Bool(string s) { bool b; return bool.TryParse(s, out b) && b; }
        private static double Num(string s, double def)
        {
            double v;
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : def;
        }
    }
}
