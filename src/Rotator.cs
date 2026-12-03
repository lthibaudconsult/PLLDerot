using System;
using System.Collections;
using System.Runtime.InteropServices;
using ASCOM.DeviceInterface;

namespace ASCOM.PLLDerot
{
    [Guid("3C1B6F2E-8A47-4D0B-9E5F-21A7C4D9B630")]
    [ProgId("ASCOM.PLLDerot.Rotator")]
    [ServedClassName("PLLDerot ARCO (dérotation alt-az)")]
    [ClassInterface(ClassInterfaceType.None)]
    [ComVisible(true)]
    public class Rotator : ReferenceCountedObjectBase, IRotatorV3
    {
        private const string Desc = "ARCO PrimaLuceLab via ESATTO, avec dérotation de champ alt-az (PWI4)";

        public bool Connected
        {
            get { return Hub.RotatorConnected; }
            set { Hub.ConnectRotator(value); }
        }

        public string Description { get { return Desc; } }
        public string DriverInfo { get { return Desc + " — v" + DriverVersion; } }
        public string DriverVersion { get { return "1.0"; } }
        public short InterfaceVersion { get { return 3; } }
        public string Name { get { return "PLLDerot ARCO"; } }

        public ArrayList SupportedActions
        {
            get { return new ArrayList { "Derotation:Enable", "Derotation:Disable", "Derotation:Status" }; }
        }

        /// <summary>Actions utilisables depuis un plugin NINA ou un script : activer/désactiver la dérotation, lire l'état.</summary>
        public string Action(string actionName, string actionParameters)
        {
            switch ((actionName ?? "").Trim().ToLowerInvariant())
            {
                case "derotation:enable": SwitchState.SetEnabled(true); return "OK";
                case "derotation:disable": SwitchState.SetEnabled(false); return "OK";
                case "derotation:status": return Hub.Engine.Mode + " | " + Hub.Engine.Status;
            }
            throw new ActionNotImplementedException(actionName);
        }

        public void CommandBlind(string command, bool raw) { throw new MethodNotImplementedException("CommandBlind"); }
        public bool CommandBool(string command, bool raw) { throw new MethodNotImplementedException("CommandBool"); }
        public string CommandString(string command, bool raw) { throw new MethodNotImplementedException("CommandString"); }
        public void Dispose() { }

        public void SetupDialog() { SetupForm.ShowModal(); }

        public bool CanReverse { get { return true; } }

        public void Halt() { Check(); Hub.Engine.Halt(); }

        public bool IsMoving { get { Check(); return Hub.Engine.IsMoving(); } }

        public void Move(float position)
        {
            Check();
            Hub.Engine.MoveAbsoluteAscom(Astro.Wrap360(Hub.Engine.PositionAscom() + position));
        }

        public void MoveAbsolute(float position)
        {
            Check();
            if (position < 0 || position >= 360) throw new InvalidValueException("MoveAbsolute", position.ToString(), "0 à 360");
            Hub.Engine.MoveAbsoluteAscom(position);
        }

        public float Position { get { Check(); return (float)Hub.Engine.PositionAscom(); } }

        public bool Reverse
        {
            get { Check(); return Hub.Engine.GetReverseFirmware(); }
            set { Check(); Hub.Engine.SetReverseFirmware(value); }
        }

        public float StepSize
        {
            get
            {
                Check();
                string model = Hub.Link.GetMot("MOT2", "CAL_MODEL") ?? "";
                // Résolutions (arcsec/pas) relevées dans PLAY : ARCO 2" = 0.79369044, ARCO 3" = 0.565993788819876
                if (model.ToLowerInvariant() == "arco2") return (float)(0.79369044 / 3600.0);
                if (model.ToLowerInvariant() == "arco3") return (float)(0.565993788819876 / 3600.0);
                throw new PropertyNotImplementedException("StepSize", false);
            }
        }

        public float TargetPosition { get { Check(); return (float)Hub.Engine.TargetPositionAscom; } }

        public float MechanicalPosition { get { Check(); return (float)Hub.Engine.MechanicalAscom(); } }

        public void MoveMechanical(float position)
        {
            Check();
            if (position < 0 || position >= 360) throw new InvalidValueException("MoveMechanical", position.ToString(), "0 à 360");
            Hub.Engine.MoveMechanicalAscom(position);
        }

        public void Sync(float position)
        {
            Check();
            if (position < 0 || position >= 360) throw new InvalidValueException("Sync", position.ToString(), "0 à 360");
            Hub.Engine.SyncAscom(position);
        }

        private static void Check()
        {
            if (!Hub.RotatorConnected) throw new NotConnectedException("Rotator PLLDerot non connecté");
        }
    }
}
