using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HvacAiCadAddin.Bridge;
using PipeCoreTests;

namespace BridgeCoreTests
{
    /// <summary>
    /// The AutoCAD-free parts of step 3: the result JSON writer, the settings file, the paths override, the checks
    /// before a request runs, the read-tool table and its args, cad_result (Immediate tools), the execution guard,
    /// the replay loop, and the JSON of the read tools with the add-in's privacy rule.
    /// </summary>
    internal static class ReadToolTests
    {
        public static void Run(string scratch)
        {
            Check.Case("json writer", JsonWriter);
            Check.Case("settings", Settings);
            Check.Case("paths override", () => Paths(Path.Combine(scratch, "home")));
            Check.Case("checks before run", Checks);
            Check.Case("tool table and args", ToolTable);
            Check.Case("cad_result", () => CadResult(Path.Combine(scratch, "result-log")));
            Check.Case("review states (phase C2)", () => ReviewStates(Path.Combine(scratch, "review-log")));
            Check.Case("review states kept by the queue", ReviewQueue);
            Check.Case("execution guard", ExecutionGuard);
            Check.Case("replay", Replay);
            Check.Case("drawing info json", DrawingInfoJson);
            Check.Case("selection json", SelectionJson);
            Check.Case("xdata and tagged json", TaggedJson);
        }

        // ---- JSON writer ------------------------------------------------------------------------------------

        private static void JsonWriter()
        {
            string json = new BridgeJsonWriter().BeginObject()
                .Prop("text", "Phòng \"họp\" \\ a\nb\tc\u0001\u2028")
                .Prop("half", 1.5)
                .Prop("tiny", 1e-5)
                .Prop("nan", double.NaN)
                .Prop("inf", double.PositiveInfinity)
                .Prop("big", 12345678901L)
                .Prop("yes", true)
                .Name("none").Null()
                .Name("list").BeginArray().Number(1).String("x").BeginObject().EndObject().BeginArray().EndArray().EndArray()
                .PropRaw("raw", "{\"a\":[1,2]}")
                .Name("point").Numbers(1.25, -2)
                .Name("counts").Counts(new SortedDictionary<string, int> { { "b", 2 }, { "a", 1 } })
                .EndObject().ToString();
            Check.Equal("writer output", "{\"text\":\"Phòng \\\"họp\\\" \\\\ a\\nb\\tc\\u0001\\u2028\",\"half\":1.5,\"tiny\":1E-05," +
                "\"nan\":null,\"inf\":null,\"big\":12345678901,\"yes\":true,\"none\":null,\"list\":[1,\"x\",{},[]]," +
                "\"raw\":{\"a\":[1,2]},\"point\":[1.25,-2],\"counts\":{\"a\":1,\"b\":2}}", json);
            Check.True("writer output is one JSON value", BridgeJson.IsSingleValue(json));
            Check.False("writer output has no line break", json.IndexOf('\n') >= 0 || json.IndexOf('\u2028') >= 0);

            Reply parsed = BridgeJson.FromJson<Reply>(new BridgeJsonWriter().BeginObject().Prop("message", "a\"b\\c\u0002").EndObject().ToString());
            Check.Equal("escaped text reads back", "a\"b\\c\u0002", parsed.Message);

            Check.Equal("top-level string", "\"x\"", new BridgeJsonWriter().String("x").ToString());
            Check.Equal("top-level number", "3", new BridgeJsonWriter().Number(3).ToString());
            Check.True("value without a name in an object throws",
                Throws<InvalidOperationException>(() => new BridgeJsonWriter().BeginObject().Number(1)));
            Check.True("name inside an array throws",
                Throws<InvalidOperationException>(() => new BridgeJsonWriter().BeginArray().Name("a")));
            Check.True("unclosed object cannot be finished",
                Throws<InvalidOperationException>(() => new BridgeJsonWriter().BeginObject().ToString()));
            Check.True("empty writer cannot be finished", Throws<InvalidOperationException>(() => new BridgeJsonWriter().ToString()));
            Check.True("a second top-level value throws",
                Throws<InvalidOperationException>(() => new BridgeJsonWriter().Number(1).Number(2)));
            Check.True("mismatched close throws",
                Throws<InvalidOperationException>(() => new BridgeJsonWriter().BeginObject().EndArray()));
            Check.True("raw text that is not one value throws",
                Throws<ArgumentException>(() => new BridgeJsonWriter().Raw("{\"a\":1} {")));
            Check.True("raw text with a line break throws",
                Throws<ArgumentException>(() => new BridgeJsonWriter().Raw("{\"a\":\n1}")));
        }

        // ---- settings and paths -----------------------------------------------------------------------------

        private static void Settings()
        {
            Check.False("autostart is off by default", BridgeSettings.CreateDefault().Autostart);
            Check.False("empty file keeps the default", BridgeSettings.Deserialize("").Autostart);
            Check.False("null text keeps the default", BridgeSettings.Deserialize(null).Autostart);
            Check.True("autostart=1", BridgeSettings.Deserialize("autostart=1").Autostart);
            Check.True("AUTOSTART = on (case, spaces)", BridgeSettings.Deserialize("other=x\r\n AUTOSTART = on \r\n").Autostart);
            Check.True("true", BridgeSettings.Deserialize("autostart=TRUE").Autostart);
            Check.False("autostart=0", BridgeSettings.Deserialize("autostart=0").Autostart);
            Check.False("unknown value keeps the default", BridgeSettings.Deserialize("autostart=maybe").Autostart);
            Check.False("the last valid line wins", BridgeSettings.Deserialize("autostart=1\nautostart=off").Autostart);
            BridgeSettings on = new BridgeSettings { Autostart = true };
            Check.Equal("serialize on", "autostart=1\r\n", on.Serialize());
            Check.True("round trip on", BridgeSettings.Deserialize(on.Serialize()).Autostart);
            Check.False("round trip off", BridgeSettings.Deserialize(BridgeSettings.CreateDefault().Serialize()).Autostart);
            Check.Equal("settings file name", "HVACAIBRIDGE.settings", BridgeSettings.FileName);
        }

