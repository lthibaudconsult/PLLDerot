using System;
using System.Threading;

namespace ASCOM.PLLDerot
{
    public enum DerotMode { Idle, Derotating, Framing, Unwinding }

    /// <summary>
    /// Moteur de dérotation de champ pour monture alt-azimutale.
    ///
    /// Principe (repris de PLAY 1.9.8, TelescopeManager.MyTelescope.ParallacticAngle) :
    ///  - à chaque cycle on calcule l'angle de champ "p" à partir de RA/Dec de la monture, de la latitude et du temps sidéral ;
    ///  - l'erreur = rotation attendue depuis le début (p - p0) - rotation réellement faite par l'ARCO ;
    ///  - l'ARCO est piloté en vitesse continue (MOVE SPEED_ARCSEC), pas par petits gotos, pour ne pas faire de saccades.
    /// Différences avec PLAY : vitesse anticipée (feed-forward) calculée sur l'évolution de p, correcteur PI au lieu du
    /// PID incrémental, limite de vitesse symétrique (PLAY forçait +200"/s même quand la vitesse était négative).
    ///
    /// Sécurité câbles (codée en dur) : quand l'ARCO a tourné de 180° depuis sa position initiale, ou approche
    /// des ±180° mécaniques, il s'arrête et retourne à sa position initiale, puis la dérotation reprend.
    /// </summary>
    public sealed class Derotator
    {
        private readonly EsattoLink link;
        private readonly object sync = new object();
        private Thread thread;
        private volatile bool running;

        // --- état exposé ---
        public DerotMode Mode { get; private set; }
        public string Status { get; private set; }
        public double ErrorArcsec { get; private set; }
        public double SpeedArcsecPerSec { get; private set; }
        public double TravelDeg { get; private set; }
        public double FieldAngleDeg { get; private set; }
        public bool Saturated { get; private set; }
        public MountState LastMount { get; private set; }
        public ArcoState LastArco { get; private set; }
        public DateTime LastArcoTime { get; private set; }
        public double? InitialMechanicalDeg { get { return sessionStartMech; } }
        public double TargetPositionAscom { get; private set; }
        public int UnwindCount { get; private set; }

        // --- état interne ---
        private bool needRef = true;
        private double pPrevUnwrapped, p0;
        private double actualSinceRefDeg;      // rotation faite par l'ARCO depuis la référence (déroulée)
        private double prevArcoPos;            // POSITION_DEG au cycle précédent
        private double integral;
        private double accumDerotDeg;          // rotation cumulée due à la dérotation (sert à garder Position stable pour NINA)
        private double? sessionStartMech;      // "position initiale" pour la règle des 180°
        private double moveTargetMech;
        private DateTime moveStarted;
        private bool moveResetsInitial;
        private bool wasSlewing;
        private double lastRaHours = double.NaN, lastDecDeg = double.NaN;
        private bool motorRunningBySpeed;

        public Derotator(EsattoLink link)
        {
            this.link = link;
            Mode = DerotMode.Idle;
            Status = "Arrêtée";
        }

        public void Start()
        {
            lock (sync)
            {
                if (running) return;
                running = true;
                needRef = true;
                thread = new Thread(Loop) { IsBackground = true, Name = "PLLDerot derotation" };
                thread.Start();
            }
        }

        public void Stop()
        {
            Thread t;
            lock (sync)
            {
                if (!running) return;
                running = false;
                t = thread;
            }
            if (t != null && t != Thread.CurrentThread) t.Join(5000);
            lock (sync)
            {
                SafeStopMotor();
                Mode = DerotMode.Idle;
                Status = "Arrêtée (rotateur déconnecté)";
            }
        }

        private void Loop()
        {
            while (running)
            {
                DateTime t0 = DateTime.UtcNow;
                try { lock (sync) { Tick(); } }
                catch (Exception ex)
                {
                    lock (sync)
                    {
                        Status = "Erreur : " + ex.Message;
                        Log.Write("derot", "erreur de cycle : " + ex.Message);
                        if (Mode == DerotMode.Derotating) { SafeStopMotor(); Mode = DerotMode.Idle; needRef = true; }
                    }
                }
                int period = Settings.Current.LoopPeriodMs;
                int wait = period - (int)(DateTime.UtcNow - t0).TotalMilliseconds;
                for (int slept = 0; running && slept < wait; slept += 50) Thread.Sleep(50);
            }
        }

