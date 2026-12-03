using System;
using System.Collections;
using System.Runtime.InteropServices;
using ASCOM.DeviceInterface;

namespace ASCOM.PLLDerot
{
    public static class SwitchState
    {
        public static void SetEnabled(bool on)
        {
            var s = Settings.Current.Clone();
            s.DerotationEnabled = on;
            s.Save();
            Log.Write("switch", "dérotation " + (on ? "activée" : "désactivée"));
        }

        public static void SetReverse(bool on)
        {
            var s = Settings.Current.Clone();
            s.ReverseDerotation = on;
            s.Save();
            Log.Write("switch", "sens de dérotation " + (on ? "inversé" : "normal"));
        }
    }

    /// <summary>
    /// Device Switch pour piloter la dérotation depuis NINA (instruction "Set Switch Value" du séquenceur)
    /// et afficher son état dans l'onglet Switch.
    /// </summary>
    [Guid("B7A35E19-4C62-4E0D-8F71-3D2C9A6E5B84")]
    [ProgId("ASCOM.PLLDerot.Switch")]
    [ServedClassName("PLLDerot Contrôle dérotation")]
    [ClassInterface(ClassInterfaceType.None)]
    [ComVisible(true)]
    public class Switch : ReferenceCountedObjectBase, ISwitchV2
    {
        private static bool connected;

        private static readonly string[] Names =
        {
            "Dérotation activée",
            "Inverser le sens",
            "Dérotation en cours",
            "Retour anti-câble en cours",
            "Course depuis position initiale (°)",
            "Erreur de suivi (arcsec)",
            "Vitesse ARCO (arcsec/s)",
            "Fin de pose (retour anti-câble si nécessaire)",
            "Retour anti-câble en attente",
        };

        private static readonly string[] Descriptions =
        {
            "Coché : la dérotation démarre automatiquement dès que la monture suit (tracking actif).",
            "Inverse le sens de rotation de la dérotation.",
            "Lecture seule : l'ARCO compense la rotation de champ en ce moment.",
            "Lecture seule : l'ARCO revient à sa position initiale après 180° (protection des câbles).",
            "Lecture seule : rotation mécanique depuis la position initiale. Retour automatique à ±180°.",
            "Lecture seule : écart entre rotation attendue et rotation réelle.",
            "Lecture seule : vitesse commandée à l'ARCO.",
            "À régler sur 1 dans la séquence NINA juste après chaque pose. Si un retour anti-câble est en attente, il est fait " +
            "maintenant et l'instruction ne se termine qu'une fois l'ARCO revenu et la dérotation relancée.",
            "Lecture seule : la limite de 180° sera atteinte pendant la prochaine pose ; le retour se fera au prochain signal « Fin de pose ».",
        };

        private const short IdEndOfFrame = 7;
        private const short IdPending = 8;
        private static double lastEndOfFrameValue;

        public bool Connected { get { return connected; } set { connected = value; } }
        public string Description { get { return "Contrôle de la dérotation ARCO"; } }
        public string DriverInfo { get { return "PLLDerot Switch v" + DriverVersion; } }
        public string DriverVersion { get { return "1.0"; } }
        public short InterfaceVersion { get { return 2; } }
        public string Name { get { return "PLLDerot Dérotation"; } }
        public ArrayList SupportedActions { get { return new ArrayList(); } }
        public string Action(string actionName, string actionParameters) { throw new ActionNotImplementedException(actionName); }
        public void CommandBlind(string command, bool raw) { throw new MethodNotImplementedException("CommandBlind"); }
        public bool CommandBool(string command, bool raw) { throw new MethodNotImplementedException("CommandBool"); }
        public string CommandString(string command, bool raw) { throw new MethodNotImplementedException("CommandString"); }
        public void Dispose() { }
        public void SetupDialog() { SetupForm.ShowModal(); }

        public short MaxSwitch { get { return (short)Names.Length; } }

        public string GetSwitchName(short id) { Validate(id); return Names[id]; }
        public void SetSwitchName(short id, string name) { throw new MethodNotImplementedException("SetSwitchName"); }
        public string GetSwitchDescription(short id) { Validate(id); return Descriptions[id]; }
        public bool CanWrite(short id) { Validate(id); return id <= 1 || id == IdEndOfFrame; }

        public bool GetSwitch(short id) { return GetSwitchValue(id) != 0; }

        public void SetSwitch(short id, bool state)
        {
            Validate(id);
            CheckConnected();
            if (id == 0) SwitchState.SetEnabled(state);
            else if (id == 1) SwitchState.SetReverse(state);
            else if (id == IdEndOfFrame)
            {
                if (state && Hub.RotatorConnected) Hub.Engine.UnwindIfPending();   // bloque pendant le retour éventuel
                lastEndOfFrameValue = state ? 1 : 0;
            }
            else throw new MethodNotImplementedException("Switch " + id + " en lecture seule");
        }

        public double GetSwitchValue(short id)
        {
            Validate(id);
            CheckConnected();
            var e = Hub.Engine;
            switch (id)
            {
                case 0: return Settings.Current.DerotationEnabled ? 1 : 0;
                case 1: return Settings.Current.ReverseDerotation ? 1 : 0;
                case 2: return e.Mode == DerotMode.Derotating ? 1 : 0;
                case 3: return e.Mode == DerotMode.Unwinding ? 1 : 0;
                case 4: return Math.Round(e.TravelDeg, 2);
                case 5: return Math.Round(e.ErrorArcsec, 1);
                case 6: return Math.Round(e.SpeedArcsecPerSec, 2);
                case IdEndOfFrame: return lastEndOfFrameValue;   // relu à l'identique : NINA vérifie la valeur écrite
                default: return e.UnwindPending || e.Mode == DerotMode.Unwinding ? 1 : 0;
            }
        }

        public void SetSwitchValue(short id, double value)
        {
            Validate(id);
            if (id > 1 && id != IdEndOfFrame) throw new MethodNotImplementedException("Switch " + id + " en lecture seule");
            if (value < 0 || value > 1) throw new InvalidValueException("SetSwitchValue", value.ToString(), "0 ou 1");
            SetSwitch(id, value >= 0.5);
        }

        public double MinSwitchValue(short id)
        {
            Validate(id);
            switch (id) { case 4: return -180; case 5: return -100000; case 6: return -200; default: return 0; }
        }

        public double MaxSwitchValue(short id)
        {
            Validate(id);
            switch (id) { case 4: return 180; case 5: return 100000; case 6: return 200; default: return 1; }
        }

        public double SwitchStep(short id)
        {
            Validate(id);
            return id <= 3 || id >= IdEndOfFrame ? 1 : 0.01;
        }

        private static void Validate(short id)
        {
            if (id < 0 || id >= Names.Length) throw new InvalidValueException("Switch id", id.ToString(), "0 à " + (Names.Length - 1));
        }

        private static void CheckConnected()
        {
            if (!connected) throw new NotConnectedException("Switch PLLDerot non connecté");
        }
    }
}