        private static void Paths(string home)
        {
            string before = Environment.GetEnvironmentVariable(BridgePaths.HomeVariable);
            try
            {
                Environment.SetEnvironmentVariable(BridgePaths.HomeVariable, null);
                string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HvacAiCad");
                Check.Equal("default home", local, BridgePaths.Home);
                Check.Equal("default sessions", Path.Combine(local, "bridge", "sessions"), BridgePaths.SessionsDirectory);
                Check.Equal("default log", Path.Combine(local, "bridge", "log"), BridgePaths.LogDirectory);
                Check.Equal("default work", Path.Combine(local, "work", "bridge"), BridgePaths.WorkDirectory);

                Environment.SetEnvironmentVariable(BridgePaths.HomeVariable, "  " + home + "  ");
                Check.Equal("override home (trimmed)", Path.GetFullPath(home), BridgePaths.Home);
                Check.Equal("override sessions", Path.Combine(Path.GetFullPath(home), "bridge", "sessions"), BridgePaths.SessionsDirectory);
                Check.Equal("override log", Path.Combine(Path.GetFullPath(home), "bridge", "log"), BridgePaths.LogDirectory);
                Check.Equal("override work", Path.Combine(Path.GetFullPath(home), "work", "bridge"), BridgePaths.WorkDirectory);

                Environment.SetEnvironmentVariable(BridgePaths.HomeVariable, "   ");
                Check.Equal("blank override is ignored", local, BridgePaths.Home);
            }
            finally
            {
                Environment.SetEnvironmentVariable(BridgePaths.HomeVariable, before);
            }
        }

        // ---- checks -----------------------------------------------------------------------------------------

        private static void Checks()
        {
            BridgeToolSpec[] table = BridgeTools.CreateTable(true);
            BridgeToolSpec info = table.First(t => t.Name == BridgeToolNames.DrawingInfo);
            BridgeToolSpec selection = table.First(t => t.Name == BridgeToolNames.Selection);
            BridgeToolSpec confirm = table.First(t => t.Name == BridgeToolNames.TestConfirm);
            int calls = 0;
            Func<int> none = () => { calls++; return 0; };
            Func<int> three = () => { calls++; return 3; };

            BridgeRefusal r = BridgeChecks.BeforeRun(selection, null, "AutoCAD", false, null, none);
            Check.Equal("no document first", BridgeErrorCodes.NoDocument, r == null ? null : r.Code);
            Check.Contains("no document names the CAD", r == null ? "" : r.Message, "AutoCAD");
            Check.Equal("no document does not read the selection", 0, calls);

            r = BridgeChecks.BeforeRun(selection, "M-1-07.dwg", "ZWCAD", true, "M-4-12.dwg", none);
            Check.Equal("other drawing: document_changed", BridgeErrorCodes.DocumentChanged, r == null ? null : r.Code);
            Check.Contains("document_changed names both", r == null ? "" : r.Message, "M-4-12.dwg, not M-1-07.dwg");
            Check.Equal("document_changed before nothing_selected", 0, calls);

            Check.True("same drawing ignoring case and folder",
                BridgeChecks.BeforeRun(info, @"C:\jobs\m-1-07.DWG", "AutoCAD", true, "M-1-07.dwg", none) == null);
            Check.True("forward slashes", BridgeChecks.SameDrawing("D:/a/b/Plan.dwg", "plan.dwg"));
            Check.False("different names", BridgeChecks.SameDrawing("Plan.dwg", "Plan2.dwg"));
            Check.Equal("file name of a bare name", "x.dwg", BridgeChecks.FileNameOf(" x.dwg "));
            Check.Equal("file name of an invalid path does not throw", "b<|>.dwg", BridgeChecks.FileNameOf("a\\b<|>.dwg"));
            Check.Equal("file name of null", "", BridgeChecks.FileNameOf(null));

            r = BridgeChecks.BeforeRun(selection, null, "AutoCAD", true, "a.dwg", none);
            Check.Equal("empty pickfirst: nothing_selected", BridgeErrorCodes.NothingSelected, r == null ? null : r.Code);
            Check.Contains("nothing_selected tells the AI what to ask", r == null ? "" : r.Message, "Ask the user to select");
            r = BridgeChecks.BeforeRun(confirm, null, "AutoCAD", true, "a.dwg", none);
            Check.Equal("command tool with empty pickfirst: nothing_selected", BridgeErrorCodes.NothingSelected, r == null ? null : r.Code);
            Check.True("selection present passes", BridgeChecks.BeforeRun(selection, null, "AutoCAD", true, "a.dwg", three) == null);
            calls = 0;
            Check.True("tool without selection passes", BridgeChecks.BeforeRun(info, null, "AutoCAD", true, "a.dwg", none) == null);
            Check.Equal("tool without selection never reads it", 0, calls);
            Check.True("expect_drawing empty string is no expectation",
                BridgeChecks.BeforeRun(info, "", "AutoCAD", true, "a.dwg", none) == null);
            r = BridgeChecks.BeforeRun(info, "a.dwg", "AutoCAD", true, "", none);
            Check.Contains("unnamed active drawing", r == null ? "" : r.Message, "(unnamed)");
        }

        // ---- tool table -------------------------------------------------------------------------------------

