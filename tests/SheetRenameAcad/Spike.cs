using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using HvacAiCadAddin.SheetSets;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace SheetRenameAcad
{
    // S0 spike of docs/SHEET_RENAME_PLAN.md. Folder: SSSPIKE_DIR; log: SSSPIKE_DIR\spike.log.
    public class Spike
    {
        private static string Dir { get { return Environment.GetEnvironmentVariable("SSSPIKE_DIR"); } }

        private static void Log(string text)
        {
            File.AppendAllText(Path.Combine(Dir, "spike.log"), text + Environment.NewLine, new UTF8Encoding(false));
        }

        private static void Guard(string name, Action body)
        {
            Log("== " + name);
            try { body(); }
            catch (System.Exception ex) { Log("EXCEPTION " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace); }
        }

        internal static void WithWorking(Database db, Action body)
        {
            Database previous = HostApplicationServices.WorkingDatabase;
            try
            {
                HostApplicationServices.WorkingDatabase = db;
                body();
            }
            finally
            {
                HostApplicationServices.WorkingDatabase = previous;
            }
        }

        internal static List<KeyValuePair<string, string>> Layouts(Database db)
        {
            List<KeyValuePair<string, string>> list = new List<KeyValuePair<string, string>>();
            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                DBDictionary dict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
                foreach (DBDictionaryEntry e in dict)
                {
                    Layout layout = (Layout)tr.GetObject(e.Value, OpenMode.ForRead);
                    list.Add(new KeyValuePair<string, string>(e.Key + "|" + layout.LayoutName, layout.Handle.ToString()));
                }

                tr.Commit();
            }

            return list;
        }

        [CommandMethod("SSSPIKEBUILD")]
        public void Build()
        {
            Guard("build dwgs", () =>
            {
                string[][] specs = { new[] { "A.dwg", "L-A1", "L-A2" }, new[] { "B.dwg", "L-B1" }, new[] { "C.dwg", "L-C1" } };
                foreach (string[] spec in specs)
                {
                    using (Database db = new Database(true, true))
                    {
                        Log("new db layouts: " + string.Join(", ", Layouts(db).ConvertAll(k => k.Key)));
                        WithWorking(db, () =>
                        {
                            LayoutManager lm = LayoutManager.Current;
                            List<string> existing = Layouts(db).ConvertAll(k => k.Key.Split('|')[0]).FindAll(n => !n.Equals("Model", StringComparison.OrdinalIgnoreCase));
                            for (int i = 1; i < spec.Length; i++)
                            {
                                if (i - 1 < existing.Count)
                                    lm.RenameLayout(existing[i - 1], spec[i]);
                                else
                                    lm.CreateLayout(spec[i]);
                            }

                            for (int i = spec.Length - 1; i < existing.Count; i++)
                                lm.DeleteLayout(existing[i]);
                        });
                        Log(spec[0] + " layouts: " + string.Join(", ", Layouts(db).ConvertAll(k => k.Key + "#" + k.Value)));
                        db.SaveAs(Path.Combine(Dir, spec[0]), DwgVersion.Current);
                    }
                }
            });

            Guard("build dst", () =>
            {
                ISmSheetSetMgr mgr = SmFactory.Manager();
                Log("manager route: " + SmFactory.LastRoute);
                string dst = Path.Combine(Dir, "Spike.dst");
                if (File.Exists(dst))
                    File.Delete(dst);
                ISmDatabase db = mgr.CreateDatabase(dst, "", true);
                Log("created; lock status " + db.GetLockStatus());
                db.LockDb(db);
                Log("after LockDb: " + db.GetLockStatus());
                bool commit = false;
                try
                {
                    ISmSheetSet set = db.GetSheetSet();
                    set.SetName("Spike Set");
                    ISmSubset mech = set.CreateSubset("Mech", "");
                    Log("subset created, type " + mech.GetTypeName());
                    string[][] sheets =
                    {
                        new[] { "A.dwg", "L-A1", "01", "Title A1", "" },
                        new[] { "A.dwg", "L-A2", "02", "Title A2", "" },
                        new[] { "B.dwg", "L-B1", "03", "Title B1", "Mech" },
                        new[] { "C.dwg", "L-C1", "04", "Title C1", "Mech" }
                    };
                    foreach (string[] s in sheets)
                    {
                        string dwg = Path.Combine(Dir, s[0]);
                        string handle = null;
                        using (Database side = new Database(false, true))
                        {
                            side.ReadDwgFile(dwg, FileOpenMode.OpenForReadAndAllShare, true, "");
                            foreach (var kv in Layouts(side))
                                if (kv.Key.StartsWith(s[1] + "|", StringComparison.Ordinal))
                                    handle = kv.Value;
                        }

                        ISmLayoutReference lr = SmFactory.NewLayoutReference();
                        Log("layout ref route: " + SmFactory.LastRoute);
                        lr.InitNew((ISmPersist)db);
                        lr.SetFileName(dwg);
                        lr.SetName(s[1]);
                        lr.SetAcDbHandle(handle);
                        ISmSheet sheet;
                        if (s[4].Length > 0)
                        {
                            sheet = mech.ImportSheet(lr);
                            sheet.SetNumber(s[2]);
                            sheet.SetTitle(s[3]);
                            mech.InsertComponent((ISmComponent)sheet, null);
                        }
                        else
                        {
                            sheet = set.ImportSheet(lr);
                            sheet.SetNumber(s[2]);
                            sheet.SetTitle(s[3]);
                            set.InsertComponent((ISmComponent)sheet, null);
                        }

                        Log("imported " + s[1] + ": name=" + sheet.GetName() + " title=" + sheet.GetTitle() + " number=" + sheet.GetNumber());
                    }

                    commit = true;
                }
                finally
                {
                    db.UnlockDb(db, commit);
                    Log("unlocked commit=" + commit + " status " + db.GetLockStatus());
                }

                mgr.Close(db);
                Log("dst size " + new FileInfo(dst).Length);
            });
        }

        [CommandMethod("SSSPIKEDUMP")]
        public void DumpCommand()
        {
            Guard("dump", () =>
            {
                ISmSheetSetMgr mgr = SmFactory.Manager();
                Log("manager route: " + SmFactory.LastRoute);
                ListOpen(mgr, "before open");
                string dst = Environment.GetEnvironmentVariable("SSSPIKE_DST") ?? Path.Combine(Dir, "Spike.dst");
                ISmDatabase db = SmFactory.FindOpen(mgr, dst);
                Log("FindOpenDatabase: " + (db != null));
                bool opened = false;
                if (db == null)
                {
                    db = mgr.OpenDatabase(dst, false);
                    opened = true;
                }

                ListOpen(mgr, "after open");
                Log("set: " + db.GetSheetSet().GetName() + " file " + db.GetFileName());
                Walk(db.GetSheetSet().GetSheetEnumerator(), 0);
                foreach (string dwg in new[] { "A.dwg", "B.dwg", "C.dwg" })
                {
                    using (Database side = new Database(false, true))
                    {
                        side.ReadDwgFile(Path.Combine(Dir, dwg), FileOpenMode.OpenForReadAndAllShare, true, "");
                        Log(dwg + " layouts: " + string.Join(", ", Layouts(side).ConvertAll(k => k.Key + "#" + k.Value)));
                    }
                }

                if (opened)
                    mgr.Close(db);
                ListOpen(mgr, "after close");
            });
        }

        private static void ListOpen(ISmSheetSetMgr mgr, string when)
        {
            ISmEnumDatabase e = mgr.GetDatabaseEnumerator();
            List<string> names = new List<string>();
            ISmDatabase d;
            while ((d = e.Next()) != null)
                names.Add(d.GetFileName());
            Log("open databases " + when + ": " + names.Count + " " + string.Join("; ", names));
        }

        private static void Walk(ISmEnumComponent e, int depth)
        {
            ISmComponent c;
            while ((c = e.Next()) != null)
            {
                string type = c.GetTypeName();
                ISmSheet sheet = c as ISmSheet;
                ISmSubset subset = c as ISmSubset;
                if (sheet != null)
                {
                    ISmLayoutReference lr = sheet.GetLayout();
                    Log(new string(' ', depth * 2) + type + " number=" + sheet.GetNumber() + " title=" + sheet.GetTitle() + " name=" + sheet.GetName()
                        + " layout=" + lr.GetName() + " file=" + lr.GetFileName() + " resolved=" + lr.ResolveFileName() + " handle=" + lr.GetAcDbHandle()
                        + " id=" + c.GetObjectId().GetHandle());
                }
                else if (subset != null)
                {
                    Log(new string(' ', depth * 2) + type + " name=" + subset.GetName() + " id=" + c.GetObjectId().GetHandle());
                    Walk(subset.GetSheetEnumerator(), depth + 1);
                }
                else
                {
                    Log(new string(' ', depth * 2) + "other " + type);
                }
            }
        }

        [CommandMethod("SSSPIKERENAME")]
        public void Rename()
        {
            Guard("rename", () =>
            {
                ISmSheetSetMgr mgr = SmFactory.Manager();
                string dst = Path.Combine(Dir, "Spike.dst");
                ISmDatabase db = SmFactory.FindOpen(mgr, dst) ?? mgr.OpenDatabase(dst, false);
                Dictionary<string, string> idByLayout = new Dictionary<string, string>();
                Collect(db.GetSheetSet().GetSheetEnumerator(), idByLayout);
                Log("ids: " + string.Join(", ", new List<string>(idByLayout.Keys).ConvertAll(k => k + "=" + idByLayout[k])));

                // the DWG renames first (A.dwg is the open document, B.dwg is closed)
                Document doc = Application.DocumentManager.MdiActiveDocument;
                Log("active document: " + (doc == null ? "none" : doc.Name));
                bool openDone = false, closedDone = false;
                try
                {
                    using (doc.LockDocument())
                    {
                        WithWorking(doc.Database, () => LayoutManager.Current.RenameLayout("L-A1", "A1 RENAMED"));
                    }

                    openDone = true;
                    Log("open doc layouts: " + string.Join(", ", Layouts(doc.Database).ConvertAll(k => k.Key + "#" + k.Value)));
                }
                catch (System.Exception ex) { Log("open doc rename failed: " + ex.Message); }

                try
                {
                    string b = Path.Combine(Dir, "B.dwg");
                    using (Database side = new Database(false, true))
                    {
                        side.ReadDwgFile(b, FileOpenMode.OpenForReadAndWriteNoShare, true, "");
                        side.CloseInput(true);
                        DwgVersion version = side.OriginalFileVersion;
                        WithWorking(side, () => LayoutManager.Current.RenameLayout("L-B1", "B1 RENAMED"));
                        side.SaveAs(b, version);
                        Log("closed dwg saved in " + version);
                    }

                    closedDone = true;
                }
                catch (System.Exception ex) { Log("closed dwg rename failed: " + ex.GetType().Name + " " + ex.Message); }

                Log("lock status before " + db.GetLockStatus());
                db.LockDb(db);
                Log("lock status after " + db.GetLockStatus());
                bool commit = false;
                try
                {
                    ISmSheet s1 = (ISmSheet)db.FindObject(idByLayout["L-A1"]);
                    Log("s1 before: name=" + s1.GetName() + " title=" + s1.GetTitle());
                    s1.SetTitle("New Title A1");
                    s1.SetNumber("M-01");
                    Log("s1 after SetTitle: name=" + s1.GetName() + " title=" + s1.GetTitle());
                    if (openDone)
                        s1.GetLayout().SetName("A1 RENAMED");
                    if (closedDone)
                        ((ISmSheet)db.FindObject(idByLayout["L-B1"])).GetLayout().SetName("B1 RENAMED");
                    try { db.UpdateInMemoryDwgHints(); Log("UpdateInMemoryDwgHints ok"); }
                    catch (System.Exception ex) { Log("UpdateInMemoryDwgHints: " + ex.Message); }
                    commit = true;
                }
                finally
                {
                    db.UnlockDb(db, commit);
                    Log("unlocked commit=" + commit + " status " + db.GetLockStatus());
                }

                mgr.Close(db);
            });
        }

        private static void Collect(ISmEnumComponent e, Dictionary<string, string> idByLayout)
        {
            ISmComponent c;
            while ((c = e.Next()) != null)
            {
                ISmSheet sheet = c as ISmSheet;
                ISmSubset subset = c as ISmSubset;
                if (sheet != null)
                    idByLayout[sheet.GetLayout().GetName()] = c.GetObjectId().GetHandle();
                else if (subset != null)
                    Collect(subset.GetSheetEnumerator(), idByLayout);
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string name);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Ansi)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);

        [System.Runtime.InteropServices.DllImport("ole32.dll")]
        private static extern int CoGetClassObject(ref Guid clsid, int context, IntPtr server, ref Guid iid, out IntPtr factory);

        [System.Runtime.InteropServices.UnmanagedFunctionPointer(System.Runtime.InteropServices.CallingConvention.StdCall)]
        private delegate int Gco(ref Guid clsid, ref Guid iid, out IntPtr factory);

        [CommandMethod("SSSPIKEPROBE")]
        public void Probe()
        {
            Guard("probe", () =>
            {
                List<string> modules = new List<string>();
                foreach (System.Diagnostics.ProcessModule m in System.Diagnostics.Process.GetCurrentProcess().Modules)
                {
                    string n = m.ModuleName;
                    if (n.IndexOf("Sm", StringComparison.Ordinal) >= 0 || n.IndexOf("Sheet", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("DST", StringComparison.OrdinalIgnoreCase) >= 0)
                        modules.Add(n);
                }

                Log("modules: " + string.Join(", ", modules));
                IntPtr module = GetModuleHandle(SmGuids.ServerDll);
                Log("server module loaded: " + (module != IntPtr.Zero));
                Guid cf = new Guid("00000001-0000-0000-C000-000000000046");
                Guid unk = new Guid("00000000-0000-0000-C000-000000000046");
                if (module != IntPtr.Zero)
                {
                    Gco g = (Gco)System.Runtime.InteropServices.Marshal.GetDelegateForFunctionPointer(GetProcAddress(module, "DllGetClassObject"), typeof(Gco));
                    List<string> ok = new List<string>();
                    for (uint x = 0xec9232e0; x <= 0xec9233a7; x++)
                    {
                        Guid c = new Guid(string.Format("{0:x8}-5a21-11e7-b72e-bc5ff42ac839", x));
                        IntPtr f;
                        int hr = g(ref c, ref cf, out f);
                        if (hr >= 0) ok.Add(x.ToString("x8"));
                        hr = g(ref c, ref unk, out f);
                        if (hr >= 0) ok.Add(x.ToString("x8") + "(unk)");
                    }

                    Log("DllGetClassObject OK for: " + string.Join(" ", ok));
                }

                Guid mgr = new Guid(SmGuids.SheetSetMgrClass);
                IntPtr factory;
                Log("CoGetClassObject(ALL) mgr: 0x" + CoGetClassObject(ref mgr, 0x17, IntPtr.Zero, ref cf, out factory).ToString("X8"));
                try { ISmSheetSetMgr m2 = SmFactory.Manager(); Log("Manager ok route " + SmFactory.LastRoute); }
                catch (System.Exception ex) { Log("Manager: " + ex.Message); }

                // the CAD's ActiveX application: GetInterfaceObject may know ProgIDs the registry does not
                try
                {
                    Type appType = typeof(Database).Assembly.GetType("Autodesk.AutoCAD.ApplicationServices.Application")
                        ?? Type.GetType("Autodesk.AutoCAD.ApplicationServices.Application, " + typeof(Document).Assembly.FullName);
                    Log("app type: " + (appType == null ? "null" : appType.AssemblyQualifiedName));
                    object app = null;
                    if (appType != null)
                    {
                        System.Reflection.PropertyInfo prop = appType.GetProperty("ZcadApplication") ?? appType.GetProperty("AcadApplication");
                        app = prop == null ? null : prop.GetValue(null, null);
                    }

                    Log("activex app: " + (app != null));
                    if (app != null)
                    {
                        foreach (string progId in new[] { SmGuids.SheetSetMgrProgId, "ZcSmComponents.ZcSmSheetSetMgr", "ZcSmComponents.ZcSmSheetSetMgr.1", "AcSmComponents.AcSmSheetSetMgr.24" })
                        {
                            try
                            {
                                object o = app.GetType().InvokeMember("GetInterfaceObject", System.Reflection.BindingFlags.InvokeMethod, null, app, new object[] { progId });
                                Log("GetInterfaceObject " + progId + ": " + (o != null) + " mgr=" + (o is ISmSheetSetMgr));
                            }
                            catch (System.Exception ex) { Log("GetInterfaceObject " + progId + ": " + (ex.InnerException ?? ex).Message); }
                        }
                    }
                }
                catch (System.Exception ex) { Log("activex probe: " + ex.Message); }
            });
        }

        [CommandMethod("SSSPIKENAMES")]
        public void Names()
        {
            Guard("names", () =>
            {
                string[] names = { "A", " A", "A ", "A B", "A|B", "A`B", "A=B", "A,B", "A;B", "A:B", "A?B", "A*B", "A<B", "A>B", "A/B", "A\\B", "A\"B", "A'B", "A.B", "A-B_C", "A#B", "A~B", "Model", "MODEL", "", new string('x', 255), new string('x', 256), "Máº·t báº±ng táº§ng 1", "A\tB" };
                foreach (string n in names)
                {
                    string result;
                    try { SymbolUtilityServices.ValidateSymbolName(n, false); result = "ok"; }
                    catch (System.Exception ex) { result = "ERR " + ex.Message; }
                    Log("name [" + n.Replace("\t", "\\t") + "] len " + n.Length + ": " + result);
                }

                // what LayoutManager accepts on a side database
                using (Database db = new Database(true, true))
                {
                    WithWorking(db, () =>
                    {
                        string current = Layouts(db).ConvertAll(k => k.Key.Split('|')[0]).Find(x => !x.Equals("Model", StringComparison.OrdinalIgnoreCase));
                        foreach (string n in new[] { " Lead", "Trail ", "A`B", "A=B", "Model", new string('y', 255), new string('y', 256), "lower", "LOWER" })
                        {
                            try { LayoutManager.Current.RenameLayout(current, n); Log("rename to [" + n + "] ok"); current = n; }
                            catch (System.Exception ex) { Log("rename to [" + n + "] ERR " + ex.Message); }
                        }
                    });
                }
            });
        }
    }
}
