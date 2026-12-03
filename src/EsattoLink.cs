using System;
using System.Globalization;
using System.IO.Ports;
using Newtonsoft.Json.Linq;

namespace ASCOM.PLLDerot
{
    /// <summary>
    /// Liaison série avec l'ESATTO (focuser = MOT1) et l'ARCO branché dessus (rotateur = MOT2).
    /// Protocole JSON relevé dans le driver ASCOM PrimaLuceLab 3.7 et le serveur de PLAY 1.9.8 :
    ///   115200 bauds 8N1, fin de ligne CRLF, une requête -> une ligne de réponse.
    ///   {"req":{"get":{"MOT2":{"POSITION_DEG":""}}}}  ->  {"res":{"get":{"MOT2":{"POSITION_DEG":12.34}}}}
    /// </summary>
    public sealed class EsattoLink : IDisposable
    {
        private readonly SerialPort port = new SerialPort();
        private readonly object ioLock = new object();

        /// <summary>Uniquement pour les tests hors matériel : remplace le port série par un simulateur (requête -> réponse).</summary>
        public Func<string, string> TestTransport;

        public string PortName { get { return port.PortName; } }
        public bool IsOpen { get { return TestTransport != null || port.IsOpen; } }

        public void Open(string comPort)
        {
            if (string.IsNullOrWhiteSpace(comPort)) throw new InvalidValueException("Aucun port COM configuré (ouvrez les réglages du driver).");
            lock (ioLock)
            {
                if (port.IsOpen) return;
                port.PortName = comPort;
                port.BaudRate = 115200;
                port.Parity = Parity.None;
                port.DataBits = 8;
                port.StopBits = StopBits.One;
                port.Handshake = Handshake.None;
                port.ReadTimeout = 700;
                port.WriteTimeout = 700;
                port.NewLine = "\r\n";
                port.Open();
            }
        }

        public void Close()
        {
            lock (ioLock) { try { if (port.IsOpen) port.Close(); } catch { } }
        }

        public void Dispose() { Close(); port.Dispose(); }