        private static void ToolTable()
        {
            BridgeToolSpec[] production = BridgeTools.CreateTable(false);
            Check.Equal("production tools", "cad_drawing_info,cad_selection,cad_tagged,cad_result,apply_norm,propose_ductline,export_boq,apply_rooms,apply_loads,propose_units,propose_routes,propose_load_units,propose_water_sizes,move_unit,propose_risers,review_read,review_edit",
                string.Join(",", production.Select(t => t.Name)));
            Check.Equal("kinds", "Read,Read,Read,Immediate,Command,Command,Command,Command,Command,Command,Command,Command,Command,Command,Command,Read,Command", string.Join(",", production.Select(t => t.Kind)));
            Check.Equal("needs selection", "False,True,False,False,False,True,True,False,False,True,True,True,True,True,False,False,False", string.Join(",", production.Select(t => t.NeedsSelection)));
            BridgeToolSpec[] test = BridgeTools.CreateTable(true);
            Check.Equal("test mode adds test_confirm", "test_confirm", test.Last().Name);
            Check.Equal("test_confirm is a command tool", BridgeToolKind.Command, test.Last().Kind);
            Check.True("test_confirm needs a selection", test.Last().NeedsSelection);

            BridgeHub hub = new BridgeHub(FakeTools.Hello, test);
            MemorySink sink = new MemorySink();
            Action<string, string, string> expect = (name, line, code) =>
            {
                hub.HandleText(line, sink);
                Reply reply = Reply.Parse(sink.Last);
                Check.Equal(name, code, reply.Type == "error" ? reply.Code : reply.Type);
            };
            expect("tagged without kind", Request("t1", "cad_tagged", "{}"), "bad_args");
            expect("tagged unknown kind", Request("t2", "cad_tagged", "{\"kind\":\"walls\"}"), "bad_args");
            expect("tagged kind is case-sensitive", Request("t3", "cad_tagged", "{\"kind\":\"Rooms\"}"), "bad_args");
            expect("tagged region of 3", Request("t4", "cad_tagged", "{\"kind\":\"rooms\",\"region\":[0,0,1]}"), "bad_args");
            expect("tagged limit 0", Request("t5", "cad_tagged", "{\"kind\":\"rooms\",\"limit\":0}"), "bad_args");
            expect("tagged limit too big", Request("t6", "cad_tagged", "{\"kind\":\"rooms\",\"limit\":20001}"), "bad_args");
            expect("tagged region of text", Request("t7", "cad_tagged", "{\"kind\":\"rooms\",\"region\":[\"a\",0,1,2]}"), "bad_args");
            expect("selection snapshot as text", Request("t8", "cad_selection", "{\"snapshot\":\"yes\"}"), "bad_args");
            expect("result without id", Request("t9", "cad_result", "{}"), "bad_args");
            expect("result with a bad id", Request("t10", "cad_result", "{\"id\":\"a b\"}"), "bad_args");
            Check.Equal("nothing was queued by bad args", 0, hub.Queue.WaitingCount);

            foreach (string kind in BridgeTaggedKinds.All)
                expect("tagged kind " + kind, Request("k-" + kind, "cad_tagged", "{\"kind\":\"" + kind + "\"}"), "ack");
            expect("tagged with region and limit", Request("k-region", "cad_tagged",
                "{\"kind\":\"loads\",\"region\":[10,20,-5,0],\"limit\":20000}"), "ack");
            expect("selection without args", Request("s1", "cad_selection", null), "ack");
            expect("selection with snapshot", Request("s2", "cad_selection", "{\"snapshot\":true}"), "ack");
            expect("drawing info", Request("d1", "cad_drawing_info", "{}"), "ack");

            BridgeWork work;
            List<BridgeWork> taken = new List<BridgeWork>();
            while ((work = hub.TakeNext()) != null)
            {
                taken.Add(work);
                hub.Succeed(work, "{}");
            }

            BridgeWork region = taken.First(w => w.Id == "k-region");
            BridgeTaggedArgs regionArgs = region.ArgsAs<BridgeTaggedArgs>();
            Check.Equal("region kept", 4, regionArgs.Region.Length);
            Check.Equal("limit kept", 20000, regionArgs.EffectiveLimit);
            Check.Equal("default limit", BridgeTools.DefaultTaggedLimit, taken.First(w => w.Id == "k-rooms").ArgsAs<BridgeTaggedArgs>().EffectiveLimit);
            Check.False("snapshot default false", taken.First(w => w.Id == "s1").ArgsAs<BridgeSelectionArgs>().Snapshot);
            Check.True("snapshot true", taken.First(w => w.Id == "s2").ArgsAs<BridgeSelectionArgs>().Snapshot);

            Check.Equal("apps of rooms", "HVACAI_ROOM", string.Join(",", BridgeTaggedKinds.AppsOf("rooms")));
            Check.Equal("apps of norm_tags", "HVACAI_PIPE,HVACAI_DUCT", string.Join(",", BridgeTaggedKinds.AppsOf("norm_tags")));
            Check.True("apps of an unknown kind", BridgeTaggedKinds.AppsOf("ROOMS") == null);
        }

        // ---- cad_result -------------------------------------------------------------------------------------

