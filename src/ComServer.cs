// Serveur local COM (out-of-process) pour les drivers ASCOM PLLDerot.
// Structure inspirée du modèle "LocalServer" officiel de l'ASCOM Initiative.
// Un exécutable unique sert trois classes : Focuser (ESATTO), Rotator (ARCO + dérotation) et Switch (contrôle depuis NINA).

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ASCOM.PLLDerot
{
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class ServedClassNameAttribute : Attribute
    {
        public ServedClassNameAttribute(string displayName) { DisplayName = displayName; }
        public string DisplayName { get; private set; }
    }

    [ComImport]
    [Guid("00000001-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IClassFactory
    {
        void CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject);
        void LockServer(bool fLock);
    }

    /// <summary>Compte les objets COM vivants pour fermer le serveur quand plus personne ne l'utilise.</summary>
    [ComVisible(false)]
    public class ReferenceCountedObjectBase
    {
        public ReferenceCountedObjectBase() { Server.CountObject(); }
        ~ReferenceCountedObjectBase() { Server.UncountObject(); Server.ExitIf(); }
    }

    // Doit être public (avec IClassFactory) : COM n'expose pas les types internes, sinon Windows ne peut pas
    // obtenir la fabrique et renvoie 0x80080005 CO_E_SERVER_EXEC_FAILURE.
    [ComVisible(true)]
    public class ClassFactory : IClassFactory
    {
        private static readonly Guid IID_IUnknown = new Guid("00000000-0000-0000-C000-000000000046");
        private static readonly Guid IID_IDispatch = new Guid("00020400-0000-0000-C000-000000000046");
        private const uint CLSCTX_LOCAL_SERVER = 4;
        private const uint REGCLS_MULTIPLEUSE_SUSPENDED = 1 | 4;

        private readonly Type classType;
        private Guid classId;
        private uint cookie;

        [DllImport("ole32.dll")] private static extern int CoRegisterClassObject([In] ref Guid rclsid, [MarshalAs(UnmanagedType.IUnknown)] object pUnk, uint dwClsContext, uint flags, out uint lpdwRegister);
        [DllImport("ole32.dll")] private static extern int CoRevokeClassObject(uint dwRegister);
        [DllImport("ole32.dll")] private static extern int CoResumeClassObjects();
        [DllImport("ole32.dll")] private static extern int CoSuspendClassObjects();

        public ClassFactory(Type type)
        {
            classType = type;
            classId = Marshal.GenerateGuidForType(type);
        }

        public bool Register()
        {
            int hr = CoRegisterClassObject(ref classId, this, CLSCTX_LOCAL_SERVER, REGCLS_MULTIPLEUSE_SUSPENDED, out cookie);
            Log.Write("server", "CoRegisterClassObject " + classType.Name + " " + classId.ToString("B") + " hr=0x" + hr.ToString("X8"));
            return hr == 0;
        }
        public void Revoke() { CoRevokeClassObject(cookie); }
        public static void ResumeAll() { CoResumeClassObjects(); }
        public static void SuspendAll() { CoSuspendClassObjects(); }

        void IClassFactory.CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject)
        {
            ppvObject = IntPtr.Zero;
            Log.Write("server", "CreateInstance " + classType.Name + " riid=" + riid.ToString("B"));
            if (pUnkOuter != IntPtr.Zero) throw new COMException("Aggregation non supportée", unchecked((int)0x80040110));
            foreach (Type itf in classType.GetInterfaces())
            {
                if (riid == Marshal.GenerateGuidForType(itf))
                {
                    ppvObject = Marshal.GetComInterfaceForObject(Activator.CreateInstance(classType), itf);
                    return;
                }
            }
            if (riid == IID_IDispatch) { ppvObject = Marshal.GetIDispatchForObject(Activator.CreateInstance(classType)); return; }
            if (riid == IID_IUnknown) { ppvObject = Marshal.GetIUnknownForObject(Activator.CreateInstance(classType)); return; }
            throw new COMException("Interface non supportée", unchecked((int)0x80004002));
        }

        void IClassFactory.LockServer(bool fLock)
        {
            if (fLock) Server.CountLock(); else Server.UncountLock();
            Server.ExitIf();
        }
    }

    public static class Server
    {
        private const string AppId = "{6E0B7A4C-2D1F-4B8E-9C35-7A1D5E3F2B90}";
        private static int objsInUse;
        private static int serverLocks;
        private static uint mainThreadId;
        private static readonly List<ClassFactory> factories = new List<ClassFactory>();

        public static bool StartedByCOM { get; private set; }

        [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint idThread, uint msg, UIntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

        private static int everServed;
        private static readonly DateTime startedAt = DateTime.UtcNow;

        public static void CountObject() { Interlocked.Increment(ref objsInUse); Interlocked.Exchange(ref everServed, 1); }
        public static void UncountObject() { Interlocked.Decrement(ref objsInUse); }
        public static void CountLock() { Interlocked.Increment(ref serverLocks); }
        public static void UncountLock() { Interlocked.Decrement(ref serverLocks); }

        public static void ExitIf()
        {
            // On ne ferme jamais avant d'avoir servi au moins un client (le démarrage peut être lent),
            // sauf si personne ne s'est présenté au bout de 60 s.
            bool mayExit = Volatile.Read(ref everServed) == 1 || (DateTime.UtcNow - startedAt).TotalSeconds > 60;
            if (mayExit && Volatile.Read(ref objsInUse) <= 0 && Volatile.Read(ref serverLocks) <= 0 && StartedByCOM)
            {
                Log.Write("server", "plus aucun client : arrêt du serveur");
                PostThreadMessage(mainThreadId, 0x0012 /* WM_QUIT */, UIntPtr.Zero, IntPtr.Zero);
            }
        }

        private static IEnumerable<Type> ServedTypes()
        {
            foreach (Type t in Assembly.GetExecutingAssembly().GetTypes())
                if (t.GetCustomAttributes(typeof(ServedClassNameAttribute), false).Length > 0)
                    yield return t;
        }

        private static bool IsAdministrator
        {
            get { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
        }

        private static void ElevateSelf(string arg)
        {
            var psi = new ProcessStartInfo(Application.ExecutablePath, arg) { Verb = "runas", UseShellExecute = true };
            try { Process.Start(psi)?.WaitForExit(); }
            catch (Win32Exception) { MessageBox.Show("Opération annulée : les droits administrateur sont nécessaires.", "PLLDerot"); }
        }

        private static void Register()
        {
            if (!IsAdministrator) { ElevateSelf("/register"); return; }
            string exe = Application.ExecutablePath;
            using (RegistryKey k = Registry.ClassesRoot.CreateSubKey("APPID\\" + AppId))
            {
                k.SetValue(null, "PLLDerot ASCOM server");
                k.SetValue("AppID", AppId);
                k.SetValue("AuthenticationLevel", 1, RegistryValueKind.DWord);
                k.SetValue("RunAs", "Interactive User");
            }
            using (RegistryKey k = Registry.ClassesRoot.CreateSubKey("APPID\\" + System.IO.Path.GetFileName(exe)))
                k.SetValue("AppID", AppId);

            foreach (Type t in ServedTypes())
            {
                string clsid = Marshal.GenerateGuidForType(t).ToString("B");
                string progId = Marshal.GenerateProgIdForType(t);
                string display = ((ServedClassNameAttribute)t.GetCustomAttributes(typeof(ServedClassNameAttribute), false)[0]).DisplayName;
                using (RegistryKey k = Registry.ClassesRoot.CreateSubKey("CLSID\\" + clsid))
                {
                    k.SetValue(null, progId);
                    k.SetValue("AppId", AppId);
                    using (RegistryKey c = k.CreateSubKey("Implemented Categories")) c.CreateSubKey("{62C8FE65-4EBB-45e7-B440-6E39B2CDBF29}");
                    using (RegistryKey p = k.CreateSubKey("ProgId")) p.SetValue(null, progId);
                    k.CreateSubKey("Programmable").Close();
                    using (RegistryKey l = k.CreateSubKey("LocalServer32")) l.SetValue(null, "\"" + exe + "\"");
                }
                using (RegistryKey k = Registry.ClassesRoot.CreateSubKey(progId))
                {
                    k.SetValue(null, display);
                    using (RegistryKey c = k.CreateSubKey("CLSID")) c.SetValue(null, clsid);
                }
                using (var profile = new ASCOM.Utilities.Profile())
                {
                    profile.DeviceType = DeviceTypeOf(t);
                    profile.Register(progId, display);
                }
            }
            if (!Silent) MessageBox.Show("Driver PLLDerot enregistré (Focuser, Rotator, Switch).", "PLLDerot");
        }

        private static void Unregister()
        {
            if (!IsAdministrator) { ElevateSelf("/unregister"); return; }
            Registry.ClassesRoot.DeleteSubKeyTree("APPID\\" + AppId, false);
            Registry.ClassesRoot.DeleteSubKeyTree("APPID\\" + System.IO.Path.GetFileName(Application.ExecutablePath), false);
            foreach (Type t in ServedTypes())
            {
                string clsid = Marshal.GenerateGuidForType(t).ToString("B");
                string progId = Marshal.GenerateProgIdForType(t);
                Registry.ClassesRoot.DeleteSubKeyTree(progId, false);
                Registry.ClassesRoot.DeleteSubKeyTree("CLSID\\" + clsid, false);
                try
                {
                    using (var profile = new ASCOM.Utilities.Profile())
                    {
                        profile.DeviceType = DeviceTypeOf(t);
                        profile.Unregister(progId);
                    }
                }
                catch { }
            }
            if (!Silent) MessageBox.Show("Driver PLLDerot désenregistré.", "PLLDerot");
        }

        private static string DeviceTypeOf(Type t)
        {
            if (t == typeof(Focuser)) return "Focuser";
            if (t == typeof(Rotator)) return "Rotator";
            return "Switch";
        }

        private static bool Silent;

        [STAThread]
        private static int Main(string[] args)
        {
            System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            foreach (string a in args) if (a.ToLowerInvariant().TrimStart('-', '/') == "silent") Silent = true;
            Log.Write("server", "démarrage PID " + Process.GetCurrentProcess().Id + " args='" + string.Join(" ", args) + "' " +
                                (Environment.Is64BitProcess ? "64 bits" : "32 bits") + " admin=" + IsAdministrator);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("server", "EXCEPTION NON GÉRÉE : " + e.ExceptionObject);
            Application.ThreadException += (s, e) => Log.Write("server", "EXCEPTION UI : " + e.Exception);
            if (args.Length > 0)
            {
                string cmd = args[0].ToLowerInvariant().TrimStart('-', '/');
                try
                {
                    switch (cmd)
                    {
                        case "register": case "regserver": Register(); return 0;
                        case "unregister": case "unregserver": Unregister(); return 0;
                        case "embedding": StartedByCOM = true; break;
                    }
                }
                catch (Exception ex)
                {
                    if (!Silent) MessageBox.Show("Erreur : " + ex.Message, "PLLDerot");
                    return 1;
                }
            }

            mainThreadId = GetCurrentThreadId();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            foreach (Type t in ServedTypes())
            {
                var f = new ClassFactory(t);
                if (!f.Register()) { MessageBox.Show("Impossible d'enregistrer la fabrique COM pour " + t.Name, "PLLDerot"); return 1; }
                factories.Add(f);
            }
            ClassFactory.ResumeAll();

            // Ramasse-miettes périodique : libère les objets COM relâchés par les clients pour que le serveur se ferme.
            var gcTimer = new System.Threading.Timer(_ => { GC.Collect(); GC.WaitForPendingFinalizers(); ExitIf(); }, null, 2000, 2000);

            Log.Write("server", "fabriques actives, création de la fenêtre");
            var form = new StatusForm();
            if (StartedByCOM) form.WindowState = FormWindowState.Minimized;
            Log.Write("server", "boucle de messages démarrée");
            try { Application.Run(form); Log.Write("server", "boucle de messages terminée"); }
            catch (Exception ex) { Log.Write("server", "PLANTAGE : " + ex); throw; }
            finally
            {
                gcTimer.Dispose();
                ClassFactory.SuspendAll();
                foreach (var f in factories) f.Revoke();
                Hub.Shutdown();
            }
            return 0;
        }
    }
}
