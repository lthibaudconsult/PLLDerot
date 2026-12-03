using System;
using System.Collections;
using System.Runtime.InteropServices;
using ASCOM.DeviceInterface;

namespace ASCOM.PLLDerot
{
    /// <summary>Focuser ESATTO (MOT1). Même comportement que le driver PrimaLuceLab, mais partage le port COM avec le rotateur.</summary>
    [Guid("9D4E2A71-5B3C-4F86-A0E2-6C8B1D7F4A25")]
    [ProgId("ASCOM.PLLDerot.Focuser")]
    [ServedClassName("PLLDerot ESATTO")]
    [ClassInterface(ClassInterfaceType.None)]
    [ComVisible(true)]
    public class Focuser : ReferenceCountedObjectBase, IFocuserV3
    {
        private const string Desc = "Focuser ESATTO PrimaLuceLab (port partagé avec l'ARCO)";

        public bool Connected
        {
            get { return Hub.FocuserConnected; }
            set { Hub.ConnectFocuser(value); }
        }

        public bool Link { get { return Connected; } set { Connected = value; } }

        public string Description { get { return Desc; } }
        public string DriverInfo { get { return Desc + " — v" + DriverVersion; } }
        public string DriverVersion { get { return "1.0"; } }
        public short InterfaceVersion { get { return 3; } }
        public string Name { get { return "PLLDerot ESATTO"; } }
        public ArrayList SupportedActions { get { return new ArrayList(); } }

        public string Action(string actionName, string actionParameters) { throw new ActionNotImplementedException(actionName); }
        public void CommandBlind(string command, bool raw) { throw new MethodNotImplementedException("CommandBlind"); }
        public bool CommandBool(string command, bool raw) { throw new MethodNotImplementedException("CommandBool"); }
        public string CommandString(string command, bool raw) { throw new MethodNotImplementedException("CommandString"); }
        public void Dispose() { }
        public void SetupDialog() { SetupForm.ShowModal(); }

        public bool Absolute { get { return true; } }

        public void Halt() { Check(); Hub.Link.Mot1Stop(); }

        public bool IsMoving
        {
            get
            {
                Check();
                string mst = Hub.Link.GetMotStatus("MOT1") ?? "";
                return mst.Trim().ToUpperInvariant() != "STOP";
            }
        }

        public int MaxIncrement { get { return MaxStep; } }

        public int MaxStep
        {
            get { Check(); return (int)EsattoLink.ParseDouble(Hub.Link.GetMot("MOT1", "CAL_MAXPOS"), "CAL_MAXPOS"); }
        }

        public void Move(int position)
        {
            Check();
            if (position < 0 || position > MaxStep) throw new InvalidValueException("Move", position.ToString(), "0 à " + MaxStep);
            Hub.Link.Mot1Goto(position);
        }

        public int Position
        {
            get { Check(); return (int)EsattoLink.ParseDouble(Hub.Link.GetMot("MOT1", "ABS_POS_STEP"), "ABS_POS_STEP"); }
        }

        public double StepSize
        {
            get
            {
                Check();
                // valeurs reprises telles quelles du driver PrimaLuceLab 3.7
                switch ((Hub.ModelName ?? "").ToUpperInvariant())
                {
                    case "ESATTO2": case "ESATTO3": case "ESATTO4": return 0.03417;
                    case "ESATTO35LP": return 0.010547;
                }
                throw new PropertyNotImplementedException("StepSize", false);
            }
        }

        /// <summary>Compensation de température du firmware ESATTO (doit avoir été calibrée dans PLAY).</summary>
        public bool TempComp
        {
            get { Check(); return TempCompAvailable && Hub.Link.GetTempComp(); }
            set
            {
                Check();
                if (!TempCompAvailable)
                {
                    if (!value) return;
                    throw new PropertyNotImplementedException("TempComp (non calibrée dans PLAY)", true);
                }
                Hub.Link.SetTempComp(value);
            }
        }

        public bool TempCompAvailable
        {
            get
            {
                Check();
                try { return Hub.Link.TempCompAvailable(); }
                catch (Exception ex) { Log.Write("focuser", "TCOMP illisible : " + ex.Message); return false; }
            }
        }

        public double Temperature
        {
            get
            {
                Check();
                string t = Hub.Link.Get("EXT_T");
                double v;
                if (t == null || t == "NC" || !double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) || v < -120)
                    throw new PropertyNotImplementedException("Temperature (sonde non branchée)", false);
                return v;
            }
        }

        private static void Check()
        {
            if (!Hub.FocuserConnected) throw new NotConnectedException("Focuser PLLDerot non connecté");
        }
    }
}