        private static void CadResult(string logDir)
        {
            BridgeHub hub = new BridgeHub(FakeTools.Hello, BridgeTools.CreateTable(true), new BridgeLog(logDir), null, 77);
            MemorySink sink = new MemorySink();
            hub.HandleText(Request("first", "cad_drawing_info", "{}"), sink);
            hub.HandleText(Request("second", "cad_tagged", "{\"kind\":\"rooms\"}"), sink);
            hub.HandleText(Request("third", "cad_tagged", "{\"kind\":\"units\"}"), sink);

            Reply ack;
            Reply result;
            AskResult(hub, sink, "q1", "second", out ack, out result);
            Check.Equal("cad_result ack position 0", 0, ack.Position ?? -1);
            Check.Equal("cad_result answers at once", "result", result.Type);
            Check.Contains("queued with position", sink.Last, "\"state\":\"queued\",\"position\":2,\"tool\":\"cad_tagged\"");
            Check.Equal("cad_result is not queued", 3, hub.Queue.WaitingCount);

            BridgeWork running = hub.TakeNext();
            AskResult(hub, sink, "q2", "first", out ack, out result);
            Check.Contains("running", sink.Last, "\"data\":{\"id\":\"first\",\"state\":\"running\",\"tool\":\"cad_drawing_info\"}");

            hub.Succeed(running, "{\"layers\":3}", new BridgeOutcome { Answer = "yes" });
            AskResult(hub, sink, "q3", "first", out ack, out result);
            Check.Contains("done with the final line", sink.Last,
                "\"data\":{\"id\":\"first\",\"state\":\"done\",\"final\":{\"v\":1,\"type\":\"result\",\"id\":\"first\",\"ok\":true,\"data\":{\"layers\":3}}}");
            Check.True("cad_result reply is one JSON value", BridgeJson.IsSingleValue(sink.Last));

            BridgeWork second = hub.TakeNext();
            hub.Fail(second, BridgeErrorCodes.NothingSelected, "Nothing is selected in FakeCAD.");
            AskResult(hub, sink, "q4", "second", out ack, out result);
            Check.Contains("done with the final error", sink.Last, "\"final\":{\"v\":1,\"type\":\"error\",\"id\":\"second\",\"code\":\"nothing_selected\"");

            AskResult(hub, sink, "q5", "never-sent", out ack, out result);
            Check.Contains("unknown id", sink.Last, "\"data\":{\"id\":\"never-sent\",\"state\":\"unknown\"}");
            AskResult(hub, sink, "q6", "q1", out ack, out result);
            Check.Contains("cad_result calls are not kept", sink.Last, "\"state\":\"unknown\"");

            hub.HandleText("{\"v\":1,\"type\":\"cancel\",\"id\":\"third\"}", sink);
            AskResult(hub, sink, "q7", "third", out ack, out result);
            Check.Contains("cancelled request: done with error cancelled", sink.Last, "\"code\":\"cancelled\"");

            string[] log = File.ReadAllLines(new BridgeLog(logDir).PathFor(DateTime.UtcNow), Encoding.UTF8);
            Check.True("cad_result calls are logged", log.Count(l => l.Contains("\"tool\":\"cad_result\"") && l.Contains("\"status\":\"ok\"")) == 7,
                log.Length.ToString());
            Check.True("log of cad_result has its args", log.Any(l => l.Contains("\"id\":\"q5\"") && l.Contains("\"args\":{\"id\":\"never-sent\"}")));

            BridgeQueue queue = new BridgeQueue();
            Check.Equal("lookup of null id", BridgeLookup.Unknown, queue.Lookup(null).State);
        }

        // ---- the review that a request leaves open (phase C2 of docs/SIZING_REVIEW_PLAN.md) -----------------------

        private static string StateOf(BridgeHub hub, string id)
        {
            return BridgeTools.ResultData(hub, id);
        }

        private static void ReviewStates(string logDir)
        {
            BridgeHub hub = new BridgeHub(FakeTools.Hello, BridgeTools.CreateTable(true), new BridgeLog(logDir), null, 78);
            MemorySink sink = new MemorySink();
            hub.HandleText(Request("rv1", "apply_rooms", "{\"snapshot\":\"s1\",\"review\":true}"), sink);
            hub.HandleText(Request("next", "cad_drawing_info", "{}"), sink);
            Check.Equal("both queued", 2, hub.Queue.WaitingCount);

            BridgeWork review = hub.TakeNext();
            Check.True("the review request is first", review != null && review.Id == "rv1");
            Check.True("the args carry review", review.ArgsAs<BridgeApplyRoomsArgs>().ReviewRequested);
            Check.Contains("running before it answers", StateOf(hub, "rv1"), "\"state\":\"running\"");
            hub.SucceedReview(review, "{\"answer\":\"review_open\",\"review_id\":\"rv1\",\"drafts\":3}", new BridgeOutcome { Answer = "review_open" });

            // The request is done and the queue is free: the next request can run while the user reviews.
            Check.True("no request is running any more", hub.Queue.Running == null);
            BridgeWork other = hub.TakeNext();
            Check.True("the queue is free for the next request", other != null && other.Id == "next");
            hub.Succeed(other, "{\"layers\":1}");

            string open = StateOf(hub, "rv1");
            Check.Contains("review_open is the state", open, "\"state\":\"review_open\"");
            Check.Contains("final is the result it returned", open, "\"final\":{\"v\":1,\"type\":\"result\",\"id\":\"rv1\",\"ok\":true,\"data\":{\"answer\":\"review_open\"");
            Check.Contains("review data of an open review", open, "\"review\":{}");
            Check.True("one JSON value", BridgeJson.IsSingleValue(open));
            Check.Contains("an ordinary finished request stays done", StateOf(hub, "next"), "\"state\":\"done\"");
            Check.False("an ordinary finished request has no review", StateOf(hub, "next").Contains("\"review\""));

            // The id stays taken while the review is kept.
            MemorySink again = new MemorySink();
            hub.HandleText(Request("rv1", "cad_drawing_info", "{}"), again);
            Check.Contains("the id of a review cannot be reused", again.Last, "already in use");

            Check.True("the end is recorded", hub.EndReview("rv1", "apply_rooms", "committed",
                "{\"written\":{\"rooms\":3,\"layer\":\"HVAC-ROOM\"},\"left_as_drafts\":0,\"undo\":\"U once\"}",
                new BridgeOutcome { Counts = new Dictionary<string, double> { { "written", 3 } } }));
            string committed = StateOf(hub, "rv1");
            Check.Contains("committed is the state", committed, "\"state\":\"committed\"");
            Check.Contains("committed data", committed, "\"review\":{\"written\":{\"rooms\":3,\"layer\":\"HVAC-ROOM\"},\"left_as_drafts\":0,\"undo\":\"U once\"}");
            Check.Contains("the first result is still there", committed, "\"final\":{\"v\":1,\"type\":\"result\"");
            Check.True("committed is one JSON value", BridgeJson.IsSingleValue(committed));

            // The first end wins.
            Check.False("a second end is ignored", hub.EndReview("rv1", "apply_rooms", "abandoned", "{\"reason\":\"x\"}"));
            Check.Contains("still committed", StateOf(hub, "rv1"), "\"state\":\"committed\"");

            // The other end states, each on a review of its own.
            foreach (string state in new[] { "cancelled", "abandoned" })
            {
                string id = "rv-" + state;
                hub.HandleText(Request(id, "apply_rooms", "{\"snapshot\":\"s1\",\"review\":true}"), sink);
                BridgeWork work = hub.TakeNext();
                hub.SucceedReview(work, "{\"answer\":\"review_open\"}");
                Check.Contains(state + " review is open first", StateOf(hub, id), "\"state\":\"review_open\"");
                string data = state == "cancelled" ? "{\"drafts_erased\":3}" : "{\"reason\":\"the drawing was closed\"}";
                Check.True(state + " is recorded", hub.EndReview(id, "apply_rooms", state, data));
                Check.Contains(state + " is the state", StateOf(hub, id), "\"state\":\"" + state + "\"");
                Check.Contains(state + " data", StateOf(hub, id), "\"review\":" + data);
            }

            bool threw = false;
            try
            {
                hub.EndReview("rv1", "apply_rooms", "review_open", "{}");
            }
            catch (ArgumentException)
            {
                threw = true;
            }

            Check.True("review_open is not an end", threw);
            threw = false;
            try
            {
                hub.EndReview("rv1", "apply_rooms", "done", "{}");
            }
            catch (ArgumentException)
            {
                threw = true;
            }

            Check.True("an unknown state is refused", threw);

            // A result over the line limit becomes error failed and opens no review.
            hub.HandleText(Request("rv-big", "apply_rooms", "{\"snapshot\":\"s1\",\"review\":true}"), sink);
            BridgeWork big = hub.TakeNext();
            hub.SucceedReview(big, "{\"text\":\"" + new string('x', BridgeProtocol.MaxLineBytes) + "\"}");
            string failed = StateOf(hub, "rv-big");
            Check.Contains("too large: done", failed, "\"state\":\"done\"");
            Check.Contains("too large: error failed", failed, "\"code\":\"failed\"");
            Check.False("too large: no review", failed.Contains("\"review\""));

            // The log: the request, then the late end as an event of the same id.
            string[] log = File.ReadAllLines(new BridgeLog(logDir).PathFor(DateTime.UtcNow), Encoding.UTF8);
            Check.True("the request is logged with answer review_open",
                log.Any(l => l.Contains("\"id\":\"rv1\"") && l.Contains("\"answer\":\"review_open\"") && !l.Contains("\"event\"")));
            string end = log.FirstOrDefault(l => l.Contains("\"id\":\"rv1\"") && l.Contains("\"event\":\"review_end\"")) ?? "";
            Check.Contains("the end is logged as an event", end, "\"answer\":\"committed\"");
            Check.Contains("the end keeps the tool", end, "\"tool\":\"apply_rooms\"");
            Check.Contains("the end keeps the counts", end, "\"written\":3");
            Check.Equal("one end per review in the log", 1, log.Count(l => l.Contains("\"id\":\"rv1\"") && l.Contains("\"event\"")));
            Check.True("the ignored end is not logged", !log.Any(l => l.Contains("\"answer\":\"abandoned\"") && l.Contains("\"id\":\"rv1\"")));
            Check.True("every log line is one JSON value", log.All(BridgeJson.IsSingleValue));
        }