        // =====================================================================================
        private void Tick()
        {
            var s = Settings.Current;
            ArcoState arco = ReadArco();

            // 1) Un mouvement (cadrage demandé par NINA ou retour anti-câble) est en cours : on attend sa fin.
            if (Mode == DerotMode.Framing || Mode == DerotMode.Unwinding)
            {
                CheckMoveDone(arco);
                return;
            }

            // 2) Dérotation désactivée
            if (!s.DerotationEnabled)
            {
                StopDerotation("Désactivée");
                return;
            }

            // 3) État monture via PWI4
            MountState m;
            try { m = new Pwi4Client(s.Pwi4Url).Read(); LastMount = m; }
            catch (Exception ex)
            {
                StopDerotation("PWI4 injoignable (" + s.Pwi4Url + ") : " + ex.Message);
                return;
            }
            if (!m.IsConnected) { StopDerotation("Monture déconnectée dans PWI4"); return; }

            if (m.IsSlewing)
            {
                wasSlewing = true;
                StopDerotation("Pause : la monture pointe");
                return;
            }
            if (wasSlewing)
            {
                wasSlewing = false;
                bool newTarget = double.IsNaN(lastRaHours) || !m.HasEquatorial ||
                                 SeparationDeg(lastRaHours, lastDecDeg, m.RaHours, m.DecDeg) > 0.5;
                if (newTarget)
                {
                    // Nouvelle cible : nouvelle position initiale et nouveau repère pour NINA.
                    accumDerotDeg = 0;
                    sessionStartMech = null;
                    Log.Write("derot", "nouvelle cible détectée après pointage : position initiale réinitialisée");
                }
                else Log.Trace("derot", "petit déplacement (dithering) : position initiale conservée");
            }
            if (m.HasEquatorial) { lastRaHours = m.RaHours; lastDecDeg = m.DecDeg; }

            if (!m.IsTracking) { StopDerotation("En attente : le suivi de la monture est arrêté"); return; }
            if (!m.HasEquatorial || !m.HasSite) { StopDerotation("Données PWI4 incomplètes (RA/Dec ou site manquant)"); return; }

            // 4) Angle de champ
            DateTime now = DateTime.UtcNow;
            double lmst = !double.IsNaN(m.LmstHours) ? m.LmstHours : Astro.LmstHours(now, m.LongitudeDeg);
            double p = Astro.PlayFieldAngleDeg(m.RaHours, m.DecDeg, lmst, m.LatitudeDeg);
            const double lookAheadSec = 10.0;
            double lmstAhead = lmst + lookAheadSec * 1.00273790935 / 3600.0;
            double pAhead = Astro.PlayFieldAngleDeg(m.RaHours, m.DecDeg, lmstAhead, m.LatitudeDeg);
            double dir = s.ReverseDerotation ? -1.0 : 1.0;
            double periodSec = s.LoopPeriodMs / 1000.0;

            if (needRef)
            {
                p0 = p;
                pPrevUnwrapped = p;
                actualSinceRefDeg = 0;
                prevArcoPos = arco.PositionDeg;
                integral = 0;
                if (sessionStartMech == null)
                {
                    sessionStartMech = arco.MechanicalDeg;
                    Log.Write("derot", "position initiale mémorisée : " + arco.MechanicalDeg.ToString("0.00") + "° mécaniques");
                }
                needRef = false;
                if (Mode != DerotMode.Derotating) Log.Write("derot", "dérotation démarrée (sens " + (dir > 0 ? "normal" : "inversé") + ")");
                Mode = DerotMode.Derotating;
            }
            else
            {
                double d = Astro.Wrap180(arco.PositionDeg - prevArcoPos);
                actualSinceRefDeg += d;
                accumDerotDeg += d;
                prevArcoPos = arco.PositionDeg;
            }

            double pUnw = Astro.Unwrap(pPrevUnwrapped, p);
            pPrevUnwrapped = pUnw;
            FieldAngleDeg = p;

            double expectedArcsec = dir * (pUnw - p0) * 3600.0;
            double err = expectedArcsec - actualSinceRefDeg * 3600.0;
            if (Math.Abs(err) > s.ResetErrorArcsec)
            {
                Log.Write("derot", "erreur trop grande (" + err.ToString("0") + "\"), nouvelle référence");
                p0 = pUnw; actualSinceRefDeg = 0; integral = 0; err = 0;
            }
            ErrorArcsec = err;

            double ff = dir * Astro.Wrap180(pAhead - p) * 3600.0 / lookAheadSec;   // vitesse de rotation du champ, arcsec/s
            integral += err * periodSec;
            double iMax = 50.0 / Math.Max(s.Ki, 1e-6);                             // la part intégrale ne dépasse pas 50"/s
            if (integral > iMax) integral = iMax;
            if (integral < -iMax) integral = -iMax;
            double speed = ff + s.Kp * err + s.Ki * integral;
            Saturated = Math.Abs(speed) > s.MaxSpeedArcsecPerSec;
            if (Saturated) speed = Math.Sign(speed) * s.MaxSpeedArcsecPerSec;

            // 5) Règle anti-câble codée en dur
            double travel = arco.MechanicalDeg - sessionStartMech.Value;
            TravelDeg = travel;
            double travelNext = travel + speed * periodSec / 3600.0;
            double mechNext = arco.MechanicalDeg + speed * periodSec / 3600.0;
            if (Math.Abs(travelNext) >= Settings.HardTravelLimitDeg || Math.Abs(mechNext) >= Settings.HardAbsoluteLimitDeg)
            {
                StartUnwind(arco, travel);
                return;
            }

            // 5b) Mode "retour entre deux poses" : on anticipe la limite pour que la pose en cours puisse finir,
            //     puis on attend que NINA signale la fin de pose (switch "Fin de pose") pour faire le retour.
            UpdateUnwindPending(s, speed, travel, arco.MechanicalDeg);

            // 6) Commande de vitesse
            link.Mot2Speed(speed);
            motorRunningBySpeed = true;
            SpeedArcsecPerSec = speed;
            Status = Saturated
                ? "Dérotation : vitesse maximale atteinte (" + speed.ToString("0") + "\"/s), le champ tourne trop vite (près du zénith ?)"
                : "Dérotation active";
            Log.Trace("derot", string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "p={0:0.0000} pUnw-p0={1:0.0000} err={2:0.0}\" ff={3:0.00} speed={4:0.00}\"/s pos={5:0.000} mech={6:0.000} travel={7:0.00}",
                p, pUnw - p0, err, ff, speed, arco.PositionDeg, arco.MechanicalDeg, travel));
        }

