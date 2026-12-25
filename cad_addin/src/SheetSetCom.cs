using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace HvacAiCadAddin.SheetSets
{
    // HVACSHEETRENAME: access to the CAD's Sheet Set Manager through its COM server, declared here by hand (vtable order,
    // flattened from IUnknown, only the prefix that is used) instead of a typed reference to AcSmComponents.Interop.dll, so the
    // same source builds for ZWCAD, whose ZwDST.dll mirrors the AutoCAD interfaces under other GUIDs (docs/SHEET_RENAME_PLAN.md,
    // S0). The interfaces are IUnknown-only (no IDispatch), so late binding with dynamic does not work. Slots named _nn are never
    // called; they only keep the vtable order. Differences between the two CADs: the GUIDs, the ProgID, and two extra slots
    // (Get/SetOverrideSheetPublish) of the ZWCAD subset and sheet set before GetSheetEnumerator.
    internal static class SmGuids
    {
#if ZWCAD
        internal const string Persist = "ec923346-5a21-11e7-b72e-bc5ff42ac839";
        internal const string ObjectId = "ec923347-5a21-11e7-b72e-bc5ff42ac839";
        internal const string Component = "ec923349-5a21-11e7-b72e-bc5ff42ac839";
        internal const string Database = "ec92334a-5a21-11e7-b72e-bc5ff42ac839";
        internal const string Subset = "ec92334b-5a21-11e7-b72e-bc5ff42ac839";
        internal const string SheetSet = "ec92334c-5a21-11e7-b72e-bc5ff42ac839";
        internal const string Sheet = "ec92334d-5a21-11e7-b72e-bc5ff42ac839";
        internal const string LayoutReference = "ec923358-5a21-11e7-b72e-bc5ff42ac839";
        internal const string EnumComponent = "ec92335a-5a21-11e7-b72e-bc5ff42ac839";
        internal const string SheetSetMgr = "ec923369-5a21-11e7-b72e-bc5ff42ac839";
        internal const string EnumDatabase = "ec92336a-5a21-11e7-b72e-bc5ff42ac839";
        internal const string SheetSetMgrClass = "ec923388-5a21-11e7-b72e-bc5ff42ac839";
        internal const string LayoutReferenceClass = "ec92338d-5a21-11e7-b72e-bc5ff42ac839";
        internal const string SheetSetMgrProgId = "ZcSmComponents.ZcSmSheetSetMgr.24";
        internal const string LayoutReferenceProgId = "ZcSmComponents.ZcSmZcDbLayoutReference.24";
        internal const string ServerDll = "ZwDST.dll";
#else
        internal const string Persist = "1a9f1e7f-3134-4b11-ab65-9ca5730ef89b";
        internal const string ObjectId = "a1265f77-7f04-4c4d-91cf-740404156ab0";
        internal const string Component = "50348bbf-d25a-4d6b-96ad-325e35219313";
        internal const string Database = "d36738fc-9364-43e9-be78-865e87b32661";
        internal const string Subset = "3e020b92-d315-43cf-8cc2-101739158782";
        internal const string SheetSet = "85af8c40-bf76-4966-917a-b34739c5fff3";
        internal const string Sheet = "0547b357-bd92-477c-a94d-63297f2b22e5";
        internal const string LayoutReference = "cb75051a-a571-4be1-b30a-bafeee2f825e";
        internal const string EnumComponent = "18509ca0-169a-4554-b954-96179381382e";
        internal const string SheetSetMgr = "ff31d373-6f52-4e66-afa3-2547da803079";
        internal const string EnumDatabase = "05f995ec-1fe5-4876-8581-ef49a9cee7bd";
        internal const string SheetSetMgrClass = "1c3aebb1-823d-4831-980f-c1481311b3a0";
        internal const string LayoutReferenceClass = "519093bc-cc09-4dbc-96c1-351afa3484f5";
        internal const string SheetSetMgrProgId = "AcSmComponents.AcSmSheetSetMgr.24";
        internal const string LayoutReferenceProgId = "AcSmComponents.AcSmAcDbLayoutReference.24";
        internal const string ServerDll = "AcSmComponents.dll";
#endif
    }

    /// <summary>AcSmLockStatus / ZcSmLockStatus (same values on both CADs).</summary>
    internal enum SmLockStatus
    {
        UnLocked = 0,
        LockedLocal = 1,
        LockedRemote = 2,
        LockedReadOnly = 4,
        LockedNotConnected = 8,
        LockedAccessDenied = 16
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid(SmGuids.Persist)]
    internal interface ISmPersist
    {
        void _03(); void _04(); void _05(); void _06();
        [return: MarshalAs(UnmanagedType.BStr)] string GetTypeName();
        void InitNew(ISmPersist owner);
        ISmPersist GetOwner();
        void _10();
        ISmDatabase GetDatabase();
        ISmObjectId GetObjectId();
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid(SmGuids.ObjectId)]
    internal interface ISmObjectId
    {
        [return: MarshalAs(UnmanagedType.BStr)] string GetHandle();
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid(SmGuids.Component)]
    internal interface ISmComponent
    {
        void _03(); void _04(); void _05(); void _06();
        [return: MarshalAs(UnmanagedType.BStr)] string GetTypeName();
        void InitNew(ISmPersist owner);
        ISmPersist GetOwner();
        void _10();
        ISmDatabase GetDatabase();
        ISmObjectId GetObjectId();
        void _13(); void _14();
        [return: MarshalAs(UnmanagedType.BStr)] string GetName();
        void SetName([MarshalAs(UnmanagedType.BStr)] string name);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid(SmGuids.Database)]
    internal interface ISmDatabase
    {
        void _03(); void _04(); void _05(); void _06();
        [return: MarshalAs(UnmanagedType.BStr)] string GetTypeName();
        void InitNew(ISmPersist owner);
        ISmPersist GetOwner();
        void _10();
        ISmDatabase GetDatabase();
        ISmObjectId GetObjectId();
        void _13(); void _14();
        [return: MarshalAs(UnmanagedType.BStr)] string GetName();
        void SetName([MarshalAs(UnmanagedType.BStr)] string name);
        void _17(); void _18(); void _19(); void _20();
        [return: MarshalAs(UnmanagedType.BStr)] string GetFileName();
        void _22(); void _23();
        ISmSheetSet GetSheetSet();
        void LockDb([MarshalAs(UnmanagedType.IUnknown)] object owner);
        void UnlockDb([MarshalAs(UnmanagedType.IUnknown)] object owner, bool commit);
        SmLockStatus GetLockStatus();
        void GetLockOwnerInfo([MarshalAs(UnmanagedType.BStr)] out string userName, [MarshalAs(UnmanagedType.BStr)] out string machineName);
        void _29(); void _30(); void _31(); void _32(); void _33(); void _34();
        ISmPersist FindObject([MarshalAs(UnmanagedType.BStr)] string handle);
        void _36();
        void UpdateInMemoryDwgHints();
    }

    /// <summary>The subset part of the sheet set; ISmSubset and ISmSheetSet have the same prefix under their own IIDs.</summary>
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid(SmGuids.Subset)]
    internal interface ISmSubset
    {
        void _03(); void _04(); void _05(); void _06();
        [return: MarshalAs(UnmanagedType.BStr)] string GetTypeName();
        void InitNew(ISmPersist owner);
        ISmPersist GetOwner();
        void _10();
        ISmDatabase GetDatabase();
        ISmObjectId GetObjectId();
        void _13(); void _14();
        [return: MarshalAs(UnmanagedType.BStr)] string GetName();
        void SetName([MarshalAs(UnmanagedType.BStr)] string name);
        void _17(); void _18(); void _19();
        void _20(); void _21(); void _22(); void _23(); void _24(); void _25();
#if ZWCAD
        void _OverrideSheetPublishGet(); void _OverrideSheetPublishSet();
#endif
        ISmEnumComponent GetSheetEnumerator();
        void _AddNewSheet();
        void InsertComponent(ISmComponent component, ISmComponent before);
        void _InsertComponentAfter();
        ISmSheet ImportSheet(ISmLayoutReference layout);
        void _RemoveSheet();
        ISmSubset CreateSubset([MarshalAs(UnmanagedType.BStr)] string name, [MarshalAs(UnmanagedType.BStr)] string description);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid(SmGuids.SheetSet)]
    internal interface ISmSheetSet
    {
        void _03(); void _04(); void _05(); void _06();
        [return: MarshalAs(UnmanagedType.BStr)] string GetTypeName();
        void InitNew(ISmPersist owner);
        ISmPersist GetOwner();
        void _10();
        ISmDatabase GetDatabase();
        ISmObjectId GetObjectId();
        void _13(); void _14();
        [return: MarshalAs(UnmanagedType.BStr)] string GetName();
        void SetName([MarshalAs(UnmanagedType.BStr)] string name);
        void _17(); void _18(); void _19();
        void _20(); void _21(); void _22(); void _23(); void _24(); void _25();
#if ZWCAD
        void _OverrideSheetPublishGet(); void _OverrideSheetPublishSet();
#endif
        ISmEnumComponent GetSheetEnumerator();
        void _AddNewSheet();
        void InsertComponent(ISmComponent component, ISmComponent before);
        void _InsertComponentAfter();
        ISmSheet ImportSheet(ISmLayoutReference layout);
        void _RemoveSheet();
        ISmSubset CreateSubset([MarshalAs(UnmanagedType.BStr)] string name, [MarshalAs(UnmanagedType.BStr)] string description);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid(SmGuids.Sheet)]
    internal interface ISmSheet
    {
        void _03(); void _04(); void _05(); void _06();
        [return: MarshalAs(UnmanagedType.BStr)] string GetTypeName();
        void InitNew(ISmPersist owner);
        ISmPersist GetOwner();
        void _10();
        ISmDatabase GetDatabase();
        ISmObjectId GetObjectId();
        void _13(); void _14();
        [return: MarshalAs(UnmanagedType.BStr)] string GetName();
        void SetName([MarshalAs(UnmanagedType.BStr)] string name);
        void _17(); void _18(); void _19();
        [return: MarshalAs(UnmanagedType.BStr)] string GetNumber();
        void SetNumber([MarshalAs(UnmanagedType.BStr)] string number);
        [return: MarshalAs(UnmanagedType.BStr)] string GetTitle();
        void SetTitle([MarshalAs(UnmanagedType.BStr)] string title);
        ISmLayoutReference GetLayout();
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid(SmGuids.LayoutReference)]
    internal interface ISmLayoutReference
    {
        void _03(); void _04(); void _05(); void _06();
        [return: MarshalAs(UnmanagedType.BStr)] string GetTypeName();
        void InitNew(ISmPersist owner);
        ISmPersist GetOwner();
        void _10();
        ISmDatabase GetDatabase();
        ISmObjectId GetObjectId();
        void _13(); void _14();
        void SetFileName([MarshalAs(UnmanagedType.BStr)] string fileName);
        [return: MarshalAs(UnmanagedType.BStr)] string GetFileName();
        [return: MarshalAs(UnmanagedType.BStr)] string ResolveFileName();
        void SetAcDbHandle([MarshalAs(UnmanagedType.BStr)] string handle);
        [return: MarshalAs(UnmanagedType.BStr)] string GetAcDbHandle();
        void _20(); void _21(); void _22();
        void SetName([MarshalAs(UnmanagedType.BStr)] string name);
        [return: MarshalAs(UnmanagedType.BStr)] string GetName();
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid(SmGuids.EnumComponent)]
    internal interface ISmEnumComponent
    {
        ISmComponent Next();
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid(SmGuids.EnumDatabase)]
    internal interface ISmEnumDatabase
    {
        ISmDatabase Next();
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid(SmGuids.SheetSetMgr)]
    internal interface ISmSheetSetMgr
    {
        ISmDatabase CreateDatabase([MarshalAs(UnmanagedType.BStr)] string fileName, [MarshalAs(UnmanagedType.BStr)] string templateFileName, bool alwaysCreate);
        ISmDatabase OpenDatabase([MarshalAs(UnmanagedType.BStr)] string fileName, bool failIfAlreadyOpen);
        ISmDatabase FindOpenDatabase([MarshalAs(UnmanagedType.BStr)] string fileName);
        void _06();
        void Close(ISmDatabase database);
        void _08(); void _09(); void _10(); void _11();
        ISmEnumDatabase GetDatabaseEnumerator();
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("00000001-0000-0000-C000-000000000046")]
    internal interface IClassFactoryRaw
    {
        [PreserveSig]
        int CreateInstance(IntPtr outer, ref Guid iid, out IntPtr instance);
        [PreserveSig]
        int LockServer(bool lockServer);
    }

    /// <summary>Creates the COM objects of the sheet set server of the CAD the add-in runs in.</summary>
    internal static class SmFactory
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int DllGetClassObjectFn(ref Guid clsid, ref Guid iid, out IntPtr factory);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string name);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string path);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);

        /// <summary>How the last object was created ("ProgID", "CLSID", "DllGetClassObject"); for the log of the tests.</summary>
        internal static string LastRoute = "";

        /// <summary>The Sheet Set Manager of this process (the one the CAD's palette uses: the server keeps one per process).</summary>
        internal static ISmSheetSetMgr Manager()
        {
            return (ISmSheetSetMgr)Create(SmGuids.SheetSetMgrClass, SmGuids.SheetSetMgrProgId);
        }

        /// <summary>A new layout reference (used to build sheet sets in the tests).</summary>
        internal static ISmLayoutReference NewLayoutReference()
        {
            return (ISmLayoutReference)Create(SmGuids.LayoutReferenceClass, SmGuids.LayoutReferenceProgId);
        }

        /// <summary>
        /// ProgID first, then the CLSID, then (ZWCAD: its server is not registered) the server's own DllGetClassObject, loaded from
        /// the folder of the CAD executable. Throws InvalidOperationException with every reason when all routes fail.
        /// </summary>
        private static object Create(string clsidText, string progId)
        {
            List<string> reasons = new List<string>();
            Guid clsid = new Guid(clsidText);
            try
            {
                Type type = Type.GetTypeFromProgID(progId, false);
                if (type != null)
                {
                    LastRoute = "ProgID";
                    return Activator.CreateInstance(type);
                }

                reasons.Add("ProgID " + progId + " is not registered");
            }
            catch (Exception ex)
            {
                reasons.Add("ProgID " + progId + ": " + ex.Message);
            }

            try
            {
                Type type = Type.GetTypeFromCLSID(clsid, false);
                if (type != null)
                {
                    object made = Activator.CreateInstance(type);
                    LastRoute = "CLSID";
                    return made;
                }
            }
            catch (Exception ex)
            {
                reasons.Add("CLSID " + clsidText + ": " + ex.Message);
            }

            try
            {
                object made = FromServerDll(clsid);
                LastRoute = "DllGetClassObject";
                return made;
            }
            catch (Exception ex)
            {
                reasons.Add(SmGuids.ServerDll + ": " + ex.Message);
            }

            throw new InvalidOperationException("The sheet set server of this CAD could not be started (" + string.Join("; ", reasons) + ").");
        }

        private static object FromServerDll(Guid clsid)
        {
            IntPtr module = GetModuleHandle(SmGuids.ServerDll);
            if (module == IntPtr.Zero)
            {
                string exeFolder = Path.GetDirectoryName(System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName);
                module = LoadLibrary(Path.Combine(exeFolder, SmGuids.ServerDll));
            }

            if (module == IntPtr.Zero)
                throw new InvalidOperationException("cannot load it (error " + Marshal.GetLastWin32Error() + ")");

            IntPtr entry = GetProcAddress(module, "DllGetClassObject");
            if (entry == IntPtr.Zero)
                throw new InvalidOperationException("it has no DllGetClassObject");

            DllGetClassObjectFn getClassObject = (DllGetClassObjectFn)Marshal.GetDelegateForFunctionPointer(entry, typeof(DllGetClassObjectFn));
            Guid factoryIid = typeof(IClassFactoryRaw).GUID;
            IntPtr factoryPointer;
            int hr = getClassObject(ref clsid, ref factoryIid, out factoryPointer);
            if (hr < 0 || factoryPointer == IntPtr.Zero)
                throw new InvalidOperationException("DllGetClassObject failed (0x" + hr.ToString("X8") + ")");

            IClassFactoryRaw factory = (IClassFactoryRaw)Marshal.GetObjectForIUnknown(factoryPointer);
            Marshal.Release(factoryPointer);
            Guid unknown = new Guid("00000000-0000-0000-C000-000000000046");
            IntPtr instance;
            hr = factory.CreateInstance(IntPtr.Zero, ref unknown, out instance);
            Marshal.ReleaseComObject(factory);
            if (hr < 0 || instance == IntPtr.Zero)
                throw new InvalidOperationException("CreateInstance failed (0x" + hr.ToString("X8") + ")");

            object made = Marshal.GetObjectForIUnknown(instance);
            Marshal.Release(instance);
            return made;
        }

        /// <summary>The open sheet set of that file, or null (FindOpenDatabase fails with E_FAIL instead of answering null).</summary>
        internal static ISmDatabase FindOpen(ISmSheetSetMgr manager, string fileName)
        {
            try
            {
                return manager.FindOpenDatabase(fileName);
            }
            catch (COMException)
            {
                return null;
            }
        }

        /// <summary>Releases a runtime callable wrapper; null and plain objects are ignored.</summary>
        internal static void Release(object value)
        {
            if (value != null && Marshal.IsComObject(value))
                Marshal.ReleaseComObject(value);
        }
    }
}
