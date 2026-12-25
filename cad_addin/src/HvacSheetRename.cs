using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using HvacAiCadAddin.SheetSets;

namespace HvacAiCadAddin.Commands
{
    // HVACSHEETRENAME (docs/SHEET_RENAME_PLAN.md): renames the titles, numbers or layout names of many sheets of a sheet set at once, from a
    // pattern or a find / replace (SheetRenameCore.cs), through the Sheet Set Manager's COM server (SheetSetCom.cs). The sheets selected
    // in the SSM palette cannot be read by any API, so the dialog lists the sheets again. Not undoable with U.
    // AutoCAD only: ZWCAD 2026 offers no Sheet Set Manager object to add-ins (plan section 2), so there the command says it is not supported.
    // Test mode (HVACAI_TEST=1): the dialog is accepted with its settings (HVACAI_TEST_SETTINGS\HVACSHEETRENAME.settings) and every sheet
    // selected, or only those whose current number is in HVACAI_TEST_SHEETS (comma list); the report goes to the command line only.
    public class HvacSheetRenameCommand
    {
        [CommandMethod("HVACSHEETRENAME", CommandFlags.Modal)]
        public void HvacSheetRename()
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            if (document == null)
                return;

            try
            {
                Run(document.Editor);
            }
            catch (System.Exception ex)
            {
                document.Editor.WriteMessage("{0}", "\nHVACSHEETRENAME stopped: " + ex.Message);
                TestMode.Log("sheetrename stopped: " + ex);
            }
        }

        private static void Run(Editor editor)
        {
            Action<string> log = text => editor.WriteMessage("{0}", text);
            ISmSheetSetMgr manager;
            try
            {
                manager = SmFactory.Manager();
            }
            catch (InvalidOperationException ex)
            {
#if ZWCAD
                log("\nHVACSHEETRENAME is not supported on ZWCAD 2026: its sheet set server (ZwDST.dll) gives add-ins no Sheet Set Manager object, so the sheets cannot be read or renamed. Rename them in the Sheet Set Manager.");
                TestMode.Log("sheetrename not supported: " + ex.Message);
#else
                log("\nHVACSHEETRENAME: " + ex.Message);
#endif
                return;
            }

            List<OpenSheetSet> sets = new List<OpenSheetSet>();
            OpenSheetSet own = null;
            try
            {
                sets = SheetSetAccess.OpenSets(manager);
                if (sets.Count == 0)
                {
                    log("\nNo sheet set is open in the Sheet Set Manager.");
                    string path = AskSheetSetFile(editor);
                    if (path == null)
                        return;
                    ISmDatabase opened = manager.OpenDatabase(path, false);
                    own = SheetSetAccess.Describe(opened, true);
                    sets.Add(own);
                }

                SheetRenameSettings settings = SheetRenameSettingsStore.Load();
                using (SheetRenameForm form = new SheetRenameForm(sets, settings, SheetRenameOperation.DwgInfo, TestSelection()))
                {
                    if (DialogHost.ShowModal(form) != DialogResult.OK)
                    {
                        log("\nHVACSHEETRENAME cancelled: nothing was changed.");
                        return;
                    }

                    SheetRenameSettingsStore.Save(form.Settings);
                    SheetRenameOutcome outcome = SheetRenameOperation.Apply(form.ChosenSet, form.Entries, form.Rows, form.Settings.Field);
                    string report = outcome.Text();
                    log("\nHVACSHEETRENAME: " + report.Replace("\n", "\n  "));
                    TestMode.Log("sheetrename " + report.Replace("\n", " | "));
                    if (!TestMode.Enabled)
                        MessageBox.Show(report, "HVACSHEETRENAME", MessageBoxButtons.OK,
                            outcome.Skipped.Count > 0 || outcome.Aborted != null ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
                }
            }
            finally
            {
                if (own != null)
                {
                    try
                    {
                        manager.Close(own.Database);
                    }
                    catch (System.Exception ex)
                    {
                        log("\nThe sheet set opened for HVACSHEETRENAME could not be closed: " + ex.Message);
                    }
                }

                foreach (OpenSheetSet set in sets)
                    SmFactory.Release(set.Database);
                SmFactory.Release(manager);
            }
        }

        private static string AskSheetSetFile(Editor editor)
        {
            bool commandLine = TestMode.Enabled;
            try
            {
                commandLine = commandLine || Convert.ToInt32(Application.GetSystemVariable("FILEDIA"), CultureInfo.InvariantCulture) == 0;
            }
            catch (System.Exception)
            {
            }

            PromptOpenFileOptions options = new PromptOpenFileOptions("\nSheet set file (.dst) to open")
            {
                Filter = "Sheet set (*.dst)|*.dst",
                PreferCommandLine = commandLine
            };
            PromptFileNameResult result = editor.GetFileNameForOpen(options);
            if (result.Status != PromptStatus.OK || string.IsNullOrWhiteSpace(result.StringResult))
                return null;
            string path = result.StringResult.Trim().Trim('"');
            if (!File.Exists(path))
            {
                editor.WriteMessage("{0}", "\nThe file " + path + " does not exist.");
                return null;
            }

            return path;
        }

        private static ICollection<string> TestSelection()
        {
            if (!TestMode.Enabled)
                return null;
            string numbers = Environment.GetEnvironmentVariable("HVACAI_TEST_SHEETS");
            if (string.IsNullOrWhiteSpace(numbers))
                return null;
            return new HashSet<string>(numbers.Split(',').Select(n => n.Trim()).Where(n => n.Length > 0), StringComparer.Ordinal);
        }
    }