        /// <summary>
        /// Calcule la course restante avant la limite (180° depuis la position initiale ou ±179,5° mécaniques, du côté où
        /// l'ARCO tourne) et la compare à ce que la rotation de champ consommera pendant une pose complète.
        /// </summary>
        private void UpdateUnwindPending(Settings s, double speed, double travel, double mech)
        {
            if (!s.UnwindBetweenFrames || Math.Abs(speed) < 0.01) { SetPending(false, 0, 0); return; }
            double remainingTravel = speed > 0 ? Settings.HardTravelLimitDeg - travel : Settings.HardTravelLimitDeg + travel;
            double remainingMech = speed > 0 ? Settings.HardAbsoluteLimitDeg - mech : Settings.HardAbsoluteLimitDeg + mech;
            double remaining = Math.Min(remainingTravel, remainingMech);
            // marge = rotation pendant (pose max + 60 s de téléchargement/dithering), +30 %, +1°
            double margin = Math.Abs(speed) / 3600.0 * (s.MaxExposureSec + 60.0) * 1.3 + 1.0;
            SetPending(remaining < margin, remaining, margin);
        }

        private void SetPending(bool pending, double remaining, double margin)
        {
            if (pending && !UnwindPending)
                Log.Write("derot", "retour anti-câble EN ATTENTE de la fin de pose (reste " + remaining.ToString("0.0") + "°, marge " + margin.ToString("0.0") + "°)");
            else if (!pending && UnwindPending)
                Log.Write("derot", "retour anti-câble plus en attente");
            UnwindPending = pending;
            RemainingDeg = remaining;
        }

        public bool UnwindPending { get; private set; }
        public double RemainingDeg { get; private set; }

