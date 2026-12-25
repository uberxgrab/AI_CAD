using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using HvacAiCadAddin.SheetSets;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace SheetRenameAcad
{
    // Headless tests of HVACSHEETRENAME (run-tests.ps1). Environment:
    //   HVACSR_DIR       the scenario folder: SRTESTBUILD writes A.dwg, B.dwg, C.dwg and Set.dst there
    //   HVACSR_READONLY  comma list of DWG names SRTESTBUILD makes read-only
    //   HVACSR_LOG       PASS / FAIL / INFO / SUMMARY lines
    //   HVACSR_EXPECT    expectations of SRTESTCHECK (one per line, see Check below)
    //   HVACSR_AFTER     expectations of SRTESTAFTER, in the process that ran the command: "open <n>" (sheet sets open in the manager),
    //                    "doc <layouts>" (layouts of the active document, sorted, Model left out)
    // The sample set, in Sheet Set Manager order: 01 Ground floor (A.dwg, L-A1), 02 First floor (A.dwg, L-A2), subset Mech:
    // 03 Chiller plant (B.dwg, L-B1), 04 Roof plant (C.dwg, L-C1). A.dwg also has a layout "Spare" that is not in the set.
    public class Tests
    {
        private static string Dir { get { return Environment.GetEnvironmentVariable("HVACSR_DIR"); } }
        private static string DstPath { get { return Path.Combine(Dir, "Set.dst"); } }
        private static int passed, failed;

        private static void Log(string text)
        {
            string path = Environment.GetEnvironmentVariable("HVACSR_LOG") ?? Path.Combine(Path.GetTempPath(), "hvacsr.log");
            File.AppendAllText(path, text + Environment.NewLine, new UTF8Encoding(false));
        }

        private static void Check(string name, bool ok, string detail)
        {
            if (ok) { passed++; Log("PASS " + name); }
            else { failed++; Log("FAIL " + name + " :: " + detail); }
        }

        private static void Equal(string name, string expected, string actual)
        {
            Check(name, expected == actual, "expected [" + expected + "] actual [" + actual + "]");
        }

        private static void Guard(string name, Action body)
        {
            try { body(); }
            catch (System.Exception ex) { failed++; Log("FAIL " + name + " :: " + ex.GetType().Name + ": " + ex.Message + " " + ex.StackTrace); }
        }

        [CommandMethod("SRTESTBUILD")]
        public void Build()
        {
            Guard("build", () =>
            {
                Directory.CreateDirectory(Dir);
                string[][] dwgs = { new[] { "A.dwg", "L-A1", "L-A2", "Spare" }, new[] { "B.dwg", "L-B1" }, new[] { "C.dwg", "L-C1" } };
                Dictionary<string, string> handles = new Dictionary<string, string>();
                foreach (string[] spec in dwgs)
                {
                    using (Database db = new Database(true, true))
                    {
                        Spike.WithWorking(db, () =>
                        {
                            LayoutManager lm = LayoutManager.Current;
                            List<string> existing = Spike.Layouts(db).ConvertAll(k => k.Key.Split('|')[0]).FindAll(n => !n.Equals("Model", StringComparison.OrdinalIgnoreCase));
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
                        foreach (KeyValuePair<string, string> layout in Spike.Layouts(db))
                            handles[spec[0] + "|" + layout.Key.Split('|')[0]] = layout.Value;
                        db.SaveAs(Path.Combine(Dir, spec[0]), DwgVersion.Current);
                    }
                }

                ISmSheetSetMgr manager = SmFactory.Manager();
                if (File.Exists(DstPath))
                    File.Delete(DstPath);
                ISmDatabase set = manager.CreateDatabase(DstPath, "", true);
                set.LockDb(set);
                bool commit = false;
                try
                {
                    ISmSheetSet sheetSet = set.GetSheetSet();
                    sheetSet.SetName("HVACSHEETRENAME test");
                    ISmSubset mech = sheetSet.CreateSubset("Mech", "");
                    // InsertComponent(x, null) inserts at the START, so each parent gets its sheets in reverse order.
                    Add(set, mech, null, "C.dwg", "L-C1", "04", "Roof plant", handles);
                    Add(set, mech, null, "B.dwg", "L-B1", "03", "Chiller plant", handles);
                    Add(set, null, sheetSet, "A.dwg", "L-A2", "02", "First floor", handles);
                    Add(set, null, sheetSet, "A.dwg", "L-A1", "01", "Ground floor", handles);
                    commit = true;
                }
                finally
                {
                    set.UnlockDb(set, commit);
                }

                manager.Close(set);
                string readOnly = Environment.GetEnvironmentVariable("HVACSR_READONLY") ?? "";
                foreach (string name in readOnly.Split(',').Select(n => n.Trim()).Where(n => n.Length > 0))
                    File.SetAttributes(Path.Combine(Dir, name), File.GetAttributes(Path.Combine(Dir, name)) | FileAttributes.ReadOnly);
                Log("INFO built " + DstPath);
            });
        }

        private static void Add(ISmDatabase set, ISmSubset subset, ISmSheetSet sheetSet, string dwg, string layout, string number, string title,
            Dictionary<string, string> handles)
        {
            ISmLayoutReference reference = SmFactory.NewLayoutReference();
            reference.InitNew((ISmPersist)set);
            reference.SetFileName(Path.Combine(Dir, dwg));
            reference.SetName(layout);
            reference.SetAcDbHandle(handles[dwg + "|" + layout]);
            ISmSheet sheet = subset != null ? subset.ImportSheet(reference) : sheetSet.ImportSheet(reference);
            sheet.SetNumber(number);
            sheet.SetTitle(title);
            if (subset != null)
                subset.InsertComponent((ISmComponent)sheet, null);
            else
                sheetSet.InsertComponent((ISmComponent)sheet, null);
        }

        /// <summary>Opens the test sheet set in the manager and leaves it open, as the Sheet Set Manager palette would.</summary>
        [CommandMethod("SRTESTOPEN")]
        public void OpenSet()
        {
            Guard("open", () =>
            {
                SmFactory.Manager().OpenDatabase(DstPath, false);
                Log("INFO opened " + DstPath);
            });
        }

        [CommandMethod("SRTESTAFTER")]
        public void After()
        {
            Guard("after", () =>
            {
                foreach (string line in Lines("HVACSR_AFTER"))
                {
                    string[] parts = line.Split(new[] { ' ' }, 2);
                    if (parts[0] == "open")
                    {
                        ISmEnumDatabase e = SmFactory.Manager().GetDatabaseEnumerator();
                        int count = 0;
                        while (e.Next() != null)
                            count++;
                        Equal("sheet sets open in the manager after the command", parts[1], count.ToString());
                    }
                    else if (parts[0] == "doc")
                    {
                        Document doc = Application.DocumentManager.MdiActiveDocument;
                        Equal("layouts of the open document " + Path.GetFileName(doc.Name), parts[1], Names(doc.Database));
                    }
                }
            });
        }

        // HVACSR_EXPECT lines:
        //   sheet <k> number=<n>|title=<t>|layout=<l>   the k-th sheet in SSM order (1-based) has these values
        //   order <numbers>                             the sheet numbers in SSM order, comma separated
        //   dwg <name> <layouts>                        the DWG on disk has these layouts (sorted, Model left out)
        //   links <names>                               for each sheet whose DWG is in the list, the layout at the reference's handle has the reference's name
        //   backups <n>                                 that many Set.dst.*.bak files beside the sheet set
        [CommandMethod("SRTESTCHECK")]
        public void CheckAll()
        {
            Guard("check", () =>
            {
                ISmSheetSetMgr manager = SmFactory.Manager();
                ISmDatabase set = manager.OpenDatabase(DstPath, false);
                List<string[]> sheets = new List<string[]>();
                Walk(set.GetSheetSet().GetSheetEnumerator(), sheets);
                Log("INFO sheets: " + string.Join(" ; ", sheets.Select(s => string.Join(",", s))));
                foreach (string line in Lines("HVACSR_EXPECT"))
                {
                    string[] parts = line.Split(new[] { ' ' }, 3);
                    switch (parts[0])
                    {
                        case "sheet":
                            int k = int.Parse(parts[1]);
                            string[] sheet = sheets[k - 1];
                            foreach (string pair in parts[2].Split('|'))
                            {
                                string[] kv = pair.Split(new[] { '=' }, 2);
                                int column = kv[0] == "number" ? 0 : kv[0] == "title" ? 1 : 2;
                                Equal("sheet " + k + " " + kv[0], kv[1], sheet[column]);
                            }

                            break;
                        case "order":
                            Equal("sheet order", parts[1], string.Join(",", sheets.Select(s => s[0])));
                            break;
                        case "dwg":
                            using (Database db = new Database(false, true))
                            {
                                db.ReadDwgFile(Path.Combine(Dir, parts[1]), FileOpenMode.OpenForReadAndAllShare, true, "");
                                Equal("layouts of " + parts[1] + " on disk", parts.Length > 2 ? parts[2] : "", Names(db));
                            }

                            break;
                        case "links":
                            foreach (string[] s in sheets.Where(s => parts[1].Split(',').Contains(Path.GetFileName(s[3]))))
                            {
                                using (Database db = new Database(false, true))
                                {
                                    db.ReadDwgFile(s[3], FileOpenMode.OpenForReadAndAllShare, true, "");
                                    string at = Spike.Layouts(db).Where(l => l.Value == s[4]).Select(l => l.Key.Split('|')[0]).FirstOrDefault();
                                    Equal("sheet " + s[0] + ": the layout at handle " + s[4] + " of " + Path.GetFileName(s[3]) + " has the sheet set's name", s[2], at);
                                }
                            }

                            break;
                        case "backups":
                            Equal("backups of the sheet set", parts[1], Directory.GetFiles(Dir, "Set.dst.*.bak").Length.ToString());
                            break;
                    }
                }

                manager.Close(set);
            });
        }

        [CommandMethod("SRTESTSUMMARY")]
        public void Summary()
        {
            Log("SUMMARY passed=" + passed + " failed=" + failed);
        }

        private static IEnumerable<string> Lines(string variable)
        {
            string path = Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return new string[0];
            return File.ReadAllLines(path, Encoding.UTF8).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("#", StringComparison.Ordinal));
        }

        private static string Names(Database db)
        {
            List<string> names = Spike.Layouts(db).Select(l => l.Key.Split('|')[0]).Where(n => !n.Equals("Model", StringComparison.OrdinalIgnoreCase)).ToList();
            names.Sort(StringComparer.Ordinal);
            return string.Join(",", names);
        }

        // number, title, layout name, DWG, layout handle
        private static void Walk(ISmEnumComponent e, List<string[]> sheets)
        {
            ISmComponent c;
            while ((c = e.Next()) != null)
            {
                ISmSheet sheet = c as ISmSheet;
                ISmSubset subset = c as ISmSubset;
                if (sheet != null)
                {
                    ISmLayoutReference layout = sheet.GetLayout();
                    sheets.Add(new[] { sheet.GetNumber(), sheet.GetTitle(), layout.GetName(), layout.ResolveFileName(), layout.GetAcDbHandle() });
                }
                else if (subset != null)
                    Walk(subset.GetSheetEnumerator(), sheets);
            }
        }
    }
}