        private static void ReviewQueue()
        {
            // At most 16 reviews are kept: the oldest ended one goes first, then the oldest open one.
            BridgeQueue queue = new BridgeQueue();
            for (int i = 1; i <= BridgeQueue.ReviewsKept; i++)
                queue.SetReview("r" + i, "review_open", "{}");
            queue.SetReview("r3", "committed", "{\"n\":3}");
            queue.SetReview("r17", "review_open", "{}");
            string state;
            string data;
            Check.False("the oldest ended review was dropped", queue.TryGetReview("r3", out state, out data));
            Check.True("the older open one is kept", queue.TryGetReview("r1", out state, out data) && state == "review_open");
            for (int i = 18; i <= 40; i++)
                queue.SetReview("r" + i, "review_open", "{}");
            Check.False("with only open reviews the oldest goes", queue.TryGetReview("r1", out state, out data));
            Check.True("the newest is kept", queue.TryGetReview("r40", out state, out data));

            Check.Equal("an end replaces the state", "abandoned", EndOf(queue, "r40", "abandoned"));
            Check.True("an unknown review is not found", !queue.TryGetReview("nope", out state, out data) && state == null);
            bool threw = false;
            try
            {
                queue.SetReview("", "committed", "{}");
            }
            catch (ArgumentException)
            {
                threw = true;
            }

            Check.True("a review needs an id", threw);

            // The review outlives the final line of its request (only the last finals are kept).
            BridgeQueue small = new BridgeQueue(16, 1);
            BridgeHub hub = new BridgeHub(FakeTools.Hello, BridgeTools.CreateTable(true), null, small, 79);
            MemorySink sink = new MemorySink();
            hub.HandleText(Request("a1", "apply_rooms", "{\"snapshot\":\"s1\",\"review\":true}"), sink);
            hub.SucceedReview(hub.TakeNext(), "{\"answer\":\"review_open\"}");
            hub.HandleText(Request("a2", "cad_drawing_info", "{}"), sink);
            hub.Succeed(hub.TakeNext(), "{}");
            Check.Equal("the final of a1 was pushed out", BridgeLookup.Done, small.Lookup("a1").State);
            Check.True("but the review is still known", small.Lookup("a1").FinalLine == null && small.Lookup("a1").ReviewState == "review_open");
            string text = BridgeTools.ResultData(hub, "a1");
            Check.Contains("state is review_open", text, "\"state\":\"review_open\"");
            Check.False("no final to show", text.Contains("\"final\""));
            Check.True("one JSON value", BridgeJson.IsSingleValue(text));
        }

        private static string EndOf(BridgeQueue queue, string id, string state)
        {
            queue.SetReview(id, state, "{}");
            string read;
            string data;
            queue.TryGetReview(id, out read, out data);
            return read;
        }