    /// <summary>Reads and writes the HVACSHEETRENAME values in %APPDATA%\HvacAiCadAddin\HVACSHEETRENAME.settings.</summary>
    internal static class SheetRenameSettingsStore
    {
        private const string FileName = "HVACSHEETRENAME.settings";

        private static string SettingsPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HvacAiCadAddin", FileName); }
        }

        internal static SheetRenameSettings Load()
        {
            if (TestMode.Enabled)
                return TestMode.LoadSettings(FileName, SheetRenameSettings.Deserialize, new SheetRenameSettings());
            try
            {
                if (File.Exists(SettingsPath))
                    return SheetRenameSettings.Deserialize(File.ReadAllText(SettingsPath));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            return new SheetRenameSettings();
        }

        internal static void Save(SheetRenameSettings settings)
        {
            if (TestMode.Enabled)
                return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
                File.WriteAllText(SettingsPath, settings.Serialize());
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>A sheet set open in the Sheet Set Manager.</summary>
    internal sealed class OpenSheetSet
    {
        internal ISmDatabase Database;
        internal string FileName = "";
        internal string Name = "";
        /// <summary>Opened by this command (closed again at the end).</summary>
        internal bool OpenedHere;

        public override string ToString()
        {
            return (Name.Length > 0 ? Name + "  -  " : "") + FileName;
        }
    }

    /// <summary>Reads the sheet sets and sheets through the COM server.</summary>
    internal static class SheetSetAccess
    {
        internal static List<OpenSheetSet> OpenSets(ISmSheetSetMgr manager)
        {
            List<OpenSheetSet> sets = new List<OpenSheetSet>();
            ISmEnumDatabase enumerator = manager.GetDatabaseEnumerator();
            try
            {
                ISmDatabase database;
                while ((database = enumerator.Next()) != null)
                    sets.Add(Describe(database, false));
            }
            finally
            {
                SmFactory.Release(enumerator);
            }

            return sets;
        }

        internal static OpenSheetSet Describe(ISmDatabase database, bool openedHere)
        {
            OpenSheetSet set = new OpenSheetSet { Database = database, OpenedHere = openedHere, FileName = database.GetFileName() ?? "" };
            ISmSheetSet sheetSet = database.GetSheetSet();
            try
            {
                set.Name = sheetSet.GetName() ?? "";
            }
            finally
            {
                SmFactory.Release(sheetSet);
            }

            return set;
        }

        /// <summary>The sheets and subsets in Sheet Set Manager order.</summary>
        internal static List<SheetEntry> ReadEntries(ISmDatabase database)
        {
            List<SheetEntry> entries = new List<SheetEntry>();
            ISmSheetSet sheetSet = database.GetSheetSet();
            try
            {
                Walk(sheetSet.GetSheetEnumerator(), 0, entries);
            }
            finally
            {
                SmFactory.Release(sheetSet);
            }

            return entries;
        }

        private static void Walk(ISmEnumComponent enumerator, int depth, List<SheetEntry> entries)
        {
            try
            {
                ISmComponent component;
                while ((component = enumerator.Next()) != null)
                {
                    try
                    {
                        ISmSheet sheet = component as ISmSheet;
                        ISmSubset subset = sheet == null ? component as ISmSubset : null;
                        if (sheet != null)
                            entries.Add(ReadSheet(sheet, component, depth));
                        else if (subset != null)
                        {
                            entries.Add(new SheetEntry { Id = Id(component), IsSubset = true, Depth = depth, Name = subset.GetName() ?? "" });
                            Walk(subset.GetSheetEnumerator(), depth + 1, entries);
                        }
                    }
                    finally
                    {
                        SmFactory.Release(component);
                    }
                }
            }
            finally
            {
                SmFactory.Release(enumerator);
            }
        }

        private static SheetEntry ReadSheet(ISmSheet sheet, ISmComponent component, int depth)
        {
            SheetEntry entry = new SheetEntry
            {
                Id = Id(component),
                Depth = depth,
                Number = sheet.GetNumber() ?? "",
                Title = sheet.GetTitle() ?? ""
            };
            ISmLayoutReference layout = sheet.GetLayout();
            if (layout == null)
                return entry;
            try
            {
                entry.Layout = layout.GetName() ?? "";
                string path = null;
                try
                {
                    path = layout.ResolveFileName();
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                }

                entry.DwgPath = string.IsNullOrWhiteSpace(path) ? (layout.GetFileName() ?? "") : path;
            }
            finally
            {
                SmFactory.Release(layout);
            }

            return entry;
        }

        private static string Id(ISmComponent component)
        {
            ISmObjectId id = component.GetObjectId();
            try
            {
                return id.GetHandle() ?? "";
            }
            finally
            {
                SmFactory.Release(id);
            }
        }

        internal static ISmSheet FindSheet(ISmDatabase database, string id)
        {
            ISmPersist found = database.FindObject(id);
            ISmSheet sheet = found as ISmSheet;
            if (sheet == null)
                throw new InvalidOperationException("the sheet is no longer in the sheet set");
            return sheet;
        }
    }

    /// <summary>What Apply did.</summary>
    internal sealed class SheetRenameOutcome
    {
        internal int Changed;
        internal readonly List<KeyValuePair<string, string>> Skipped = new List<KeyValuePair<string, string>>();
        internal string Backup;
        /// <summary>Set when nothing was changed at all (the sheet set is locked, the backup failed).</summary>
        internal string Aborted;
        /// <summary>Drawings open in the CAD whose layouts were renamed: the user saves them.</summary>
        internal readonly List<string> DrawingsToSave = new List<string>();
        internal readonly List<string> Notes = new List<string>();

        internal string Text()
        {
            if (Aborted != null)
                return "nothing was changed: " + Aborted;
            string text = SheetRename.Report(Changed, Skipped);
            if (Backup != null)
                text += "\nBackup of the sheet set: " + Backup;
            if (DrawingsToSave.Count > 0)
                text += "\nRenamed in open drawings that are NOT saved (save them): " + string.Join(", ", DrawingsToSave.Select(Path.GetFileName));
            foreach (string note in Notes)
                text += "\n" + note;
            return text;
        }
    }

    /// <summary>The steps of HVACSHEETRENAME that read DWGs and write the sheet set and the DWGs.</summary>
    internal static class SheetRenameOperation
    {
        /// <summary>The state of a DWG for the checks of the dialog (never throws).</summary>
        internal static SheetDwgInfo DwgInfo(string path)
        {
            SheetDwgInfo info = new SheetDwgInfo();
            try
            {
                info.Exists = File.Exists(path);
                if (!info.Exists)
                    return info;
                Document document = OpenDocument(path);
                if (document != null)
                {
                    info.OpenInCad = true;
                    info.Layouts = LayoutNames(document.Database);
                    return info;
                }

                info.ReadOnly = (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0;
                if (info.ReadOnly)
                    return info;
                info.Problem = WriteProblem(path);
                if (info.Problem != null)
                    return info;
                using (Database side = new Database(false, true))
                {
                    side.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, "");
                    info.Layouts = LayoutNames(side);
                }
            }
            catch (System.Exception ex)
            {
                info.Problem = "the DWG file cannot be read (" + ex.Message + ")";
            }

            return info;
        }

        /// <summary>
        /// Applies the planned rows: backs up the .dst, locks the sheet set (nothing changes when it is locked by someone else), renames the
        /// layouts in their DWGs first and only then the layout references, or sets the titles / numbers; unlocks with commit.
        /// </summary>
        internal static SheetRenameOutcome Apply(OpenSheetSet set, IList<SheetEntry> entries, IList<SheetRenameRow> rows, SheetField field)
        {
            SheetRenameOutcome outcome = new SheetRenameOutcome();
            Dictionary<string, SheetEntry> entryById = entries.Where(e => !e.IsSubset).GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First());
            List<SheetRenameRow> applied = new List<SheetRenameRow>();
            foreach (SheetRenameRow row in rows)
            {
                if (row.Applies)
                    applied.Add(row);
                else
                    outcome.Skipped.Add(new KeyValuePair<string, string>(Label(entryById, row), row.Reason));
            }

            if (applied.Count == 0)
            {
                outcome.Aborted = "no selected row can be applied";
                return outcome;
            }

            ISmDatabase database = set.Database;
            SmLockStatus status = database.GetLockStatus();
            if (status != SmLockStatus.UnLocked)
            {
                outcome.Aborted = "the sheet set is locked (" + status + LockOwner(database) + ")";
                return outcome;
            }

            try
            {
                outcome.Backup = set.FileName + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".bak";
                File.Copy(set.FileName, outcome.Backup, false);
            }
            catch (System.Exception ex)
            {
                outcome.Backup = null;
                outcome.Aborted = "the sheet set could not be backed up (" + ex.Message + ")";
                return outcome;
            }

            database.LockDb(database);
            bool commit = false;
            try
            {
                status = database.GetLockStatus();
                if (status != SmLockStatus.LockedLocal)
                    throw new InvalidOperationException("the sheet set could not be locked for writing (" + status + LockOwner(database) + ")");

                if (field == SheetField.Layout)
                    ApplyLayouts(database, entryById, applied, outcome);
                else
                    ApplyValues(database, entryById, applied, field, outcome);

                try
                {
                    database.UpdateInMemoryDwgHints();
                }
                catch (System.Exception ex)
                {
                    outcome.Notes.Add("The sheet set data of open drawings was not refreshed (" + ex.Message + ").");
                }

                commit = true;
            }
            catch (InvalidOperationException ex)
            {
                outcome.Aborted = ex.Message;
                outcome.Changed = 0;
            }
            finally
            {
                database.UnlockDb(database, commit);
            }

            return outcome;
        }

        private static void ApplyValues(ISmDatabase database, Dictionary<string, SheetEntry> entryById, List<SheetRenameRow> rows,
            SheetField field, SheetRenameOutcome outcome)
        {
            foreach (SheetRenameRow row in rows)
            {
                ISmSheet sheet = null;
                try
                {
                    sheet = SheetSetAccess.FindSheet(database, row.Id);
                    if (field == SheetField.Number)
                        sheet.SetNumber(row.NewValue);
                    else
                        sheet.SetTitle(row.NewValue);
                    outcome.Changed++;
                }
                catch (System.Exception ex)
                {
                    outcome.Skipped.Add(new KeyValuePair<string, string>(Label(entryById, row), "the sheet set refused it (" + ex.Message + ")"));
                }
                finally
                {
                    SmFactory.Release(sheet);
                }
            }
        }

        private static void ApplyLayouts(ISmDatabase database, Dictionary<string, SheetEntry> entryById, List<SheetRenameRow> rows,
            SheetRenameOutcome outcome)
        {
            foreach (IGrouping<string, SheetRenameRow> dwg in rows.GroupBy(r => SheetRename.DwgKey(entryById[r.Id].DwgPath)))
            {
                List<SheetRenameRow> group = dwg.ToList();
                string path = entryById[group[0].Id].DwgPath;
                List<KeyValuePair<string, string>> renames = group
                    .Select(r => new KeyValuePair<string, string>(entryById[r.Id].Layout, r.NewValue)).ToList();
                bool openInCad;
                string problem = RenameInDwg(path, renames, out openInCad);
                if (problem != null)
                {
                    foreach (SheetRenameRow row in group)
                        outcome.Skipped.Add(new KeyValuePair<string, string>(Label(entryById, row), problem));
                    continue;
                }

                if (openInCad && !outcome.DrawingsToSave.Contains(path))
                    outcome.DrawingsToSave.Add(path);
                foreach (SheetRenameRow row in group)
                {
                    ISmSheet sheet = null;
                    ISmLayoutReference layout = null;
                    try
                    {
                        sheet = SheetSetAccess.FindSheet(database, row.Id);
                        layout = sheet.GetLayout();
                        layout.SetName(row.NewValue);
                        outcome.Changed++;
                    }
                    catch (System.Exception ex)
                    {
                        outcome.Skipped.Add(new KeyValuePair<string, string>(Label(entryById, row),
                            "the layout was renamed in the DWG, but the sheet set kept the old name (" + ex.Message + "): set the layout of the sheet again in the Sheet Set Manager"));
                    }
                    finally
                    {
                        SmFactory.Release(layout);
                        SmFactory.Release(sheet);
                    }
                }
            }
        }

        /// <summary>Renames the layouts of one DWG (all or none); null on success, else the reason.</summary>
        internal static string RenameInDwg(string path, IList<KeyValuePair<string, string>> renames, out bool openInCad)
        {
            openInCad = false;
            foreach (KeyValuePair<string, string> rename in renames)
            {
                try
                {
                    SymbolUtilityServices.ValidateSymbolName(rename.Value, false);
                }
                catch (Autodesk.AutoCAD.Runtime.Exception)
                {
                    return "the CAD refuses the layout name \"" + rename.Value + "\"";
                }
            }

            if (!File.Exists(path))
                return "the DWG file is missing";
            Document document = OpenDocument(path);
            if (document != null)
            {
                openInCad = true;
                using (document.LockDocument())
                {
                    Database db = document.Database;
                    // Not recorded for undo: a U after the command would rename the layout back in the drawing only, not in the sheet set.
                    db.DisableUndoRecording(true);
                    try
                    {
                        return RenameAll(db, renames);
                    }
                    finally
                    {
                        db.DisableUndoRecording(false);
                    }
                }
            }

            if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)
                return "the DWG file is read-only";
            string writeProblem = WriteProblem(path);
            if (writeProblem != null)
                return writeProblem;
            try
            {
                using (Database side = new Database(false, true))
                {
                    side.ReadDwgFile(path, FileOpenMode.OpenForReadAndWriteNoShare, true, "");
                    side.CloseInput(true);
                    DwgVersion version = side.OriginalFileVersion;
                    string problem = RenameAll(side, renames);
                    if (problem != null)
                        return problem;
                    side.SaveAs(path, version);
                }
            }
            catch (System.Exception ex)
            {
                return "the DWG file could not be renamed and saved (" + ex.Message + ")";
            }

            return null;
        }

        // Runs the renames in a safe order (SheetRename.RenameSteps); on a failure the steps done are undone in reverse order.
        private static string RenameAll(Database db, IList<KeyValuePair<string, string>> renames)
        {
            List<LayoutRenameStep> steps = SheetRename.RenameSteps(renames, LayoutNames(db));
            List<LayoutRenameStep> done = new List<LayoutRenameStep>();
            Database previous = HostApplicationServices.WorkingDatabase;
            try
            {
                HostApplicationServices.WorkingDatabase = db;
                LayoutManager manager = LayoutManager.Current;
                foreach (LayoutRenameStep step in steps)
                {
                    try
                    {
                        manager.RenameLayout(step.From, step.To);
                        done.Add(step);
                    }
                    catch (System.Exception ex)
                    {
                        for (int i = done.Count - 1; i >= 0; i--)
                        {
                            try
                            {
                                manager.RenameLayout(done[i].To, done[i].From);
                            }
                            catch (System.Exception)
                            {
                            }
                        }

                        return "the layout \"" + step.From + "\" could not be renamed to \"" + step.To + "\" (" + ex.Message + ")";
                    }
                }
            }
            finally
            {
                HostApplicationServices.WorkingDatabase = previous;
            }

            return null;
        }

        internal static List<string> LayoutNames(Database db)
        {
            List<string> names = new List<string>();
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                DBDictionary layouts = (DBDictionary)transaction.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
                foreach (DBDictionaryEntry entry in layouts)
                    names.Add(entry.Key);
                transaction.Commit();
            }

            return names;
        }

