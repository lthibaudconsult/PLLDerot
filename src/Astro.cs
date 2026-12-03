using System;

namespace ASCOM.PLLDerot
{
    public static class Astro
    {
        private const double D2R = Math.PI / 180.0;
        private const double R2D = 180.0 / Math.PI;

        /// <summary>Temps sidéral moyen de Greenwich (heures), formule IAU 1982.</summary>
        public static double GmstHours(DateTime utc)
        {
            double jd = ToJulian(utc);
            double t = (jd - 2451545.0) / 36525.0;
            double gmstDeg = 280.46061837 + 360.98564736629 * (jd - 2451545.0) + 0.000387933 * t * t - t * t * t / 38710000.0;
            return Mod(gmstDeg, 360.0) / 15.0;
        }

        public static double LmstHours(DateTime utc, double eastLongitudeDeg)
        {
            return Mod(GmstHours(utc) + eastLongitudeDeg / 15.0, 24.0);
        }

        public static double ToJulian(DateTime utc)
        {
            return utc.ToOADate() + 2415018.5;
        }

        /// <summary>
        /// Angle "p" de PLAY (degrés). PLAY utilise HA = RA - LST (signe opposé à la convention habituelle) puis
        /// p = atan2(-sin HA, sin δ cos HA - cos δ tan φ). On reproduit exactement cette convention pour que
        /// le sens de rotation par défaut soit identique à celui de PLAY ; l'option "Inverser" change le signe.
        /// p vaut 180° moins l'angle parallactique standard, donc p varie en sens inverse de celui-ci.
        /// </summary>
        public static double PlayFieldAngleDeg(double raHours, double decDeg, double lmstHours, double latDeg)
        {
            double ha = (raHours - lmstHours) * 15.0 * D2R;
            double dec = decDeg * D2R, lat = latDeg * D2R;
            double y = -Math.Sin(ha);
            double x = Math.Sin(dec) * Math.Cos(ha) - Math.Cos(dec) * Math.Tan(lat);
            return Math.Atan2(y, x) * R2D;
        }

        /// <summary>Angle parallactique standard q (degrés), pour affichage.</summary>
        public static double ParallacticAngleDeg(double raHours, double decDeg, double lmstHours, double latDeg)
        {
            double ha = (lmstHours - raHours) * 15.0 * D2R;
            double dec = decDeg * D2R, lat = latDeg * D2R;
            return Math.Atan2(Math.Sin(ha), Math.Tan(lat) * Math.Cos(dec) - Math.Sin(dec) * Math.Cos(ha)) * R2D;
        }

        /// <summary>Ramène a sur l'intervalle ]-180, 180].</summary>
        public static double Wrap180(double a)
        {
            a = Mod(a + 180.0, 360.0) - 180.0;
            return a == -180.0 ? 180.0 : a;
        }

        public static double Wrap360(double a) { return Mod(a, 360.0); }

        /// <summary>Déroule un angle pour qu'il reste continu par rapport à la valeur précédente.</summary>
        public static double Unwrap(double previousUnwrapped, double newWrapped)
        {
            return previousUnwrapped + Wrap180(newWrapped - previousUnwrapped);
        }

        public static double Mod(double a, double m) { double r = a % m; return r < 0 ? r + m : r; }
    }
}