        private static void AskResult(BridgeHub hub, MemorySink sink, string id, string target, out Reply ack, out Reply result)
        {
            int before = sink.Count;
            hub.HandleText(Request(id, "cad_result", "{\"id\":\"" + target + "\"}"), sink);
            List<string> lines;
            lock (sink.Lines)
                lines = sink.Lines.Skip(before).ToList();
            Check.Equal("cad_result " + id + ": two replies", 2, lines.Count);
            ack = lines.Count > 0 ? Reply.Parse(lines[0]) : new Reply();
            result = lines.Count > 1 ? Reply.Parse(lines[1]) : new Reply();
            Check.Equal("cad_result " + id + ": ack first", "ack", ack.Type);
        }

        // ---- execution guard and replay ---------------------------------------------------------------------

        private static void ExecutionGuard()
        {
            BridgeHub hub = new BridgeHub(FakeTools.Hello, BridgeTools.CreateTable(true));
            MemorySink sink = new MemorySink();
            string[] ids = { "g1", "g2", "g3", "g4" };
            foreach (string id in ids)
                hub.HandleText(Request(id, "cad_drawing_info", "{}"), sink);

            BridgeExecution.Run(hub, hub.TakeNext(), w => { throw new BridgeException(BridgeErrorCodes.NothingSelected, "empty"); });
            Check.Equal("BridgeException keeps its code", "nothing_selected", Reply.Parse(sink.Last).Code);
            BridgeExecution.Run(hub, hub.TakeNext(), w => { throw new InvalidOperationException("boom"); });
            Check.Contains("other exception: failed", sink.Last, "\"code\":\"failed\",\"message\":\"InvalidOperationException: boom\"");
            BridgeExecution.Run(hub, hub.TakeNext(), w => { });
            Check.Contains("no result: failed", sink.Last, "ended without a result");
            int before = sink.Count;
            BridgeExecution.Run(hub, hub.TakeNext(), w => hub.Succeed(w, "{\"ok\":1}"));
            Check.Equal("a result is sent once", before + 1, sink.Count);
            Check.Equal("result", "result", Reply.Parse(sink.Last).Type);
            Check.True("queue empty", hub.Queue.Running == null && hub.Queue.WaitingCount == 0);
        }

        private static void Replay()
        {
            BridgeHub hub = new BridgeHub(FakeTools.Hello, FakeTools.Table());
            string big = "{\"v\":1,\"type\":\"request\",\"id\":\"big\",\"tool\":\"echo\",\"privacy\":\"normal\",\"args\":{\"text\":\"" +
                new string('a', BridgeProtocol.MaxLineBytes) + "\"}}";
            string[] lines =
            {
                "# a comment",
                "",
                "\uFEFF{\"v\":1,\"type\":\"hello\"}",
                Request("r1", "echo", "{\"text\":\"Phòng\"}"),
                "   ",
                Request("r2", "slow", "{\"ms\":0,\"answer\":\"no\"}"),
                "{not json",
                Request("r3", "nope", "{}"),
                Request("r4", "fail", "{}"),
                big,
                Request("r5", "needs_selection", "{}")
            };
            List<string> replies = BridgeReplay.Run(hub, lines, w => FakeTools.Run(hub, w));
            string[] kinds = replies.Select(r => { Reply p = Reply.Parse(r); return p.Type + (p.Code == null ? "" : ":" + p.Code) + (p.Id == null ? "" : "@" + p.Id); }).ToArray();
            Check.Equal("replay replies in order",
                "hello|ack@r1|result@r1|ack@r2|progress@r2|result@r2|error:bad_request|error:unknown_tool@r3|ack@r4|error:failed@r4|" +
                "error:bad_request|ack@r5|error:nothing_selected@r5",
                string.Join("|", kinds));
            Check.Contains("echo saw its args", replies[2], "\"args\":{\"text\":\"Phòng\"}");
            Check.Contains("slow answered no", replies[5], "\"answer\":\"no\"");
            Check.Contains("oversized line refused", replies[10], "larger than");
            Check.True("nothing left", hub.Queue.Running == null && hub.Queue.WaitingCount == 0);

            List<string> guarded = BridgeReplay.Run(new BridgeHub(FakeTools.Hello, FakeTools.Table()),
                new[] { Request("x1", "echo", "{}") }, w => { throw new IOException("disk"); });
            Check.Contains("replay guards a throwing handler", guarded.Last(), "\"code\":\"failed\",\"message\":\"IOException: disk\"");
            Check.Equal("replay of nothing", 0, BridgeReplay.Run(hub, null, w => { }).Count);
        }

        // ---- read-tool JSON ---------------------------------------------------------------------------------

        private static void DrawingInfoJson()
        {
            BridgeDrawingModel model = new BridgeDrawingModel
            {
                Cad = "AutoCAD",
                CadVersion = "24.0",
                Drawing = "Công ty A.dwg",
                InsUnits = 4,
                Extents = new[] { 0.12345, -1.0, 1000.0, 2000.5 },
                ModelSpaceObjects = 7,
                CurrentLayer = "0"
            };
            model.Layers.Add(new BridgeLayerInfo { Name = "b-wall", Objects = 5, Locked = true });
            model.Layers.Add(new BridgeLayerInfo { Name = "A-WALL", Objects = 2, Off = true, Frozen = true });
            model.Layers.Add(new BridgeLayerInfo { Name = "0" });
            model.AppCounts["HVACAI_ROOM"] = 3;
            string normal = BridgeReadJson.DrawingInfo(model, BridgePrivacy.Normal);
            Check.Equal("drawing info", "{\"cad\":\"AutoCAD\",\"cad_version\":\"24.0\",\"drawing\":\"Công ty A.dwg\",\"insunits\":4,\"units\":\"mm\"," +
                "\"extents\":{\"min\":[0.123,-1],\"max\":[1000,2000.5]},\"model_space_objects\":7,\"current_layer\":\"0\",\"layers_total\":3," +
                "\"layers\":[{\"name\":\"0\",\"objects\":0},{\"name\":\"A-WALL\",\"objects\":2,\"off\":true,\"frozen\":true}," +
                "{\"name\":\"b-wall\",\"objects\":5,\"locked\":true}],\"hvacai\":{\"HVACAI_ROOM\":3},\"review_windows\":[]}", normal);
            Check.Equal("redact keeps the text (Python masks it)", normal, BridgeReadJson.DrawingInfo(model, BridgePrivacy.Redact));
            string numbers = BridgeReadJson.DrawingInfo(model, BridgePrivacy.NumbersOnly);
            Check.False("numbers_only drops the drawing name", numbers.Contains("drawing"));
            Check.Contains("numbers_only keeps layer names (Phase 1 rule)", numbers, "\"name\":\"A-WALL\"");
            model.Extents = null;
            Check.Contains("no extents", BridgeReadJson.DrawingInfo(model, BridgePrivacy.Normal), "\"extents\":null");
            Check.Equal("units m", "m", BridgeReadJson.UnitsName(6));
            Check.Equal("units unknown", "code 99", BridgeReadJson.UnitsName(99));
        }