        /// <summary>
        /// Appelé quand NINA signale une fin de pose. Si un retour est en attente (ou déjà en cours), le lance et
        /// BLOQUE jusqu'à ce que l'ARCO soit revenu et que la dérotation ait repris : NINA ne démarre pas la pose suivante avant.
        /// Renvoie vrai si un retour a été effectué.
        /// </summary>
        public bool UnwindIfPending(int timeoutSec = 300)
        {
            bool started = false;
            lock (sync)
            {
                if (Mode == DerotMode.Derotating && UnwindPending)
                {
                    ArcoState a = ReadArco();
                    StartUnwind(a, a.MechanicalDeg - (sessionStartMech ?? a.MechanicalDeg));
                    started = true;
                }
                else if (Mode == DerotMode.Unwinding) started = true;   // retour déjà lancé par la limite dure : on attend aussi
                if (!started) { Log.Trace("derot", "fin de pose signalée : aucun retour nécessaire"); return false; }
                Log.Write("derot", "fin de pose signalée : retour anti-câble, la séquence NINA attend");
            }

            DateTime t0 = DateTime.UtcNow;
            // 1) attendre la fin du retour (CheckMoveDone tourne dans la boucle de dérotation)
            while (true)
            {
                DerotMode m;
                lock (sync) m = Mode;
                if (m != DerotMode.Unwinding) break;
                if ((DateTime.UtcNow - t0).TotalSeconds > timeoutSec) throw new DriverException("Retour anti-câble trop long (> " + timeoutSec + " s)");
                Thread.Sleep(250);
            }
            // 2) laisser la dérotation repartir (quelques cycles) pour que la pose suivante démarre avec un champ suivi
            DateTime t1 = DateTime.UtcNow;
            while ((DateTime.UtcNow - t1).TotalSeconds < 10)
            {
                lock (sync) { if (Mode == DerotMode.Derotating || !Settings.Current.DerotationEnabled) break; }
                Thread.Sleep(250);
            }
            Thread.Sleep(Settings.Current.LoopPeriodMs * 2);
            Log.Write("derot", "retour terminé en " + (DateTime.UtcNow - t0).TotalSeconds.ToString("0") + " s, la séquence peut reprendre");
            return true;
        }

        private void StartUnwind(ArcoState arco, double travel)
        {
            SetPending(false, 0, 0);
            SafeStopMotor();
            double target = sessionStartMech.Value;
            Log.Write("derot", "limite anti-câble atteinte (course " + travel.ToString("0.0") + "°, mécanique " +
                               arco.MechanicalDeg.ToString("0.0") + "°) : retour à la position initiale " + target.ToString("0.0") + "°");
            link.Mot2MoveMec(target);
            moveTargetMech = target;
            moveStarted = DateTime.UtcNow;
            moveResetsInitial = false;
            Mode = DerotMode.Unwinding;
            needRef = true;
            UnwindCount++;
            Status = "Retour anti-câble vers " + target.ToString("0.0") + "°";
        }

        private void CheckMoveDone(ArcoState arco)
        {
            bool arrived = arco.IsStopped && Math.Abs(Astro.Wrap180(arco.MechanicalDeg - moveTargetMech)) < 0.05;
            bool timeout = (DateTime.UtcNow - moveStarted).TotalSeconds > 180;
            bool stoppedElsewhere = arco.IsStopped && (DateTime.UtcNow - moveStarted).TotalSeconds > 3 && !arrived;
            if (!arrived && !timeout && !stoppedElsewhere) return;

            if (!arrived) Log.Write("derot", "mouvement terminé hors cible (cible " + moveTargetMech.ToString("0.00") + "°, atteint " + arco.MechanicalDeg.ToString("0.00") + "°)");
            if (moveResetsInitial) sessionStartMech = arco.MechanicalDeg;
            Log.Write("derot", (Mode == DerotMode.Unwinding ? "retour anti-câble" : "cadrage") + " terminé à " + arco.MechanicalDeg.ToString("0.00") + "° mécaniques");
            Mode = DerotMode.Idle;
            needRef = true;
            Status = "Mouvement terminé";
        }

        private void StopDerotation(string why)
        {
            if (Mode == DerotMode.Derotating || motorRunningBySpeed)
            {
                SafeStopMotor();
                Log.Write("derot", "dérotation arrêtée : " + why);
            }
            if (Mode == DerotMode.Derotating) Mode = DerotMode.Idle;
            needRef = true;
            SpeedArcsecPerSec = 0;
            UnwindPending = false;
            Status = why;
        }

        private void SafeStopMotor()
        {
            try { if (link.IsOpen) link.Mot2Stop(); } catch (Exception ex) { Log.Write("derot", "arrêt moteur impossible : " + ex.Message); }
            motorRunningBySpeed = false;
            SpeedArcsecPerSec = 0;
        }

        private ArcoState ReadArco()
        {
            ArcoState a = link.ReadArco();
            LastArco = a;
            LastArcoTime = DateTime.UtcNow;
            return a;
        }

        private ArcoState FreshArco()
        {
            if (LastArco != null && (DateTime.UtcNow - LastArcoTime).TotalMilliseconds < 1500) return LastArco;
            return ReadArco();
        }

