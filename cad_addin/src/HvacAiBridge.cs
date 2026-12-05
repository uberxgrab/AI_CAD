using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using HvacAiCadAddin.Bridge;
using HvacAiCadAddin.Norm;
using HvacAiCadAddin.Review;

namespace HvacAiCadAddin.Commands
{
    // The CAD side of the AI bridge (docs/PHASE2_PLAN.md, sections 2.3, 2.4 and 6; step 3 of section 7).
    //
    // HVACAIBRIDGE [Start/Stop/Status/Autostart]: Start opens the named pipe \\.\pipe\HvacAiCad-<pid>
    // (BridgePipeServer), writes the session file %LOCALAPPDATA%\HvacAiCad\bridge\sessions\<pid>.json and hooks
    // the dispatcher; Stop undoes all three. Autostart (remembered, off by default) starts the bridge when the
    // add-in loads (HvacAiExtension). In test mode (HVACAI_TEST=1) the hidden options _Replay <requests.jsonl>
    // <responses.jsonl> and _Serve <seconds> run requests inside this command instead (headless tests).
    //
    // Dispatcher: on Application.Idle, and on a 250 ms WinForms timer on the main thread (Idle only fires after
    // window messages, so a request arriving while the user does nothing would otherwise wait), it takes the next
    // request when no request runs, CMDACTIVE is 0 and the editor is quiescent. Checks first: no_document,
    // document_changed (expect_drawing), nothing_selected (pickfirst only: SelectImplied, or the copy kept from
    // ImpliedSelectionChanged; the bridge never calls GetSelection). Read tools then run at once under LockDocument
    // with an OpenClose transaction (no command, so no undo step). Command tools are handed to the hidden command
    // HVACAIRUN through SendStringToExecute("_.HVACAIRUN "); it fails with "failed" when HVACAIRUN does not start
    // within 5 s. HVACAIRUN runs only that pending request; typed by hand it does nothing.
    //
    // The pipe threads never touch CAD: the hello reply reads values cached here on the main thread.
    public class HvacAiBridgeCommand
    {
        [CommandMethod("HVACAIBRIDGE", CommandFlags.UsePickSet)]
        public void HvacAiBridge()
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            if (document == null)
                return;

            try
            {
                Run(document);
            }
            catch (System.Exception ex)
            {
                document.Editor.WriteMessage("\nHVACAIBRIDGE stopped: " + ex.Message);
            }
        }

        [CommandMethod("HVACAIRUN", CommandFlags.UsePickSet | CommandFlags.NoHistory)]
        public void HvacAiRun()
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            if (document == null)
                return;