        private static Document OpenDocument(string path)
        {
            string wanted = FullPath(path);
            foreach (Document document in Application.DocumentManager)
            {
                string name = FullPath(document.Name);
                if (name != null && string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase))
                    return document;
            }

            return null;
        }

        private static string FullPath(string path)
        {
            try
            {
                return string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path.Trim());
            }
            catch (System.Exception)
            {
                return null;
            }
        }

        // Open with no sharing: fails when another program or another user has the file open.
        private static string WriteProblem(string path)
        {
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                }

                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return "the DWG file cannot be written (no permission)";
            }
            catch (IOException)
            {
                return "the DWG file is open in another program or by another user";
            }
        }

        private static string LockOwner(ISmDatabase database)
        {
            try
            {
                string user, machine;
                database.GetLockOwnerInfo(out user, out machine);
                return string.IsNullOrEmpty(user) ? "" : ", by " + user + (string.IsNullOrEmpty(machine) ? "" : " on " + machine);
            }
            catch (System.Exception)
            {
                return "";
            }
        }

        private static string Label(Dictionary<string, SheetEntry> entryById, SheetRenameRow row)
        {
            SheetEntry entry;
            return entryById.TryGetValue(row.Id, out entry) ? SheetRename.SheetLabel(entry) : row.Id;
        }
    }
}