        private static void SelectionJson()
        {
            BridgeSelectionModel model = new BridgeSelectionModel { Source = "pickfirst", Count = 3, Box = new[] { 1.0, 2.0, 3.5, 4.0 } };
            model.ByType["LINE"] = 2;
            model.ByType["INSERT"] = 1;
            model.ByLayer["M-DUCT"] = 3;
            Check.Equal("selection", "{\"count\":3,\"source\":\"pickfirst\",\"by_type\":{\"INSERT\":1,\"LINE\":2},\"by_layer\":{\"M-DUCT\":3}," +
                "\"bbox\":{\"min\":[1,2],\"max\":[3.5,4]}}", BridgeReadJson.Selection(model, BridgePrivacy.Normal));
            model.Box = null;
            model.Snapshot = new BridgeSnapshotInfo { Folder = @"C:\w\bridge\s2", Dxf = @"C:\w\bridge\s2\selection.dxf", Handles = @"C:\w\bridge\s2\handles.json", Objects = 3 };
            Check.Contains("selection with snapshot", BridgeReadJson.Selection(model, BridgePrivacy.NumbersOnly),
                "\"bbox\":null,\"snapshot\":{\"folder\":\"C:\\\\w\\\\bridge\\\\s2\",\"dxf\":\"C:\\\\w\\\\bridge\\\\s2\\\\selection.dxf\"," +
                "\"handles\":\"C:\\\\w\\\\bridge\\\\s2\\\\handles.json\",\"objects\":3}");
        }