            BridgeHub hub = null;
            BridgeWork work = null;
            try
            {
                work = BridgeDispatcher.TakePending(out hub);
                if (work == null)
                {
                    document.Editor.WriteMessage("\nHVACAIRUN only runs requests of the AI bridge (HVACAIBRIDGE); none is waiting.");
                    return;
                }

                BridgeDispatcher.RunNow(hub, work, document, true);
            }
            catch (System.Exception ex)
            {
                if (work != null && work.State == BridgeWorkState.Running)
                    hub.Fail(work, BridgeErrorCodes.Failed, ex.GetType().Name + ": " + ex.Message);
                document.Editor.WriteMessage("\nHVACAIRUN stopped: " + ex.Message);
            }
        }

        private static void Run(Document document)
        {
            Editor editor = document.Editor;
            bool running = BridgeSession.IsRunning;
            PromptKeywordOptions options = new PromptKeywordOptions(
                "\nAI bridge (" + (running ? "listening" : "stopped") + ")");
            options.Keywords.Add("Start");
            options.Keywords.Add("Stop");
            options.Keywords.Add("Status");
            options.Keywords.Add("Autostart");
            if (TestMode.Enabled)
            {
                options.Keywords.Add("Replay", "Replay", "Replay", false, true);
                options.Keywords.Add("Serve", "Serve", "Serve", false, true);
            }

            options.Keywords.Default = running ? "Status" : "Start";
            options.AllowNone = true;
            PromptResult answer = editor.GetKeywords(options);
            string keyword;
            if (answer.Status == PromptStatus.None)
                keyword = options.Keywords.Default;
            else if (answer.Status == PromptStatus.OK)
                keyword = answer.StringResult;
            else
                return;

            Action<string> log = text => editor.WriteMessage("{0}", text);
            switch (keyword)
            {
                case "Start":
                    log("\n" + BridgeSession.Start());
                    break;
                case "Stop":
                    log("\n" + (BridgeSession.IsRunning ? BridgeSession.Stop() : "The AI bridge is not running."));
                    break;
                case "Status":
                    log(BridgeSession.Status());
                    break;
                case "Autostart":
                    AskAutostart(editor);
                    break;
                case "Replay":
                    Replay(document, editor);
                    break;
                case "Serve":
                    Serve(document, editor);
                    break;
            }
        }

        private static void AskAutostart(Editor editor)
        {
            BridgeSettings settings = BridgeSettingsStore.Load();
            PromptKeywordOptions options = new PromptKeywordOptions("\nStart the AI bridge when the add-in loads?");
            options.Keywords.Add("On");
            options.Keywords.Add("Off");
            options.Keywords.Default = settings.Autostart ? "On" : "Off";
            options.AllowNone = true;
            PromptResult answer = editor.GetKeywords(options);
            if (answer.Status != PromptStatus.OK && answer.Status != PromptStatus.None)
                return;
            string keyword = answer.Status == PromptStatus.None ? options.Keywords.Default : answer.StringResult;
            settings.Autostart = keyword == "On";
            bool saved = BridgeSettingsStore.Save(settings);
            editor.WriteMessage("\nAI bridge autostart: {0}{1}", settings.Autostart ? "on" : "off",
                saved ? "" : TestMode.Enabled ? " (test mode: not saved)" : " (could not be saved)");
        }

        private static void Replay(Document document, Editor editor)
        {
            if (!TestMode.Enabled)
                return;
            string requests = AskPath(editor, "\nRequests file (JSON lines): ");
            if (requests == null)
                return;
            string responses = AskPath(editor, "\nResponses file: ");
            if (responses == null)
                return;
            // A bare responses name goes to the test work folder (HVACAI_TEST_WORK), beside the scripted dumps.
            if (!Path.IsPathRooted(responses))
                responses = TestMode.OutputPath(responses);
            editor.WriteMessage("{0}", BridgeDispatcher.Replay(document, requests, responses));
        }

        private static void Serve(Document document, Editor editor)
        {
            if (!TestMode.Enabled)
                return;
            PromptIntegerOptions options = new PromptIntegerOptions("\nServe pipe requests inside this command for how many seconds")
            {
                DefaultValue = 30,
                UseDefaultValue = true,
                AllowNone = true,
                LowerLimit = 1,
                UpperLimit = 600
            };
            PromptIntegerResult seconds = editor.GetInteger(options);
            if (seconds.Status != PromptStatus.OK && seconds.Status != PromptStatus.None)
                return;
            editor.WriteMessage("{0}", BridgeDispatcher.Serve(document, seconds.Status == PromptStatus.OK ? seconds.Value : 30));
        }

        private static string AskPath(Editor editor, string message)
        {
            PromptStringOptions options = new PromptStringOptions(message) { AllowSpaces = true };
            PromptResult result = editor.GetString(options);
            if (result.Status != PromptStatus.OK)
                return null;
            string path = (result.StringResult ?? "").Trim().Trim('"').Trim();
            return path.Length == 0 ? null : path;
        }
    }

    /// <summary>Starts the bridge when the add-in loads if autostart is on (off by default), and stops it when CAD exits.</summary>
    public sealed class HvacAiExtension : IExtensionApplication
    {
        public void Initialize()
        {
            try
            {
                if (!BridgeSettingsStore.Load().Autostart)
                    return;
                string message = BridgeSession.Start();
                Document document = Application.DocumentManager.MdiActiveDocument;
                if (document != null)
                    document.Editor.WriteMessage("\nHVACAIBRIDGE (autostart): " + message);
            }
            catch (System.Exception)
            {
                // Loading the add-in must never fail because of the bridge; HVACAIBRIDGE Status shows the state.
            }
        }

        public void Terminate()
        {
            try
            {
                BridgeSession.Stop();
            }
            catch (System.Exception)
            {
            }
        }
    }

    internal static class BridgeSettingsStore
    {
        private static string SettingsPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HvacAiCadAddin", BridgeSettings.FileName);
            }
        }

        internal static BridgeSettings Load()
        {
            if (TestMode.Enabled)
                return TestMode.LoadSettings(BridgeSettings.FileName, BridgeSettings.Deserialize, BridgeSettings.CreateDefault());

            try
            {
                if (File.Exists(SettingsPath))
                    return BridgeSettings.Deserialize(File.ReadAllText(SettingsPath));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            return BridgeSettings.CreateDefault();
        }

        /// <summary>False in test mode (nothing is remembered) or when the file cannot be written.</summary>
        internal static bool Save(BridgeSettings settings)
        {
            if (TestMode.Enabled)
                return false;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
                File.WriteAllText(SettingsPath, settings.Serialize());
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>What the hello reply and the session file say about this CAD; cached on the main thread.</summary>
    internal static class BridgeEnvironment
    {
        private static bool initialized;
        private static int pid;
        private static string cad = "AutoCAD";
        private static string cadVersion = "";
        private static string addinVersion = "";
        private static volatile string drawing = "";

        internal static int Pid
        {
            get { Init(); return pid; }
        }

        internal static string Cad
        {
            get { Init(); return cad; }
        }

        internal static string CadVersion
        {
            get { Init(); return cadVersion; }
        }

        /// <summary>Call on the main thread (CAD API).</summary>
        internal static void Init()
        {
            if (initialized)
                return;
            using (Process process = Process.GetCurrentProcess())
            {
                pid = process.Id;
                string name = process.ProcessName ?? "";
                cad = name.IndexOf("zwcad", StringComparison.OrdinalIgnoreCase) >= 0 ? "ZWCAD" : "AutoCAD";
                string version = "";
                try
                {
                    version = Application.Version.ToString();
                }
                catch (System.Exception)
                {
                }

                if (name.IndexOf("accoreconsole", StringComparison.OrdinalIgnoreCase) >= 0)
                    version += " (accoreconsole)";
                cadVersion = version.Trim();
            }

            try
            {
                string location = typeof(BridgeEnvironment).Assembly.Location;
                addinVersion = "build " + File.GetLastWriteTimeUtc(location).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            }
            catch (System.Exception)
            {
                addinVersion = "unknown";
            }

            initialized = true;
        }

        /// <summary>Main thread: remembers the active drawing's file name for the pipe threads.</summary>
        internal static void NoteDrawing(Document document)
        {
            drawing = document == null ? "" : DrawingName(document);
        }

        internal static string DrawingName(Document document)
        {
            return BridgeChecks.FileNameOf(document.Name);
        }

        /// <summary>Runs on a pipe thread: only cached values.</summary>
        internal static BridgeHelloInfo Hello()
        {
            return new BridgeHelloInfo
            {
                Cad = cad,
                CadVersion = cadVersion,
                Pid = pid,
                AddinVersion = addinVersion,
                Drawing = drawing
            };
        }
    }

    /// <summary>The running bridge of this CAD process (main thread only, except the pipe server's own threads).</summary>
    internal static class BridgeSession
    {
        private const int TimerMs = 250;
        private const int DiagnosticsKept = 20;
        private static readonly ConcurrentQueue<string> diagnostics = new ConcurrentQueue<string>();
        private static readonly Dictionary<Document, EventHandler> selectionHandlers = new Dictionary<Document, EventHandler>();
        private static readonly Dictionary<Document, ObjectId[]> impliedCopies = new Dictionary<Document, ObjectId[]>();
        private static BridgeHub hub;
        private static BridgePipeServer server;
        private static System.Windows.Forms.Timer timer;
        private static string sessionsDirectory;
        private static string sessionFile;
        private static DateTime startedUtc;

        internal static bool IsRunning
        {
            get { return server != null; }
        }

        internal static BridgeHub Hub
        {
            get { return hub; }
        }

        internal static BridgePipeServer Server
        {
            get { return server; }
        }

        /// <summary>Starts the pipe, the session file and the dispatcher. Returns the message for the command line.</summary>
        internal static string Start()
        {
            if (server != null)
                return "The AI bridge is already listening on " + server.PipePath + ".";
            BridgeEnvironment.Init();
            int pid = BridgeEnvironment.Pid;
            BridgeHub newHub = new BridgeHub(BridgeEnvironment.Hello, BridgeTools.CreateTable(TestMode.Enabled, BridgeHandlers.ArgChecks()),
                new BridgeLog(BridgePaths.LogDirectory), null, pid);
            BridgePipeServer newServer = new BridgePipeServer(BridgeProtocol.PipeName(pid), newHub, diagnostics: Diagnose);
            try
            {
                newServer.Start();
            }
            catch (System.Exception ex)
            {
                return "The AI bridge could not open its pipe " + newServer.PipePath + ": " + ex.Message;
            }

            string directory = BridgePaths.SessionsDirectory;
            string file;
            try
            {
                file = BridgeSessionFile.Write(directory, BridgeSessionFile.Describe(
                    BridgeEnvironment.Cad, BridgeEnvironment.CadVersion, pid, newServer.PipeName, DateTime.UtcNow));
            }
            catch (System.Exception ex)
            {
                newServer.Stop();
                return "The AI bridge could not write its session file in " + directory + ": " + ex.Message;
            }

            hub = newHub;
            server = newServer;
            sessionsDirectory = directory;
            sessionFile = file;
            startedUtc = DateTime.UtcNow;
            BridgeEnvironment.NoteDrawing(Application.DocumentManager.MdiActiveDocument);
            Hook();
            timer = new System.Windows.Forms.Timer { Interval = TimerMs };
            timer.Tick += OnTick;
            timer.Start();
            return string.Format(CultureInfo.InvariantCulture,
                "AI bridge listening on {0} ({1} {2}, pid {3}). Requests are logged in {4}. HVACAIBRIDGE Stop ends it.",
                server.PipePath, BridgeEnvironment.Cad, BridgeEnvironment.CadVersion, pid, BridgePaths.LogDirectory);
        }

        /// <summary>Closes the pipe, removes the session file and unhooks the dispatcher. Safe when not running.</summary>
        internal static string Stop()
        {
            if (server == null)
                return "The AI bridge is not running.";
            BridgePipeServer stopping = server;
            server = null;
            hub = null;
            try
            {
                if (timer != null)
                {
                    timer.Stop();
                    timer.Tick -= OnTick;
                    timer.Dispose();
                }
            }
            catch (System.Exception)
            {
            }

            timer = null;
            Unhook();
            BridgeDispatcher.Reset();
            try
            {
                stopping.Stop();
            }
            catch (System.Exception ex)
            {
                Diagnose("stop: " + ex.Message);
            }

            string removed = "";
            try
            {
                if (sessionsDirectory != null && BridgeSessionFile.Delete(sessionsDirectory, BridgeEnvironment.Pid))
                    removed = " Session file removed.";
            }
            catch (System.Exception ex)
            {
                removed = " The session file could not be removed: " + ex.Message;
            }

            sessionFile = null;
            return "AI bridge stopped." + removed;
        }

        internal static string Status()
        {
            StringBuilder text = new StringBuilder();
            BridgeSettings settings = BridgeSettingsStore.Load();
            if (server == null)
            {
                text.Append("\nAI bridge: stopped. Autostart: ").Append(settings.Autostart ? "on" : "off")
                    .Append(". Type HVACAIBRIDGE, Start to let the AI assistant work on the open drawing.");
            }
            else
            {
                BridgeWork running = hub.Queue.Running;
                text.AppendFormat(CultureInfo.InvariantCulture, "\nAI bridge: listening on {0} since {1:HH:mm:ss} (pid {2}).",
                    server.PipePath, startedUtc.ToLocalTime(), BridgeEnvironment.Pid);
                text.AppendFormat(CultureInfo.InvariantCulture, "\n  Connections: {0}. Waiting: {1}. Running: {2}{3}.",
                    server.ConnectionCount, hub.Queue.WaitingCount, running == null ? "none" : running.Tool.Name,
                    BridgeDispatcher.HasPending ? " (handed to HVACAIRUN)" : "");
                text.Append("\n  Session file: ").Append(sessionFile);
                text.Append("\n  Log: ").Append(new BridgeLog(BridgePaths.LogDirectory).PathFor(DateTime.UtcNow));
                text.Append("\n  Tools: ").Append(string.Join(", ", hub.ToolNames));
                text.Append("\n  Autostart: ").Append(settings.Autostart ? "on" : "off").Append(".");
            }

            string[] notes = diagnostics.ToArray();
            if (notes.Length > 0)
            {
                text.Append("\n  Last bridge messages:");
                foreach (string note in notes)
                    text.Append("\n    ").Append(note);
            }

            return text.ToString();
        }

        /// <summary>The pickfirst set as last reported by ImpliedSelectionChanged for this drawing (may be empty).</summary>
        internal static ObjectId[] ImpliedCopy(Document document)
        {
            ObjectId[] ids;
            return document != null && impliedCopies.TryGetValue(document, out ids) ? ids : new ObjectId[0];
        }

        internal static void Diagnose(string message)
        {
            diagnostics.Enqueue(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " " + message);
            string dropped;
            while (diagnostics.Count > DiagnosticsKept && diagnostics.TryDequeue(out dropped))
            {
            }
        }

        private static void Hook()
        {
            Application.Idle += OnIdle;
            Application.QuitWillStart += OnQuitWillStart;
            DocumentCollection documents = Application.DocumentManager;
            documents.DocumentCreated += OnDocumentCreated;
            documents.DocumentToBeDestroyed += OnDocumentToBeDestroyed;
            documents.DocumentActivated += OnDocumentActivated;
            foreach (Document document in documents)
                Watch(document);
        }

        private static void Unhook()
        {
            try
            {
                Application.Idle -= OnIdle;
                Application.QuitWillStart -= OnQuitWillStart;
                DocumentCollection documents = Application.DocumentManager;
                documents.DocumentCreated -= OnDocumentCreated;
                documents.DocumentToBeDestroyed -= OnDocumentToBeDestroyed;
                documents.DocumentActivated -= OnDocumentActivated;
                foreach (KeyValuePair<Document, EventHandler> pair in selectionHandlers.ToList())
                {
                    try
                    {
                        pair.Key.ImpliedSelectionChanged -= pair.Value;
                    }
                    catch (System.Exception)
                    {
                    }
                }
            }
            catch (System.Exception ex)
            {
                Diagnose("unhook: " + ex.Message);
            }

            selectionHandlers.Clear();
            impliedCopies.Clear();
        }

        private static void Watch(Document document)
        {
            if (document == null || selectionHandlers.ContainsKey(document))
                return;
            EventHandler handler = (sender, args) => OnImpliedSelectionChanged(document);
            document.ImpliedSelectionChanged += handler;
            selectionHandlers.Add(document, handler);
        }

        private static void OnImpliedSelectionChanged(Document document)
        {
            try
            {
                PromptSelectionResult result = document.Editor.SelectImplied();
                impliedCopies[document] = result.Status == PromptStatus.OK && result.Value != null
                    ? result.Value.GetObjectIds()
                    : new ObjectId[0];
            }
            catch (System.Exception ex)
            {
                Diagnose("selection copy: " + ex.Message);
            }
        }

        private static void OnDocumentCreated(object sender, DocumentCollectionEventArgs e)
        {
            Watch(e.Document);
        }

        private static void OnDocumentToBeDestroyed(object sender, DocumentCollectionEventArgs e)
        {
            EventHandler handler;
            if (e.Document != null && selectionHandlers.TryGetValue(e.Document, out handler))
            {
                try
                {
                    e.Document.ImpliedSelectionChanged -= handler;
                }
                catch (System.Exception)
                {
                }

                selectionHandlers.Remove(e.Document);
            }

            if (e.Document != null)
                impliedCopies.Remove(e.Document);
        }

        private static void OnDocumentActivated(object sender, DocumentCollectionEventArgs e)
        {
            BridgeEnvironment.NoteDrawing(e.Document);
        }

        private static void OnIdle(object sender, EventArgs e)
        {
            BridgeDispatcher.Tick();
        }

        private static void OnTick(object sender, EventArgs e)
        {
            BridgeDispatcher.Tick();
        }

        private static void OnQuitWillStart(object sender, EventArgs e)
        {
            try
            {
                Stop();
            }
            catch (System.Exception)
            {
            }
        }
    }

    internal sealed class BridgeSelection
    {
        internal BridgeSelection(ObjectId[] ids, string source)
        {
            Ids = ids ?? new ObjectId[0];
            Source = source;
        }

        internal ObjectId[] Ids { get; private set; }
        internal string Source { get; private set; }
    }

    /// <summary>
    /// Runs requests on the main thread: from Idle / the timer (live bridge), from HVACAIRUN, and inside
    /// HVACAIBRIDGE _Replay / _Serve. Every path goes through RunNow, so the checks and handlers are the same.
    /// </summary>
    internal static class BridgeDispatcher
    {
        internal const double RunStartTimeoutSeconds = 5;
        private static bool dispatching;
        private static BridgeWork pending;
        private static BridgeHub pendingHub;
        private static DateTime pendingSinceUtc;

        internal static bool HasPending
        {
            get { return pending != null; }
        }

        /// <summary>Idle and timer: hand over at most one request when CAD is idle.</summary>
        internal static void Tick()
        {
            if (dispatching)
                return;
            BridgeHub hub = BridgeSession.Hub;
            if (hub == null)
                return;
            dispatching = true;
            try
            {
                Document document = Application.DocumentManager.MdiActiveDocument;
                BridgeEnvironment.NoteDrawing(document);
                ExpirePending();
                PollReview(document);
                if (pending != null || hub.Queue.Running != null || hub.Queue.WaitingCount == 0)
                    return;
                if (document != null && !IsIdle(document))
                    return;
                BridgeWork work = hub.TakeNext();
                if (work != null)
                    RunNow(hub, work, document, false);
            }
            catch (System.Exception ex)
            {
                BridgeSession.Diagnose("dispatcher: " + ex.Message);
            }
            finally
            {
                dispatching = false;
            }
        }

        /// <summary>
        /// Checks the request, then runs a read tool at once, or a command tool (inCommand: here; otherwise it is
        /// handed to HVACAIRUN). The request always ends with one result or error, except a command tool handed over.
        /// </summary>
        internal static void RunNow(BridgeHub hub, BridgeWork work, Document document, bool inCommand)
        {
            BridgeSelection selection = null;
            BridgeRefusal refusal;
            try
            {
                refusal = BridgeChecks.BeforeRun(work.Tool, work.ExpectDrawing, BridgeEnvironment.Cad, document != null,
                    document == null ? null : BridgeEnvironment.DrawingName(document), () =>
                    {
                        selection = ReadSelection(document);
                        return selection.Ids.Length;
                    });
            }
            catch (System.Exception ex)
            {
                hub.Fail(work, BridgeErrorCodes.Failed, "The request could not be checked: " + ex.Message);
                return;
            }

            if (refusal != null)
            {
                hub.Fail(work, refusal.Code, refusal.Message);
                return;
            }

            if (work.Tool.Kind == BridgeToolKind.Read)
            {
                BridgeExecution.Run(hub, work, w =>
                {
                    using (document.LockDocument())
                        hub.Succeed(w, BridgeReadTools.Run(hub, w, document, selection));
                });
                return;
            }

            if (inCommand)
            {
                BridgeExecution.Run(hub, work, w => BridgeCommandTools.Run(hub, w, document, selection ?? ReadSelection(document)));
                return;
            }

            pending = work;
            pendingHub = hub;
            pendingSinceUtc = DateTime.UtcNow;
            try
            {
                // A trailing space, no leading line break: Enter at an empty prompt would repeat the last command.
                document.SendStringToExecute("_.HVACAIRUN ", true, false, false);
            }
            catch (System.Exception ex)
            {
                pending = null;
                pendingHub = null;
                hub.Fail(work, BridgeErrorCodes.Failed, "HVACAIRUN could not be started: " + ex.Message);
            }
        }

        /// <summary>HVACAIRUN: the request handed over by RunNow, or null.</summary>
        internal static BridgeWork TakePending(out BridgeHub hub)
        {
            BridgeWork work = pending;
            hub = pendingHub;
            pending = null;
            pendingHub = null;
            return work != null && work.State == BridgeWorkState.Running ? work : null;
        }

        internal static void Reset()
        {
            pending = null;
            pendingHub = null;
        }

        /// <summary>The pickfirst set: SelectImplied, else the copy kept from ImpliedSelectionChanged. Never prompts.</summary>
        internal static BridgeSelection ReadSelection(Document document)
        {
            if (document == null)
                return new BridgeSelection(null, "none");
            PromptSelectionResult result = document.Editor.SelectImplied();
            if (result.Status == PromptStatus.OK && result.Value != null && result.Value.Count > 0)
                return new BridgeSelection(result.Value.GetObjectIds(), "pickfirst");
            ObjectId[] copy = BridgeSession.ImpliedCopy(document)
                .Where(id => id.IsValid && !id.IsErased && id.Database == document.Database)
                .ToArray();
            return copy.Length > 0 ? new BridgeSelection(copy, "implied_cache") : new BridgeSelection(null, "none");
        }

        /// <summary>HVACAIBRIDGE _Replay: the requests file through a hub of its own, inside this command.</summary>
        internal static string Replay(Document document, string requestsPath, string responsesPath)
        {
            BridgeEnvironment.Init();
            BridgeEnvironment.NoteDrawing(document);
            BridgeHub hub = new BridgeHub(BridgeEnvironment.Hello, BridgeTools.CreateTable(TestMode.Enabled, BridgeHandlers.ArgChecks()),
                new BridgeLog(BridgePaths.LogDirectory), null, BridgeEnvironment.Pid);
            string[] lines = File.ReadAllLines(requestsPath, Encoding.UTF8);
            List<string> replies = BridgeReplay.Run(hub, lines, work => RunNow(hub, work, document, true));
            string folder = Path.GetDirectoryName(Path.GetFullPath(responsesPath));
            if (!string.IsNullOrEmpty(folder))
                Directory.CreateDirectory(folder);
            File.WriteAllLines(responsesPath, replies, new UTF8Encoding(false));
            TestMode.Log("bridge replay " + requestsPath + " -> " + responsesPath + ", " + replies.Count + " reply lines");
            return string.Format(CultureInfo.InvariantCulture, "\nHVACAIBRIDGE replay: {0} reply lines written to {1}.",
                replies.Count, responsesPath);
        }

        /// <summary>
        /// HVACAIBRIDGE _Serve (test mode): runs the live bridge's requests inside this command for up to the given
        /// seconds, for a real pipe client against accoreconsole, which has no Idle loop. Ends early once a client
        /// was served, has disconnected and nothing waits.
        /// </summary>
        internal static string Serve(Document document, int seconds)
        {
            if (!BridgeSession.IsRunning)
            {
                string started = BridgeSession.Start();
                if (!BridgeSession.IsRunning)
                    return "\n" + started;
            }

            BridgeHub hub = BridgeSession.Hub;
            BridgePipeServer server = BridgeSession.Server;
            Stopwatch total = Stopwatch.StartNew();
            Stopwatch quiet = Stopwatch.StartNew();
            int served = 0;
            while (total.Elapsed.TotalSeconds < seconds)
            {
                BridgeEnvironment.NoteDrawing(document);
                BridgeWork work = hub.TakeNext();
                if (work != null)
                {
                    BridgeExecution.Run(hub, work, w => RunNow(hub, w, document, true));
                    served++;
                    quiet.Restart();
                    continue;
                }

                if (served > 0 && server.ConnectionCount == 0 && hub.Queue.WaitingCount == 0 && quiet.ElapsedMilliseconds > 1000)
                    break;
                System.Threading.Thread.Sleep(20);
            }

            TestMode.Log("bridge serve: " + served + " requests in " + (int)total.Elapsed.TotalSeconds + " s");
            return string.Format(CultureInfo.InvariantCulture, "\nHVACAIBRIDGE serve: {0} requests in {1:0.0} s.",
                served, total.Elapsed.TotalSeconds);
        }

        // A review the AI opened (propose_rooms): when its drafts were erased or undone the window notices it from its own timer;
        // this does the same on the dispatcher's tick, so the end (abandoned) is recorded even if no window exists.
        private static void PollReview(Document document)
        {
            if (document == null || !(ReviewApp.Instance.Watching || LoadUnitsApp.Instance.Watching) || !IsIdle(document))
                return;
            if (ReviewApp.Instance.Watching)
                ReviewApp.Instance.PollWatched();
            if (LoadUnitsApp.Instance.Watching)
                LoadUnitsApp.Instance.PollWatched();
        }

        private static bool IsIdle(Document document)
        {
            object active = Application.GetSystemVariable("CMDACTIVE");
            int value = active == null ? 0 : Convert.ToInt32(active, CultureInfo.InvariantCulture);
            return value == 0 && document.Editor.IsQuiescent;
        }

        private static void ExpirePending()
        {
            if (pending == null || (DateTime.UtcNow - pendingSinceUtc).TotalSeconds <= RunStartTimeoutSeconds)
                return;
            BridgeWork work = pending;
            BridgeHub hub = pendingHub;
            pending = null;
            pendingHub = null;
            if (work.State == BridgeWorkState.Running && hub != null)
                hub.Fail(work, BridgeErrorCodes.Failed, string.Format(CultureInfo.InvariantCulture,
                    "HVACAIRUN did not start within {0} s (a command was typed in between, or CAD dropped the queued " +
                    "command). Nothing was changed; call the tool again.", RunStartTimeoutSeconds));
        }
    }

    /// <summary>The read tools (no prompt, no change to the drawing). Called under LockDocument.</summary>
    internal static class BridgeReadTools
    {
        internal static string Run(BridgeHub hub, BridgeWork work, Document document, BridgeSelection selection)
        {
            switch (work.Tool.Name)
            {
                case BridgeToolNames.ReviewRead:
                    return BridgeHandlers.ReviewRead(hub, work, document);
                case BridgeToolNames.DrawingInfo:
                    return BridgeReadJson.DrawingInfo(CollectDrawing(document), work.Privacy);
                case BridgeToolNames.Selection:
                    return BridgeReadJson.Selection(CollectSelection(work, document, selection), work.Privacy);
                case BridgeToolNames.Tagged:
                    {
                        BridgeTaggedArgs args = work.ArgsAs<BridgeTaggedArgs>();
                        int total;
                        List<BridgeTaggedItem> items = CollectTagged(document, args, out total);
                        return BridgeReadJson.Tagged(args.Kind, items, total, work.Privacy);
                    }
                default:
                    throw new BridgeException(BridgeErrorCodes.Failed, "The tool " + work.Tool.Name + " is not a read tool.");
            }
        }

        private static BridgeDrawingModel CollectDrawing(Document document)
        {
            Database db = document.Database;
            BridgeDrawingModel model = new BridgeDrawingModel
            {
                Cad = BridgeEnvironment.Cad,
                CadVersion = BridgeEnvironment.CadVersion,
                Drawing = BridgeEnvironment.DrawingName(document),
                InsUnits = (int)db.Insunits
            };
            Point3d min = db.Extmin;
            Point3d max = db.Extmax;
            if (min.X <= max.X && min.Y <= max.Y && Math.Abs(min.X) < 1e20 && Math.Abs(max.X) < 1e20
                && Math.Abs(min.Y) < 1e20 && Math.Abs(max.Y) < 1e20)
                model.Extents = new[] { min.X, min.Y, max.X, max.Y };

            Dictionary<string, int> perLayer = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTableRecord modelSpace = (BlockTableRecord)transaction.GetObject(
                    SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                foreach (ObjectId id in modelSpace)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    if (entity == null)
                        continue;
                    model.ModelSpaceObjects++;
                    int count;
                    perLayer.TryGetValue(entity.Layer, out count);
                    perLayer[entity.Layer] = count + 1;
                    foreach (string app in HvacAppNames(entity))
                    {
                        int apps;
                        model.AppCounts.TryGetValue(app, out apps);
                        model.AppCounts[app] = apps + 1;
                    }
                }

                LayerTable layers = (LayerTable)transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
                foreach (ObjectId id in layers)
                {
                    LayerTableRecord layer = (LayerTableRecord)transaction.GetObject(id, OpenMode.ForRead);
                    int objects;
                    perLayer.TryGetValue(layer.Name, out objects);
                    model.Layers.Add(new BridgeLayerInfo
                    {
                        Name = layer.Name,
                        Objects = objects,
                        Locked = layer.IsLocked,
                        Off = layer.IsOff,
                        Frozen = layer.IsFrozen
                    });
                }

                LayerTableRecord current = transaction.GetObject(db.Clayer, OpenMode.ForRead) as LayerTableRecord;
                model.CurrentLayer = current == null ? "" : current.Name;
                transaction.Commit();
            }

            model.ReviewWindows = BridgeHandlers.OpenReviewWindows(document);
            return model;
        }

        private static BridgeSelectionModel CollectSelection(BridgeWork work, Document document, BridgeSelection selection)
        {
            Database db = document.Database;
            // Objects an earlier proposal erased (split curves, replaced rooms) may still be in the pickfirst set.
            ObjectId[] ids = selection.Ids.Where(id => !id.IsNull && !id.IsErased).ToArray();
            BridgeSelectionModel model = new BridgeSelectionModel { Source = selection.Source, Count = ids.Length };
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (ObjectId id in ids)
                {
                    string type = id.ObjectClass == null ? "?" : id.ObjectClass.DxfName;
                    Increment(model.ByType, string.IsNullOrEmpty(type) ? "?" : type);
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    if (entity == null)
                        continue;
                    Increment(model.ByLayer, entity.Layer);
                    Extents3d extents;
                    if (TryExtents(entity, out extents))
                    {
                        minX = Math.Min(minX, extents.MinPoint.X);
                        minY = Math.Min(minY, extents.MinPoint.Y);
                        maxX = Math.Max(maxX, extents.MaxPoint.X);
                        maxY = Math.Max(maxY, extents.MaxPoint.Y);
                    }
                }

                transaction.Commit();
            }

            if (minX <= maxX && minY <= maxY)
                model.Box = new[] { minX, minY, maxX, maxY };

            BridgeSelectionArgs args = work.ArgsAs<BridgeSelectionArgs>();
            if (args != null && args.Snapshot)
                model.Snapshot = WriteSnapshot(work, db, ids, model.Box);
            return model;
        }

        // DXF of the selection (as HVACNORM's snapshot) and handles.json: snapshot handle -> drawing handle.
        private static BridgeSnapshotInfo WriteSnapshot(BridgeWork work, Database db, ObjectId[] ids, double[] box)
        {
            string folder = BridgePaths.SnapshotFolder(work.Id);
            Directory.CreateDirectory(folder);
            string dxf = Path.Combine(folder, "selection.dxf");
            string handlesPath = Path.Combine(folder, "handles.json");
            if (File.Exists(dxf))
                File.Delete(dxf);
            Dictionary<string, ObjectId> handles = NormExchange.WriteSnapshot(db, ids, dxf);
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject();
            foreach (KeyValuePair<string, ObjectId> pair in handles.OrderBy(p => p.Key, StringComparer.Ordinal))
                json.Prop(pair.Key, pair.Value.Handle.ToString());
            File.WriteAllText(handlesPath, json.EndObject().ToString(), new UTF8Encoding(false));
            // Which session and drawing it belongs to: apply_norm refuses a snapshot of another one.
            BridgeSnapshotMeta meta = new BridgeSnapshotMeta
            {
                Drawing = BridgeEnvironment.DrawingName(Application.DocumentManager.MdiActiveDocument),
                Pid = BridgeEnvironment.Pid,
                Created = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                Objects = handles.Count,
                Box = box
            };
            File.WriteAllText(Path.Combine(folder, BridgeSnapshotMeta.FileName), BridgeJson.ToJson(meta), new UTF8Encoding(false));
            // The remembered dialog values the Python side of propose_rooms / propose_loads starts from (local only).
            BridgeHandlers.WriteDefaults(db, ids, Path.Combine(folder, BridgeHandlers.DefaultsFileName));
            return new BridgeSnapshotInfo { Folder = folder, Dxf = dxf, Handles = handlesPath, Objects = handles.Count };
        }

        private static List<BridgeTaggedItem> CollectTagged(Document document, BridgeTaggedArgs args, out int total)
        {
            Database db = document.Database;
            string[] apps = BridgeTaggedKinds.AppsOf(args.Kind);
            int limit = args.EffectiveLimit;
            List<BridgeTaggedItem> items = new List<BridgeTaggedItem>();
            total = 0;
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTableRecord modelSpace = (BlockTableRecord)transaction.GetObject(
                    SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                foreach (ObjectId id in modelSpace)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    if (entity == null || !HasAnyApp(entity, apps))
                        continue;
                    BridgeTaggedItem item = new BridgeTaggedItem
                    {
                        Handle = entity.Handle.ToString(),
                        Type = id.ObjectClass == null ? "" : id.ObjectClass.DxfName,
                        Layer = entity.Layer,
                        Apps = BridgeXData.SplitHvacApps(ReadXData(entity))
                    };
                    if (!BridgeTaggedKinds.Matches(args.Kind, item))
                        continue;
                    Extents3d extents;
                    if (TryExtents(entity, out extents))
                        item.Center = new[]
                        {
                            (extents.MinPoint.X + extents.MaxPoint.X) / 2.0, (extents.MinPoint.Y + extents.MaxPoint.Y) / 2.0
                        };
                    if (args.Region != null && (item.Center == null || !BridgeRegion.Contains(args.Region, item.Center[0], item.Center[1])))
                        continue;
                    BlockReference block = entity as BlockReference;
                    if (block != null)
                        item.Block = EffectiveName(transaction, block);
                    total++;
                    if (items.Count < limit)
                        items.Add(item);
                }

                transaction.Commit();
            }

            return items;
        }

        private static string EffectiveName(Transaction transaction, BlockReference block)
        {
            ObjectId nameId = block.IsDynamicBlock ? block.DynamicBlockTableRecord : block.BlockTableRecord;
            BlockTableRecord record = transaction.GetObject(nameId, OpenMode.ForRead) as BlockTableRecord;
            return record == null ? null : record.Name;
        }

        private static bool HasAnyApp(Entity entity, string[] apps)
        {
            foreach (string app in apps)
            {
                using (ResultBuffer data = entity.GetXDataForApplication(app))
                {
                    if (data != null)
                        return true;
                }
            }

            return false;
        }

        private static IEnumerable<string> HvacAppNames(Entity entity)
        {
            List<string> names = new List<string>();
            using (ResultBuffer data = entity.XData)
            {
                if (data == null)
                    return names;
                foreach (TypedValue value in data)
                {
                    if (value.TypeCode != BridgeXData.AppNameCode)
                        continue;
                    string name = value.Value as string;
                    if (name != null && name.StartsWith(BridgeXData.AppPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        string upper = name.ToUpperInvariant();
                        if (!names.Contains(upper))
                            names.Add(upper);
                    }
                }
            }

            return names;
        }

        private static List<BridgeXValue> ReadXData(Entity entity)
        {
            List<BridgeXValue> values = new List<BridgeXValue>();
            using (ResultBuffer data = entity.XData)
            {
                if (data == null)
                    return values;
                foreach (TypedValue value in data)
                {
                    object raw = value.Value;
                    object converted;
                    if (raw is string || raw is double || raw is short || raw is int || raw is long)
                        converted = raw;
                    else if (raw is Point3d)
                    {
                        Point3d point = (Point3d)raw;
                        converted = new[] { point.X, point.Y, point.Z };
                    }
                    else if (raw is byte[] || raw == null)
                        converted = null;
                    else
                        converted = Convert.ToString(raw, CultureInfo.InvariantCulture);
                    values.Add(new BridgeXValue(value.TypeCode, converted));
                }
            }

            return values;
        }

        private static bool TryExtents(Entity entity, out Extents3d extents)
        {
            try
            {
                extents = entity.GeometricExtents;
                return true;
            }
            catch (System.Exception)
            {
                extents = new Extents3d();
                return false;
            }
        }

        private static void Increment(SortedDictionary<string, int> counts, string key)
        {
            int count;
            counts.TryGetValue(key ?? "", out count);
            counts[key ?? ""] = count + 1;
        }
    }

    /// <summary>
    /// The command tools, run inside HVACAIRUN (or _Replay / _Serve): the proposals of BridgeHandlers (apply_norm,
    /// propose_ductline, export_boq). test_confirm exists in test mode only: it asks Yes/No (HVACAI_TEST_ANSWER answers
    /// it headless) and changes nothing.
    /// </summary>
    internal static class BridgeCommandTools
    {
        internal static void Run(BridgeHub hub, BridgeWork work, Document document, BridgeSelection selection)
        {
            switch (work.Tool.Name)
            {
                case BridgeToolNames.ApplyNorm:
                    BridgeHandlers.ApplyNorm(hub, work, document);
                    return;
                case BridgeToolNames.ProposeDuctLine:
                    BridgeHandlers.ProposeDuctLine(hub, work, document, selection);
                    return;
                case BridgeToolNames.ExportBoq:
                    BridgeHandlers.ExportBoq(hub, work, document, selection);
                    return;
                case BridgeToolNames.ApplyRooms:
                    BridgeHandlers.ApplyRooms(hub, work, document, selection);
                    return;
                case BridgeToolNames.ApplyLoads:
                    BridgeHandlers.ApplyLoads(hub, work, document);
                    return;
                case BridgeToolNames.ProposeUnits:
                    BridgeHandlers.ProposeUnits(hub, work, document, selection);
                    return;
                case BridgeToolNames.ProposeRoutes:
                    BridgeHandlers.ProposeRoutes(hub, work, document, selection);
                    return;
                case BridgeToolNames.ProposeLoadUnits:
                    BridgeHandlers.ProposeLoadUnits(hub, work, document, selection);
                    return;
                case BridgeToolNames.ProposeWaterSizes:
                    BridgeHandlers.ProposeWaterSizes(hub, work, document, selection);
                    return;
                case BridgeToolNames.MoveUnit:
                    BridgeHandlers.MoveUnit(hub, work, document, selection);
                    return;
                case BridgeToolNames.ProposeRisers:
                    BridgeHandlers.ProposeRisers(hub, work, document);
                    return;
                case BridgeToolNames.ReviewEdit:
                    BridgeHandlers.ReviewEdit(hub, work, document);
                    return;
            }

            if (work.Tool.Name == BridgeToolNames.TestReview && TestMode.Enabled)
            {
                BridgeHandlers.TestReview(hub, work, document);
                return;
            }

            if (work.Tool.Name == BridgeToolNames.TestConfirm && TestMode.Enabled)
            {
                int selected = selection == null ? 0 : selection.Ids.Length;
                hub.Progress(work, BridgeStages.WaitingYesNo);
                ConfirmAnswer answer = ProposalConfirm.Ask(document.Editor, string.Format(CultureInfo.InvariantCulture,
                    "\nAI bridge test request ({0} objects selected). Accept", selected), null);
                string text = ProposalConfirm.ToText(answer);
                string data = new BridgeJsonWriter().BeginObject()
                    .Prop("answer", text)
                    .Prop("selected", (long)selected)
                    .EndObject().ToString();
                hub.Succeed(work, data, new BridgeOutcome
                {
                    Answer = text,
                    Counts = new Dictionary<string, double> { { "selected", selected } }
                });
                return;
            }

            throw new BridgeException(BridgeErrorCodes.Failed, "The tool " + work.Tool.Name + " is not available in this add-in.");
        }
    }
}
