using System;

namespace ASCOM.PLLDerot
{
    /// <summary>
    /// Ressources partagées par les trois devices ASCOM : un seul port COM (ESATTO + ARCO) et le moteur de dérotation.
    /// </summary>
    public static class Hub
    {
        private static readonly object sync = new object();
        public static readonly EsattoLink Link = new EsattoLink();
        public static readonly Derotator Engine = new Derotator(Link);

        public static bool FocuserConnected { get; private set; }
        public static bool RotatorConnected { get; private set; }
        public static string ModelName { get; private set; }
        public static string Firmware { get; private set; }

        public static void ConnectFocuser(bool connect)
        {
            lock (sync)
            {
                if (connect == FocuserConnected) return;
                if (connect)
                {
                    OpenPortIfNeeded();
                    bool needCal;
                    try { needCal = Link.FocuserNeedsCalibration(); }
                    catch (Exception ex) { ClosePortIfUnused(); throw new DriverException("Lecture de l'état de l'ESATTO impossible : " + ex.Message, ex); }
                    if (needCal)
                    {
                        ClosePortIfUnused();
                        throw new DriverException("Le focuser ESATTO doit être calibré : lancez la calibration dans PLAY ou Virtual HandPad, puis reconnectez.");
                    }
                    FocuserConnected = true;
                    Log.Write("hub", "Focuser connecté");
                }
                else { FocuserConnected = false; ClosePortIfUnused(); Log.Write("hub", "Focuser déconnecté"); }
            }
        }

        public static void ConnectRotator(bool connect)
        {
            lock (sync)
            {
                if (connect == RotatorConnected) return;
                if (connect)
                {
                    OpenPortIfNeeded();
                    try
                    {
                        string arco = Link.Get("ARCO");
                        if (arco == null || arco.Trim() != "1")
                        {
                            Log.Write("hub", "ARCO désactivé sur l'ESATTO (ARCO=" + arco + "), activation");
                            Link.SetArcoEnabled();
                            System.Threading.Thread.Sleep(500);
                        }
                        string blink = Link.Get("ARCO_LEDBLINKSTATUS") ?? "";
                        if (blink.ToLowerInvariant().Contains("calrestart_"))
                            throw new DriverException("L'ARCO doit être calibré : lancez la calibration dans PLAY ou Virtual HandPad, puis reconnectez.");
                        Engine.Start();
                        RotatorConnected = true;
                        Log.Write("hub", "Rotator ARCO connecté");
                    }
                    catch
                    {
                        ClosePortIfUnused();
                        throw;
                    }
                }
                else
                {
                    Engine.Stop();
                    RotatorConnected = false;
                    ClosePortIfUnused();
                    Log.Write("hub", "Rotator déconnecté");
                }
            }
        }

        private static void OpenPortIfNeeded()
        {
            if (Link.IsOpen) return;
            var s = Settings.Current;
            try { Link.Open(s.ComPort); }
            catch (UnauthorizedAccessException)
            {
                throw new DriverException("Le port " + s.ComPort + " est déjà utilisé (PLAY ou le driver PrimaLuceLab est-il ouvert ?).");
            }
            catch (System.IO.IOException ex)
            {
                throw new DriverException("Impossible d'ouvrir " + s.ComPort + " : " + ex.Message);
            }
            try
            {
                ModelName = Link.Get("MODNAME");
                try { Firmware = Link.GetMot("SWVERS", "SWAPP"); } catch { Firmware = "?"; }
                Log.Write("hub", "Connecté à " + ModelName + " firmware " + Firmware + " sur " + s.ComPort);
            }
            catch (Exception ex)
            {
                Link.Close();
                throw new DriverException("Aucun ESATTO ne répond sur " + s.ComPort + " : " + ex.Message, ex);
            }
        }

        private static void ClosePortIfUnused()
        {
            if (!FocuserConnected && !RotatorConnected) { Link.Close(); Log.Write("hub", "Port COM fermé"); }
        }

        public static void Shutdown()
        {
            try { Engine.Stop(); } catch { }
            try { Link.Close(); } catch { }
        }
    }
}
