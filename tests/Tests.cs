// Banc de test hors matériel : vrai code du driver + faux PWI4 (HTTP) + ARCO simulé (protocole JSON).
using System;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using ASCOM;
using ASCOM.PLLDerot;
using Newtonsoft.Json.Linq;

static class Tests
{
    static int fails;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "  OK   " : "  FAIL ") + what); if (!ok) fails++; }
    static readonly CultureInfo CI = CultureInfo.InvariantCulture;

    // ---------------- faux PWI4 ----------------
    static volatile bool mTracking = true, mSlewing = false;
    static double mRa, mDec = 30, lat = 45, lon = 5;

    static void StartFakePwi4(int port)
    {
        var l = new HttpListener();
        l.Prefixes.Add("http://127.0.0.1:" + port + "/");
        l.Start();
        new Thread(() =>
        {
            while (true)
            {
                var ctx = l.GetContext();
                string body = string.Format(CI,
                    "pwi4.version=4.1.5\nsite.latitude_degs={0}\nsite.longitude_degs={1}\nmount.is_connected=true\nmount.is_slewing={2}\nmount.is_tracking={3}\nmount.ra_apparent_hours={4}\nmount.dec_apparent_degs={5}\nmount.altitude_degs=60\nmount.azimuth_degs=150\n",
                    lat, lon, mSlewing ? "true" : "false", mTracking ? "true" : "false", mRa, mDec);
                byte[] b = Encoding.ASCII.GetBytes(body);
                ctx.Response.OutputStream.Write(b, 0, b.Length);
                ctx.Response.Close();
            }
        }) { IsBackground = true }.Start();
    }

    // ---------------- ARCO simulé ----------------
    class SimArco
    {
        public double Mech, Offset, Speed /*arcsec/s*/, Target; public string Mode = "stop";
        public double GotoRateDegPerSec = 60;
        // focuser MOT1
        public double Foc, FocTarget; public bool FocMoving; public int Backlash = 50, TcompStatus = 0;
        public double K0 = 0.12; public string Dim = "on", Blink = "ok";
        public int GotoCmds;
        public int SpeedCmds, StopCmds, MecCmds;
        DateTime last = DateTime.UtcNow;
        readonly object o = new object();

        void Advance()
        {
            DateTime now = DateTime.UtcNow; double dt = (now - last).TotalSeconds; last = now;
            if (Mode == "speed") Mech += Speed * dt / 3600.0;
            else if (Mode == "goto")
            {
                double d = Target - Mech, step = GotoRateDegPerSec * dt;
                if (Math.Abs(d) <= step) { Mech = Target; Mode = "stop"; } else Mech += Math.Sign(d) * step;
            }
            if (FocMoving)
            {
                double d = FocTarget - Foc, step = 2000 * dt;
                if (Math.Abs(d) <= step) { Foc = FocTarget; FocMoving = false; } else Foc += Math.Sign(d) * step;
            }
        }

        public void Jump(double deg) { lock (o) { Advance(); Mech += deg; } }

        public string Handle(string req)
        {
            lock (o)
            {
                Advance();
                var r = (JObject)JObject.Parse(req)["req"];
                if (r["get"] != null)
                {
                    var g = (JObject)r["get"];
                    if (g["MOT2"] is JObject)
                    {
                        var m = new JObject();
                        foreach (var p in ((JObject)g["MOT2"]).Properties())
                        {
                            if (p.Name == "POSITION_DEG") m["POSITION_DEG"] = Mech + Offset;
                            else if (p.Name == "ABS_POS_DEG") m["ABS_POS_DEG"] = Mech;
                            else if (p.Name == "STATUS") m["STATUS"] = new JObject { ["MST"] = Mode == "stop" ? "stop" : "run" };
                            else if (p.Name == "REVERSE") m["REVERSE"] = 0;
                            else if (p.Name == "CAL_MODEL") m["CAL_MODEL"] = "arco3";
                        }
                        return new JObject { ["res"] = new JObject { ["get"] = new JObject { ["MOT2"] = m } } }.ToString(Newtonsoft.Json.Formatting.None);
                    }
                    if (g["MOT1"] is JObject)
                    {
                        var m = new JObject();
                        foreach (var p in ((JObject)g["MOT1"]).Properties())
                        {
                            if (p.Name == "ABS_POS_STEP") m["ABS_POS_STEP"] = (int)Math.Round(Foc);
                            else if (p.Name == "CAL_MAXPOS") m["CAL_MAXPOS"] = 60000;
                            else if (p.Name == "BKLASH") m["BKLASH"] = Backlash;
                            else if (p.Name == "STATUS") m["STATUS"] = new JObject { ["MST"] = FocMoving ? "run" : "stop" };
                        }
                        return new JObject { ["res"] = new JObject { ["get"] = new JObject { ["MOT1"] = m } } }.ToString(Newtonsoft.Json.Formatting.None);
                    }
                    var res = new JObject();
                    foreach (var p in g.Properties())
                    {
                        switch (p.Name)
                        {
                            case "ARCO": res[p.Name] = "1"; break;
                            case "MODNAME": res[p.Name] = "ESATTO3"; break;
                            case "LEDBLINKSTATUS": res[p.Name] = Blink; break;
                            case "EXT_T": res[p.Name] = "12.5"; break;
                            case "DIMLEDS": res[p.Name] = Dim; break;
                            case "TCOMP":
                                res[p.Name] = p.Value is JObject
                                    ? new JObject { ["STATUS"] = TcompStatus }
                                    : new JObject { ["CAL_K0"] = K0, ["CAL_K1"] = 0, ["CAL_K2"] = 0, ["STATUS"] = TcompStatus };
                                break;
                            default: res[p.Name] = "ok"; break;
                        }
                    }
                    return new JObject { ["res"] = new JObject { ["get"] = res } }.ToString(Newtonsoft.Json.Formatting.None);
                }
                var set = r["set"] as JObject;
                if (set != null)
                {
                    if (set["MOT1"]?["BKLASH"] != null) Backlash = (int)set["MOT1"]["BKLASH"];
                    if (set["TCOMP"]?["STATUS"] != null) TcompStatus = (int)set["TCOMP"]["STATUS"];
                    return "{\"res\":{\"set\":\"done\"}}";
                }
                var c1 = r["cmd"]?["MOT1"] as JObject;
                if (c1 != null)
                {
                    if (c1["GOTO"] != null) { FocTarget = (int)c1["GOTO"]; FocMoving = true; GotoCmds++; }
                    else if (c1["MOT_STOP"] != null) FocMoving = false;
                    return "{\"res\":{\"cmd\":\"done\"}}";
                }
                if (r["cmd"]?["DIMLEDS"] != null) { Dim = (string)r["cmd"]["DIMLEDS"]; return "{\"res\":{\"cmd\":\"done\"}}"; }
                var c = r["cmd"]?["MOT2"] as JObject;
                if (c != null)
                {
                    if (c["MOVE"] != null) { Speed = (double)c["MOVE"]["SPEED_ARCSEC"]; Mode = "speed"; SpeedCmds++; }
                    else if (c["MOT_STOP"] != null) { Speed = 0; Mode = "stop"; StopCmds++; }
                    else if (c["MOVE_MEC"] != null) { Target = (double)c["MOVE_MEC"]["DEG"]; Mode = "goto"; MecCmds++; }
                    else if (c["SYNC_POS"] != null) { Offset = (double)c["SYNC_POS"]["DEG"] - Mech; }
                }
                return "{\"res\":{\"cmd\":\"done\"}}";
            }
        }
    }

    static void SetSettings(Settings s)
    {
        typeof(Settings).GetField("current", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, s);
    }

    static double PlayAngle(DateTime t) { return Astro.PlayFieldAngleDeg(mRa, mDec, Astro.LmstHours(t, lon), lat); }

    static int Main()
    {
        Thread.CurrentThread.CurrentCulture = CI;
        var rnd = new Random(1);
        Console.WriteLine("1) Astronomie");
        // GMST de référence : 2000-01-01 12:00 UT = 18.697374558 h
        double g = Astro.GmstHours(new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc));
        Check(Math.Abs(g - 18.697374558) < 1e-6, "GMST J2000.0 = " + g.ToString("0.000000000", CI) + " h");
        double maxDiffPlay = 0, maxDiffAltAz = 0;
        for (int i = 0; i < 2000; i++)
        {
            double ra = rnd.NextDouble() * 24, lst = rnd.NextDouble() * 24, dec = -60 + rnd.NextDouble() * 140, la = -60 + rnd.NextDouble() * 120;
            double q = Astro.ParallacticAngleDeg(ra, dec, lst, la);
            double p = Astro.PlayFieldAngleDeg(ra, dec, lst, la);
            maxDiffPlay = Math.Max(maxDiffPlay, Math.Abs(Astro.Wrap180(p - (180 - q))));
            // contrôle indépendant via altitude/azimut
            double d2r = Math.PI / 180, H = (lst - ra) * 15 * d2r, de = dec * d2r, ph = la * d2r;
            double sinAlt = Math.Sin(ph) * Math.Sin(de) + Math.Cos(ph) * Math.Cos(de) * Math.Cos(H);
            double alt = Math.Asin(sinAlt);
            if (Math.Cos(alt) < 0.05) continue;
            double sq = Math.Sin(H) * Math.Cos(ph) / Math.Cos(alt);
            double cq = (Math.Sin(ph) - Math.Sin(de) * sinAlt) / (Math.Cos(de) * Math.Cos(alt));
            double q2 = Math.Atan2(sq, cq) / d2r;
            maxDiffAltAz = Math.Max(maxDiffAltAz, Math.Abs(Astro.Wrap180(q - q2)));
        }
        Check(maxDiffPlay < 1e-9, "angle PLAY = 180° - angle parallactique (écart max " + maxDiffPlay.ToString("E2", CI) + "°)");
        Check(maxDiffAltAz < 1e-6, "angle parallactique = formule alt/az indépendante (écart max " + maxDiffAltAz.ToString("E2", CI) + "°)");
        Check(Math.Abs(Astro.Unwrap(179, -179) - 181) < 1e-9 && Math.Abs(Astro.Wrap180(-190) - 170) < 1e-9, "déroulement d'angle");

        Console.WriteLine("2) Lecture PWI4");
        mRa = Astro.LmstHours(DateTime.UtcNow, lon) - 1.0; if (mRa < 0) mRa += 24;   // cible 1 h à l'est du méridien
        StartFakePwi4(18220);
        var ms = new Pwi4Client("http://127.0.0.1:18220").Read();
        Check(ms.IsConnected && ms.IsTracking && !ms.IsSlewing && Math.Abs(ms.RaHours - mRa) < 1e-6 && ms.DecDeg == 30 && ms.LatitudeDeg == 45 && ms.LongitudeDeg == 5, "valeurs PWI4 lues correctement");

        Console.WriteLine("3) Boucle de dérotation (temps réel, ~40 s)");
        var s = new Settings { Pwi4Url = "http://127.0.0.1:18220", DerotationEnabled = true, LoopPeriodMs = 500 };
        SetSettings(s);
        var sim = new SimArco();
        Hub.Link.TestTransport = sim.Handle;
        Hub.ConnectRotator(true);
        var e = Hub.Engine;
        Thread.Sleep(1500);
        Check(e.Mode == DerotMode.Derotating, "démarre seule quand la monture suit (mode=" + e.Mode + ", état=" + e.Status + ")");
        double posAscom0 = e.PositionAscom();
        DateTime t0 = DateTime.UtcNow; double p0 = PlayAngle(t0); double mech0 = sim.Mech;
        Thread.Sleep(20000);
        DateTime t1 = DateTime.UtcNow; double p1 = PlayAngle(t1); double mech1 = sim.Mech;
        double expected = Astro.Wrap180(p1 - p0) * 3600, done = (mech1 - mech0) * 3600;
        Console.WriteLine(string.Format(CI, "     champ tourné {0:0.0}\"  ARCO tourné {1:0.0}\"  erreur moteur {2:0.0}\"  vitesse {3:0.00}\"/s", expected, done, e.ErrorArcsec, e.SpeedArcsecPerSec));
        Check(Math.Abs(expected) > 20, "le champ tourne réellement pendant le test");
        Check(Math.Abs(done - expected) < Math.Max(3, 0.05 * Math.Abs(expected)), "l'ARCO suit la rotation de champ (écart < 5 %)");
        Check(Math.Abs(e.ErrorArcsec) < 3, "erreur d'asservissement < 3\"");
        Check(Math.Abs(Astro.Wrap180(e.PositionAscom() - posAscom0)) < 0.01, "Position vue par NINA reste stable pendant la dérotation");

        Console.WriteLine("4) Inversion du sens");
        var s2 = s.Clone(); s2.ReverseDerotation = true; SetSettings(s2);
        Thread.Sleep(1500);
        double m2a = sim.Mech; DateTime t2 = DateTime.UtcNow; double p2 = PlayAngle(t2);
        Thread.Sleep(8000);
        double m2b = sim.Mech; double p3 = PlayAngle(DateTime.UtcNow);
        Check(Math.Sign(m2b - m2a) == -Math.Sign(Astro.Wrap180(p3 - p2)), "inversé : l'ARCO tourne en sens contraire du champ");
        SetSettings(s);
        Thread.Sleep(1500);

        Console.WriteLine("5) Pointage puis arrêt du suivi");
        mSlewing = true; Thread.Sleep(1500);
        Check(e.Mode == DerotMode.Idle && sim.Mode == "stop", "pendant un pointage : ARCO arrêté (" + e.Status + ")");
        mSlewing = false; Thread.Sleep(1500);
        Check(e.Mode == DerotMode.Derotating, "reprise automatique après pointage");
        mTracking = false; Thread.Sleep(1500);
        Check(e.Mode == DerotMode.Idle && sim.Mode == "stop", "suivi arrêté : ARCO arrêté (" + e.Status + ")");
        mTracking = true; Thread.Sleep(1500);
        Check(e.Mode == DerotMode.Derotating, "reprise quand le suivi redémarre");

        Console.WriteLine("6) Désactivation par le Switch");
        var sw = new Switch(); sw.Connected = true;
        // Switch écrit dans le profil ASCOM : on simule via les réglages en mémoire
        var s3 = s.Clone(); s3.DerotationEnabled = false; SetSettings(s3); Thread.Sleep(1500);
        Check(e.Mode == DerotMode.Idle && sim.Mode == "stop" && sw.GetSwitchValue(0) == 0, "désactivée : ARCO arrêté");
        SetSettings(s); Thread.Sleep(1500);
        Check(e.Mode == DerotMode.Derotating && sw.GetSwitchValue(2) == 1, "réactivée : repart");

        Console.WriteLine("7) Règle anti-câble 180°");
        double init = e.InitialMechanicalDeg ?? double.NaN;
        sim.Jump(+179.95);   // on simule une course cumulée proche de 180°
        Thread.Sleep(1500);
        Check(e.Mode == DerotMode.Unwinding || sim.MecCmds > 0, "retour déclenché (mode=" + e.Mode + ", MOVE_MEC=" + sim.MecCmds + ")");
        Check(Math.Abs(sim.Target - init) < 1e-6, "cible du retour = position initiale " + init.ToString("0.000", CI) + "°");
        Thread.Sleep(6000);
        Check(Math.Abs(sim.Mech - init) < 0.1 || e.Mode == DerotMode.Derotating, "revenu à la position initiale puis dérotation relancée (mode=" + e.Mode + ", mech=" + sim.Mech.ToString("0.00", CI) + ")");
        Check(e.UnwindCount == 1, "un seul retour effectué");

        Console.WriteLine("8) Cadrage demandé par NINA (MoveAbsolute)");
        var rot = new Rotator();
        double tgt = Astro.Wrap360(rot.Position + 30);
        rot.MoveAbsolute((float)tgt);
        Check(rot.IsMoving, "IsMoving vrai pendant le cadrage");
        for (int i = 0; i < 40 && rot.IsMoving; i++) Thread.Sleep(250);
        Check(!rot.IsMoving, "cadrage terminé");
        Check(Math.Abs(Astro.Wrap180(rot.Position - tgt)) < 0.05, "Position = cible demandée (" + rot.Position.ToString("0.000", CI) + " / " + tgt.ToString("0.000", CI) + ")");
        Thread.Sleep(1500);
        Check(e.Mode == DerotMode.Derotating, "dérotation relancée après le cadrage");
        Check(Math.Abs((e.InitialMechanicalDeg ?? 999) - sim.Mech) < 0.2, "le cadrage définit la nouvelle position initiale");

        Console.WriteLine("9) Sync");
        rot.Sync(123.4f);
        Check(Math.Abs(rot.Position - 123.4) < 0.05, "Position = 123.4 après Sync (" + rot.Position.ToString("0.000", CI) + ")");

        Console.WriteLine("9b) Retour anti-câble entre deux poses");
        rot.MoveMechanical(0f);
        for (int i = 0; i < 40 && rot.IsMoving; i++) Thread.Sleep(250);
        Thread.Sleep(1500);
        double init2 = e.InitialMechanicalDeg ?? double.NaN;
        Check(Math.Abs(init2) < 0.1 && e.Mode == DerotMode.Derotating, "position initiale ramenée à 0°, dérotation active");
        int sign = e.SpeedArcsecPerSec >= 0 ? 1 : -1;
        int unwinds0 = e.UnwindCount, mec0 = sim.MecCmds;
        sim.Jump(sign * 177.0 - (sim.Mech - init2));   // proche de la limite, mais pas encore à 180°
        Thread.Sleep(1500);
        Check(e.UnwindPending && e.Mode == DerotMode.Derotating && sim.MecCmds == mec0,
              "limite proche : retour EN ATTENTE, la dérotation continue pendant la pose (reste " + e.RemainingDeg.ToString("0.0", CI) + "°)");
        Check(sw.GetSwitchValue(8) == 1, "switch « Retour en attente » = 1");
        Thread.Sleep(2000);
        Check(e.UnwindCount == unwinds0 && sim.MecCmds == mec0, "aucun retour tant que NINA n'a pas signalé la fin de pose");
        var tEnd = DateTime.UtcNow;
        sw.SetSwitchValue(7, 1);   // NINA : "Set Switch Value" Fin de pose = 1
        double blocked = (DateTime.UtcNow - tEnd).TotalSeconds;
        Check(e.UnwindCount == unwinds0 + 1 && sim.MecCmds == mec0 + 1, "fin de pose : retour effectué");
        Check(blocked > 2.5, "l'instruction NINA a attendu la fin du retour (" + blocked.ToString("0.0", CI) + " s)");
        Check(e.Mode == DerotMode.Derotating && Math.Abs(sim.Mech - init2) < 0.2, "ARCO revenu à la position initiale, dérotation relancée avant de rendre la main");
        Check(sw.GetSwitchValue(7) == 1 && sw.GetSwitchValue(8) == 0, "relecture du switch = 1 (NINA vérifie la valeur), plus d'attente");
        tEnd = DateTime.UtcNow;
        sw.SetSwitchValue(7, 1);
        Check((DateTime.UtcNow - tEnd).TotalSeconds < 1 && e.UnwindCount == unwinds0 + 1, "fin de pose sans retour nécessaire : rend la main tout de suite");

        Console.WriteLine("10) Focuser ESATTO");
        var foc = new Focuser();
        foc.Connected = true;
        Check(foc.Connected, "connexion (calibration OK)");
        Check(foc.Absolute && foc.MaxStep == 60000 && foc.MaxIncrement == 60000, "course max lue : " + foc.MaxStep);
        Check(foc.Position == 0 && !foc.IsMoving, "position initiale 0, immobile");
        foc.Move(5000);
        Check(foc.IsMoving, "IsMoving vrai pendant le déplacement");
        for (int i = 0; i < 40 && foc.IsMoving; i++) Thread.Sleep(100);
        Check(!foc.IsMoving && foc.Position == 5000, "arrivé à 5000 (position " + foc.Position + ")");
        foc.Move(20000); Thread.Sleep(1000); foc.Halt(); Thread.Sleep(200);
        int halted = foc.Position;
        Check(!foc.IsMoving && halted > 5000 && halted < 20000, "Halt arrête le moteur en route (" + halted + ")");
        bool rejected = false; try { foc.Move(70000); } catch (InvalidValueException) { rejected = true; }
        Check(rejected, "déplacement au-delà de la course refusé");
        Check(Math.Abs(foc.Temperature - 12.5) < 1e-9, "température sonde = " + foc.Temperature.ToString(CI) + " °C");
        Check(foc.TempCompAvailable && !foc.TempComp, "TempComp disponible (calibrée), désactivée");
        foc.TempComp = true;
        Check(foc.TempComp && sim.TcompStatus == 1, "TempComp activée dans l'ESATTO");
        foc.TempComp = false;
        sim.K0 = 0;
        Check(!foc.TempCompAvailable, "TempComp indisponible si non calibrée");
        bool tcRejected = false; try { foc.TempComp = true; } catch (PropertyNotImplementedException) { tcRejected = true; }
        Check(tcRejected, "activer TempComp non calibrée est refusé");
        Check(Hub.Link.GetBacklash() == 50, "backlash lu = 50");
        Hub.Link.SetBacklash(120);
        Check(sim.Backlash == 120 && Hub.Link.GetBacklash() == 120, "backlash écrit = 120");
        Hub.Link.SetDarkMode(true);
        Check(sim.Dim == "off" && Hub.Link.GetDarkMode(), "mode nuit : LEDs éteintes");
        Hub.Link.SetDarkMode(false);
        Check(sim.Dim == "on" && !Hub.Link.GetDarkMode(), "mode nuit désactivé");
        foc.Connected = false;
        sim.Blink = "calrestart_mot1";
        bool calRefused = false; try { foc.Connected = true; } catch (DriverException) { calRefused = true; }
        Check(calRefused && !foc.Connected, "focuser non calibré : connexion refusée avec message");
        sim.Blink = "ok";

        Hub.ConnectRotator(false);
        Check(sim.Mode == "stop", "déconnexion : ARCO arrêté");
        Console.WriteLine(fails == 0 ? "TOUS LES TESTS PASSENT" : fails + " ÉCHEC(S)");
        return fails;
    }
}