        /// <summary>Envoie une requête JSON brute et renvoie l'objet "res" de la réponse.</summary>
        public JObject Send(string jsonRequest)
        {
            lock (ioLock)
            {
                if (TestTransport != null)
                {
                    string resp = TestTransport(jsonRequest);
                    JToken r = GetCI(JObject.Parse(resp), "res");
                    if (r is JObject) return (JObject)r;
                    throw new DriverException("Réponse simulée invalide");
                }
                if (!port.IsOpen) throw new NotConnectedException("Port COM de l'ESATTO fermé");
                Exception last = null;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        if (port.BytesToRead > 0) port.DiscardInBuffer();
                        port.WriteLine(jsonRequest);
                        // On lit jusqu'à 3 lignes pour ignorer d'éventuels messages spontanés du firmware.
                        for (int i = 0; i < 3; i++)
                        {
                            string line = port.ReadLine().Trim();
                            Log.Trace("serial", ">> " + jsonRequest + "  << " + line);
                            line = line.Replace("#GS!", "").Replace("#GR!", "").Replace("#GW!", "");
                            int start = line.IndexOf('{');
                            if (start < 0) continue;
                            JObject o;
                            try { o = JObject.Parse(line.Substring(start)); } catch { continue; }
                            JToken res = GetCI(o, "res");
                            if (res is JObject) return (JObject)res;
                        }
                        last = new DriverException("Réponse ESATTO invalide pour " + jsonRequest);
                    }
                    catch (TimeoutException ex) { last = ex; }
                }
                throw new DriverException("ESATTO ne répond pas (" + jsonRequest + ")", last);
            }
        }

        // ---------- Requêtes typées (formats identiques au driver PLL d'origine) ----------

        public string Get(string key)
        {
            JObject r = Send("{\"req\":{\"get\":{\"" + key + "\":\"\"}}}");
            return Str(Path(r, "get", key));
        }

        public string GetMot(string mot, string key)
        {
            JObject r = Send("{\"req\":{\"get\":{\"" + mot + "\":{\"" + key + "\":\"\"}}}}");
            return Str(Path(r, "get", mot, key));
        }

        public string GetMotStatus(string mot)
        {
            JObject r = Send("{\"req\":{\"get\":{\"" + mot + "\":{\"STATUS\":{\"MST\":\"\"}}}}}");
            return Str(Path(r, "get", mot, "STATUS", "MST"));
        }

        public double GetMotDouble(string mot, string key)
        {
            return ParseDouble(GetMot(mot, key), mot + "." + key);
        }

        /// <summary>Lit en une seule requête la position (repère utilisateur), la position mécanique et l'état du MOT2.</summary>
        public ArcoState ReadArco()
        {
            var st = new ArcoState();
            try
            {
                JObject r = Send("{\"req\":{\"get\":{\"MOT2\":{\"POSITION_DEG\":\"\",\"ABS_POS_DEG\":\"\",\"STATUS\":{\"MST\":\"\"}}}}}");
                JToken m = Path(r, "get", "MOT2");
                st.PositionDeg = ParseDouble(Str(GetCI(m, "POSITION_DEG")), "POSITION_DEG");
                st.MechanicalDeg = ParseDouble(Str(GetCI(m, "ABS_POS_DEG")), "ABS_POS_DEG");
                st.Mst = Str(GetCI(GetCI(m, "STATUS"), "MST"));
            }
            catch (Exception ex)
            {
                // Repli : requêtes séparées, exactement comme le driver PLL.
                Log.Trace("serial", "lecture groupée MOT2 refusée (" + ex.Message + "), repli en requêtes simples");
                st.PositionDeg = GetMotDouble("MOT2", "POSITION_DEG");
                st.MechanicalDeg = GetMotDouble("MOT2", "ABS_POS_DEG");
                st.Mst = GetMotStatus("MOT2");
            }
            return st;
        }

        public void SetArcoEnabled() { Send("{\"req\":{\"set\":{\"ARCO\":1}}}"); }
        public void Mot2Stop() { Send("{\"req\":{\"cmd\":{\"MOT2\":{\"MOT_STOP\":\"\"}}}}"); }
        public void Mot1Stop() { Send("{\"req\":{\"cmd\":{\"MOT1\":{\"MOT_STOP\":\"\"}}}}"); }

        /// <summary>Rotation continue à vitesse donnée (arcsec/s, signée). Commande utilisée par PLAY pour la dérotation.</summary>
        public void Mot2Speed(double arcsecPerSec)
        {
            Send("{\"req\":{\"cmd\":{\"MOT2\":{\"MOVE\":{\"SPEED_ARCSEC\":" + arcsecPerSec.ToString("0.000000", CultureInfo.InvariantCulture) + "}}}}}");
        }

        /// <summary>Goto dans le repère utilisateur (POSITION_DEG, -180..+180).</summary>
        public void Mot2MoveAbs(double deg) { Send("{\"req\":{\"cmd\":{\"MOT2\":{\"MOVE_ABS\":{\"DEG\":" + F(deg) + "}}}}}"); }

        /// <summary>Goto mécanique (ABS_POS_DEG, -180..+180).</summary>
        public void Mot2MoveMec(double deg) { Send("{\"req\":{\"cmd\":{\"MOT2\":{\"MOVE_MEC\":{\"DEG\":" + F(deg) + "}}}}}"); }

        public void Mot2Sync(double deg) { Send("{\"req\":{\"cmd\":{\"MOT2\":{\"SYNC_POS\":{\"DEG\":" + F(deg) + "}}}}}"); }

        public void Mot2SetReverse(bool rev) { Send("{\"req\":{\"set\":{\"MOT2\":{\"REVERSE\":" + (rev ? 1 : 0) + "}}}}"); }

        public void Mot1Goto(int step) { Send("{\"req\":{\"cmd\":{\"MOT1\":{\"GOTO\":" + step + "}}}}"); }

        // ---------- Réglages focuser (mêmes commandes que le driver PLL 3.7) ----------

        /// <summary>Vrai si l'ESATTO signale qu'une calibration est nécessaire (LEDBLINKSTATUS contient "calrestart_").</summary>
        public bool FocuserNeedsCalibration()
        {
            return (Get("LEDBLINKSTATUS") ?? "").ToLowerInvariant().Contains("calrestart_");
        }

        public int GetBacklash() { return (int)ParseDouble(GetMot("MOT1", "BKLASH"), "BKLASH"); }
        public void SetBacklash(int steps) { Send("{\"req\":{\"set\":{\"MOT1\":{\"BKLASH\":" + steps + "}}}}"); }

        /// <summary>Mode nuit = LEDs éteintes (DIMLEDS = "off").</summary>
        public bool GetDarkMode() { return (Get("DIMLEDS") ?? "").Trim().ToUpperInvariant() == "OFF"; }
        public void SetDarkMode(bool dark) { Send("{\"req\":{\"cmd\":{\"DIMLEDS\":\"" + (dark ? "off" : "on") + "\"}}}"); }

        /// <summary>La compensation de température du firmware n'est utilisable que si elle a été calibrée (coefficients non nuls).</summary>
        public bool TempCompAvailable()
        {
            JObject r = Send("{\"req\":{\"get\":{\"TCOMP\":\"\"}}}");
            JToken t = Path(r, "get", "TCOMP");
            foreach (string k in new[] { "CAL_K0", "CAL_K1", "CAL_K2" })
            {
                string v = Str(GetCI(t, k)); double d;
                if (v != null && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d) && d != 0) return true;
            }
            return false;
        }

        public bool GetTempComp() { return (GetMot("TCOMP", "STATUS") ?? "").Trim() == "1"; }
        public void SetTempComp(bool on) { Send("{\"req\":{\"set\":{\"TCOMP\":{\"STATUS\":" + (on ? 1 : 0) + "}}}}"); }

        // ---------- Outils JSON ----------

        private static string F(double d) { return Math.Round(d, 4).ToString("0.####", CultureInfo.InvariantCulture); }

        public static double ParseDouble(string s, string what)
        {
            double v;
            if (s != null && double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return v;
            throw new DriverException("Valeur illisible pour " + what + " : '" + s + "'");
        }

        private static JToken Path(JToken t, params string[] keys)
        {
            foreach (string k in keys)
            {
                t = GetCI(t, k);
                if (t == null) throw new DriverException("Clé absente dans la réponse ESATTO : " + string.Join(".", keys));
            }
            return t;
        }

        private static JToken GetCI(JToken t, string key)
        {
            var o = t as JObject;
            if (o == null) return null;
            foreach (var p in o.Properties())
                if (string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase)) return p.Value;
            return null;
        }

        private static string Str(JToken t)
        {
            if (t == null) return null;
            if (t.Type == JTokenType.Float) return ((double)t).ToString("R", CultureInfo.InvariantCulture);
            return t.ToString();
        }
    }

    public class ArcoState
    {
        public double PositionDeg;    // repère utilisateur (après SYNC_POS), -180..+180
        public double MechanicalDeg;  // position mécanique réelle, -180..+180
        public string Mst;            // état moteur : "stop", "acc", "dec", "run"...
        public bool IsStopped { get { return Mst != null && Mst.Trim().ToUpperInvariant() == "STOP"; } }
    }
}