        private static void TaggedJson()
        {
            List<BridgeXValue> xdata = new List<BridgeXValue>
            {
                X(1001, "HVACAI_ROOM"), X(1000, "R1"), X(1000, "room"), X(1000, "Phòng họp"), X(1040, 25.5),
                X(1001, "ACAD"), X(1000, "skip me"),
                X(1001, "hvacai_load"), X(1000, "office"), X(1040, 150.0), X(1040, 3.825), X(1040, 1.1)
            };
            List<KeyValuePair<string, List<BridgeXValue>>> apps = BridgeXData.SplitHvacApps(xdata);
            Check.Equal("split keeps HVACAI apps, upper case", "HVACAI_ROOM,HVACAI_LOAD", string.Join(",", apps.Select(a => a.Key)));
            Check.Equal("room values", 4, apps[0].Value.Count);
            Check.Equal("load values", 4, apps[1].Value.Count);
            Check.Equal("values before any app are dropped", 0,
                BridgeXData.SplitHvacApps(new[] { X(1000, "orphan") }).Count);

            BridgeTaggedItem room = new BridgeTaggedItem { Handle = "1A2", Type = "LWPOLYLINE", Layer = "HVAC-ROOM", Center = new[] { 1.0004, 2.5 }, Apps = apps };
            BridgeTaggedItem label = new BridgeTaggedItem
            {
                Handle = "1A3", Type = "MTEXT", Layer = "HVAC-ROOM-TEXT",
                Apps = BridgeXData.SplitHvacApps(new[] { X(1001, "HVACAI_ROOM"), X(1000, "R1"), X(1000, "label") })
            };
            Check.True("room matches rooms", BridgeTaggedKinds.Matches("rooms", room));
            Check.False("room label does not", BridgeTaggedKinds.Matches("rooms", label));
            Check.True("room with load matches loads", BridgeTaggedKinds.Matches("loads", room));
            Check.False("label does not match loads", BridgeTaggedKinds.Matches("loads", label));
            Check.False("unknown kind", BridgeTaggedKinds.Matches("walls", room));

            BridgeTaggedItem unit = new BridgeTaggedItem
            {
                Handle = "2B", Type = "INSERT", Layer = "EIA_1 MECHANICAL EQUIPMENT", Block = "FCU-CAS-5.6 kW",
                Apps = BridgeXData.SplitHvacApps(new[]
                {
                    X(1001, "HVACAI_PLACED"), X(1000, "R1"), X(1071, 50), X(1040, 5.6), X(1070, (short)1), X(1070, (short)2),
                    X(1001, "HVACAI_ODU"), X(1070, (short)10), X(1071, 250), X(1071, 280), X(1040, 112.0), X(1070, (short)6),
                    X(1001, "HVACAI_RISER"), X(1000, "R-A"), X(1000, "Tầng 3"), X(1070, (short)2), X(1071, 100), X(1071, 300), X(1000, "15.9/9.5"),
                    X(1001, "HVACAI_DRAFT"), X(1000, "refrig"),
                    X(1001, "HVACAI_PIPE"), X(1000, "WS"), X(1005, "3F"), X(1040, 40.0), X(1010, new[] { 1.23456, 2.0, 0.0 }), X(1004, null)
                })
            };
            string normal = BridgeReadJson.Tagged("units", new[] { room, unit }, 5, BridgePrivacy.Normal);
            Check.Equal("tagged normal", "{\"kind\":\"units\",\"apps\":[\"HVACAI_PLACED\"],\"count\":2,\"total\":5,\"truncated\":true,\"items\":[" +
                "{\"handle\":\"1A2\",\"type\":\"LWPOLYLINE\",\"layer\":\"HVAC-ROOM\",\"center\":[1,2.5]," +
                "\"room\":{\"id\":\"R1\",\"kind\":\"room\",\"name\":\"Phòng họp\",\"area_m2\":25.5}," +
                "\"load\":{\"room_type\":\"office\",\"w_per_m2\":150,\"kw\":3.825,\"safety\":1.1}}," +
                "{\"handle\":\"2B\",\"type\":\"INSERT\",\"layer\":\"EIA_1 MECHANICAL EQUIPMENT\",\"block\":\"FCU-CAS-5.6 kW\"," +
                "\"unit\":{\"room_id\":\"R1\",\"index\":50,\"kw\":5.6,\"number\":1,\"of\":2}," +
                "\"odu\":{\"hp\":10,\"odu_index\":250,\"indoor_index\":280,\"ratio_pct\":112,\"units\":6}," +
                "\"riser\":{\"name\":\"R-A\",\"floor\":\"Tầng 3\",\"order\":2,\"floor_index\":100,\"cumulative_index\":300,\"pipe\":\"15.9/9.5\"}," +
                "\"draft\":{\"kind\":\"refrig\"},\"xdata\":{\"HVACAI_PIPE\":[\"WS\",\"3F\",40,[1.235,2,0],null]}}]}", normal);
            // outdoor units: a VRV module (system data after the first five values) and a local unit (a string there)
            BridgeTaggedItem module = new BridgeTaggedItem
            {
                Handle = "3C", Type = "INSERT", Layer = "L", Block = "ODU-18 HP",
                Apps = BridgeXData.SplitHvacApps(new[]
                {
                    X(1001, "HVACAI_ODU"), X(1070, (short)38), X(1071, 950), X(1071, 900), X(1040, 94.7), X(1070, (short)12),
                    X(1070, (short)18), X(1070, (short)2), X(1070, (short)2), X(1000, "3B")
                })
            };
            BridgeTaggedItem local = new BridgeTaggedItem
            {
                Handle = "3D", Type = "INSERT", Layer = "L", Block = "OU-NIV 5.0 kW",
                Apps = BridgeXData.SplitHvacApps(new[]
                {
                    X(1001, "HVACAI_ODU"), X(1070, (short)0), X(1071, 0), X(1071, 0), X(1040, 0.0), X(1070, (short)1), X(1000, "2F")
                })
            };
            foreach (string privacy in new[] { BridgePrivacy.Normal, BridgePrivacy.NumbersOnly })
            {
                string odus = BridgeReadJson.Tagged("odu", new[] { module, local }, 2, privacy);
                Check.Contains(privacy + ": module data", odus, "\"odu\":{\"hp\":38,\"odu_index\":950,\"indoor_index\":900," +
                    "\"ratio_pct\":94.7,\"units\":12,\"module_hp\":18,\"module\":2,\"modules\":2,\"system\":\"3B\"}");
                Check.Contains(privacy + ": local unit without module data", odus,
                    "\"odu\":{\"hp\":0,\"odu_index\":0,\"indoor_index\":0,\"ratio_pct\":0,\"units\":1}");
            }

            string numbers = BridgeReadJson.Tagged("units", new[] { room, unit }, 2, BridgePrivacy.NumbersOnly);
            Check.False("numbers_only: no room name", numbers.Contains("Phòng"));
            Check.False("numbers_only: no block name", numbers.Contains("FCU-CAS"));
            Check.False("numbers_only: no floor or riser name", numbers.Contains("Tầng") || numbers.Contains("R-A"));
            Check.Contains("numbers_only: xdata strings become null, handles stay", numbers, "\"HVACAI_PIPE\":[null,\"3F\",40,");
            Check.Contains("numbers_only: codes stay", numbers, "\"room\":{\"id\":\"R1\",\"kind\":\"room\",\"area_m2\":25.5}");
            Check.Contains("numbers_only: not truncated", numbers, "\"truncated\":false");
            Check.Equal("empty", "{\"kind\":\"rooms\",\"apps\":[\"HVACAI_ROOM\"],\"count\":0,\"total\":0,\"truncated\":false,\"items\":[]}",
                BridgeReadJson.Tagged("rooms", new BridgeTaggedItem[0], 0, BridgePrivacy.Normal));

            Check.True("region null", BridgeRegion.Contains(null, 5, 5));
            Check.True("region reversed corners", BridgeRegion.Contains(new[] { 10.0, 10.0, 0.0, 0.0 }, 5, 5));
            Check.True("region edge", BridgeRegion.Contains(new[] { 0.0, 0.0, 10.0, 10.0 }, 10, 0));
            Check.False("region outside", BridgeRegion.Contains(new[] { 0.0, 0.0, 10.0, 10.0 }, 10.001, 5));
            Check.True("number of a short", BridgeReadJson.NumberAt(new[] { X(1070, (short)3) }, 0) == 3);
            Check.True("number of text", BridgeReadJson.NumberAt(new[] { X(1000, "3") }, 0) == null);
            Check.True("text out of range", BridgeReadJson.TextAt(new[] { X(1000, "3") }, 1) == null);
        }

        // ---- helpers ----------------------------------------------------------------------------------------

        private static BridgeXValue X(int code, object value)
        {
            return new BridgeXValue(code, value);
        }

        private static string Request(string id, string tool, string args)
        {
            return "{\"v\":1,\"type\":\"request\",\"id\":\"" + id + "\",\"tool\":\"" + tool + "\",\"privacy\":\"normal\"" +
                (args == null ? "" : ",\"args\":" + args) + "}";
        }

        private static bool Throws<T>(Action action) where T : Exception
        {
            try
            {
                action();
                return false;
            }
            catch (T)
            {
                return true;
            }
        }
    }
}