        // =====================================================================================
        // API utilisée par le driver Rotator (appels venant de NINA)

        /// <summary>Angle "ciel" présenté à NINA : stable pendant la dérotation.</summary>
        public double PositionAscom()
        {
            lock (sync) { return Astro.Wrap360(FreshArco().PositionDeg - accumDerotDeg); }
        }

        public double MechanicalAscom()
        {
            lock (sync) { return Astro.Wrap360(FreshArco().MechanicalDeg); }
        }

        public bool IsMoving()
        {
            lock (sync)
            {
                if (Mode != DerotMode.Framing && Mode != DerotMode.Unwinding) return false;
                CheckMoveDone(ReadArco());
                return Mode == DerotMode.Framing || Mode == DerotMode.Unwinding;
            }
        }

        /// <summary>Cadrage demandé par NINA : angle ciel absolu (0..360).</summary>
        public void MoveAbsoluteAscom(double target)
        {
            lock (sync)
            {
                ArcoState a = ReadArco();
                double current = Astro.Wrap360(a.PositionDeg - accumDerotDeg);
                double delta = Astro.Wrap180(target - current);
                TargetPositionAscom = Astro.Wrap360(target);
                StartFraming(a, a.MechanicalDeg + delta, delta);
            }
        }

        /// <summary>Cadrage en angle mécanique (0..360 côté ASCOM, -180..+180 côté ARCO).</summary>
        public void MoveMechanicalAscom(double mechAscom)
        {
            lock (sync)
            {
                ArcoState a = ReadArco();
                double targetMech = Astro.Wrap180(mechAscom);
                double delta = targetMech - a.MechanicalDeg;
                TargetPositionAscom = Astro.Wrap360(a.PositionDeg - accumDerotDeg + delta);
                StartFraming(a, targetMech, delta);
            }
        }

        private void StartFraming(ArcoState a, double targetMech, double delta)
        {
            // Si la cible sort des ±179,5° mécaniques, on essaie de passer par l'autre côté.
            if (Math.Abs(targetMech) >= Settings.HardAbsoluteLimitDeg)
            {
                double alt = targetMech - Math.Sign(delta) * 360.0;
                if (Math.Abs(alt) < Settings.HardAbsoluteLimitDeg) targetMech = alt;
                else throw new InvalidValueException("Position hors de la course de l'ARCO");
            }
            if (Mode == DerotMode.Derotating || motorRunningBySpeed) SafeStopMotor();
            link.Mot2MoveMec(targetMech);
            moveTargetMech = targetMech;
            moveStarted = DateTime.UtcNow;
            moveResetsInitial = true;   // un cadrage volontaire définit la nouvelle position initiale
            Mode = DerotMode.Framing;
            needRef = true;
            Status = "Cadrage vers " + TargetPositionAscom.ToString("0.00") + "°";
            Log.Write("derot", "cadrage demandé : " + TargetPositionAscom.ToString("0.00") + "° ciel, " + targetMech.ToString("0.00") + "° mécaniques");
        }

        public void SyncAscom(double position)
        {
            lock (sync)
            {
                double pll = Astro.Wrap180(position + accumDerotDeg);
                link.Mot2Sync(pll);
                LastArco = null;
                needRef = true;
                TargetPositionAscom = Astro.Wrap360(position);
                Log.Write("derot", "synchronisation : " + position.ToString("0.00") + "°");
            }
        }

        public void Halt()
        {
            lock (sync)
            {
                SafeStopMotor();
                Mode = DerotMode.Idle;
                needRef = true;
                Status = "Arrêt demandé (Halt)";
                Log.Write("derot", "Halt");
            }
        }

        public void SetReverseFirmware(bool rev)
        {
            lock (sync) { link.Mot2SetReverse(rev); needRef = true; LastArco = null; }
        }

        public bool GetReverseFirmware()
        {
            lock (sync) { return link.GetMot("MOT2", "REVERSE") == "1"; }
        }

        private static double SeparationDeg(double ra1h, double dec1, double ra2h, double dec2)
        {
            double d2r = Math.PI / 180.0;
            double a1 = ra1h * 15 * d2r, a2 = ra2h * 15 * d2r, d1 = dec1 * d2r, dd2 = dec2 * d2r;
            double c = Math.Sin(d1) * Math.Sin(dd2) + Math.Cos(d1) * Math.Cos(dd2) * Math.Cos(a1 - a2);
            return Math.Acos(Math.Max(-1, Math.Min(1, c))) / d2r;
        }
    }
}
