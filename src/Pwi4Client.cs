using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;

namespace ASCOM.PLLDerot
{
    /// <summary>
    /// Lecture de l'état de la monture PlaneWave via l'API HTTP de PWI4 (GET /status, réponse "clé=valeur" par ligne).
    /// Port par défaut 8220. On lit l'API directement plutôt que de partager la connexion ASCOM de NINA.
    /// Plusieurs noms de clés sont essayés pour rester compatible avec les différentes versions de PWI4.
    /// </summary>
    public sealed class Pwi4Client
    {
        private readonly string baseUrl;
        public Pwi4Client(string baseUrl) { this.baseUrl = baseUrl.TrimEnd('/'); }

        public Dictionary<string, string> ReadRaw(int timeoutMs = 1500)
        {
            var req = (HttpWebRequest)WebRequest.Create(baseUrl + "/status");
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.Proxy = null;
            req.KeepAlive = false;
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream()))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0) d[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
            }
            return d;
        }

        public MountState Read()
        {
            var d = ReadRaw();
            var m = new MountState { Raw = d, Timestamp = DateTime.UtcNow };
            m.IsConnected = Bool(d, true, "mount.is_connected");
            m.IsTracking = Bool(d, false, "mount.is_tracking", "mount.status.is_tracking");
            m.IsSlewing = Bool(d, false, "mount.is_slewing", "mount.status.is_slewing");
            m.RaHours = Num(d, "mount.ra_apparent_hours", "mount.ra_j2000_hours");
            m.DecDeg = Num(d, "mount.dec_apparent_degs", "mount.dec_j2000_degs");
            m.AltDeg = Num(d, "mount.altitude_degs");
            m.AzDeg = Num(d, "mount.azimuth_degs");
            m.LatitudeDeg = Num(d, "site.latitude_degs");
            m.LongitudeDeg = Num(d, "site.longitude_degs");
            m.LmstHours = Num(d, "site.lmst_hours");
            return m;
        }

        private static bool Bool(Dictionary<string, string> d, bool def, params string[] keys)
        {
            foreach (string k in keys)
            {
                string v;
                if (d.TryGetValue(k, out v))
                {
                    v = v.Trim().ToLowerInvariant();
                    return v == "true" || v == "1" || v == "yes";
                }
            }
            return def;
        }

        private static double Num(Dictionary<string, string> d, params string[] keys)
        {
            foreach (string k in keys)
            {
                string v; double x;
                if (d.TryGetValue(k, out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out x)) return x;
            }
            return double.NaN;
        }
    }

    public class MountState
    {
        public Dictionary<string, string> Raw;
        public DateTime Timestamp;
        public bool IsConnected, IsTracking, IsSlewing;
        public double RaHours, DecDeg, AltDeg, AzDeg, LatitudeDeg, LongitudeDeg, LmstHours;

        public bool HasEquatorial { get { return !double.IsNaN(RaHours) && !double.IsNaN(DecDeg); } }
        public bool HasSite { get { return !double.IsNaN(LatitudeDeg) && (!double.IsNaN(LongitudeDeg) || !double.IsNaN(LmstHours)); } }
    }
}
