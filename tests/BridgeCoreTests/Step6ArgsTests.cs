using System;
using System.Linq;
using HvacAiCadAddin.Bridge;
using PipeCoreTests;

namespace BridgeCoreTests
{
    /// <summary>
    /// The AutoCAD-free parts of step 6 (docs/PHASE2_PLAN.md): the args of apply_rooms, apply_loads, propose_units and
    /// propose_routes (shape checks and the add-in hook, all refused with bad_args before the request is queued), their
    /// places in the tool table, the snapshot box of snapshot.json and the document_changed message naming the tool.
    /// </summary>
    internal static class Step6ArgsTests
    {
        public static void Run()
        {
            Check.Case("step 6 tools in the table", Table);
            Check.Case("apply_rooms args", ApplyRoomsArgs);
            Check.Case("apply_loads args", ApplyLoadsArgs);
            Check.Case("propose_units args", UnitsArgs);
            Check.Case("propose_routes args", RoutesArgs);
            Check.Case("propose_load_units args (phase D2)", LoadUnitsArgs);
            Check.Case("snapshot meta box and tool", SnapshotMeta);
        }

        private static string Answer(BridgeHub hub, string tool, string args)
        {
            MemorySink sink = new MemorySink();
            hub.HandleText(ProtocolTests.Request("r" + Guid.NewGuid().ToString("N").Substring(0, 8), tool, args), sink);
            Reply reply = Reply.Parse(sink.Last);
            return reply.Type == "error" ? reply.Code + ": " + reply.Message : reply.Type;
        }

        private static string Code(BridgeHub hub, string tool, string args)
        {
            return Answer(hub, tool, args).Split(':')[0];
        }

        private static void Table()
        {
            int unitCalls = 0;
            int routeCalls = 0;
            BridgeArgChecks checks = new BridgeArgChecks
            {
                Units = a => { unitCalls++; return a.MaxKw == 1.0 ? "max_kw must be at least 2.8 kW" : null; },
                Routes = a => { routeCalls++; return a.MinStub == 7 ? "deep route check said no" : null; }
            };
            BridgeToolSpec[] table = BridgeTools.CreateTable(false, checks);
            foreach (string name in new[] { BridgeToolNames.ApplyRooms, BridgeToolNames.ApplyLoads, BridgeToolNames.ProposeUnits, BridgeToolNames.ProposeRoutes })
                Check.True(name + " is a command tool", table.Single(t => t.Name == name).Kind == BridgeToolKind.Command);
            Check.False("apply_rooms works on its snapshot", table.Single(t => t.Name == BridgeToolNames.ApplyRooms).NeedsSelection);
            Check.False("apply_loads works on its snapshot", table.Single(t => t.Name == BridgeToolNames.ApplyLoads).NeedsSelection);
            Check.True("propose_units needs the pickfirst set", table.Single(t => t.Name == BridgeToolNames.ProposeUnits).NeedsSelection);
            Check.True("propose_routes needs the pickfirst set", table.Single(t => t.Name == BridgeToolNames.ProposeRoutes).NeedsSelection);
            Check.False("no propose_rooms / propose_loads in the add-in (the Python tools send apply_*)",
                table.Any(t => t.Name == "propose_rooms" || t.Name == "propose_loads"));
            Check.Equal("twelve tools without test tools (propose_load_units, phase D2)", 12, table.Length);
            Check.True("propose_load_units is a command tool that needs the pickfirst set",
                table.Single(t => t.Name == BridgeToolNames.ProposeLoadUnits).Kind == BridgeToolKind.Command
                && table.Single(t => t.Name == BridgeToolNames.ProposeLoadUnits).NeedsSelection);
            BridgeToolSpec[] withTest = BridgeTools.CreateTable(true);
            Check.Equal("test mode adds test_review and test_confirm", 14, withTest.Length);
            Check.True("test_review is a command tool that needs no selection",
                withTest.Single(t => t.Name == BridgeToolNames.TestReview).Kind == BridgeToolKind.Command
                && !withTest.Single(t => t.Name == BridgeToolNames.TestReview).NeedsSelection);
            Check.False("test_review is not in the production table", table.Any(t => t.Name == BridgeToolNames.TestReview));
            BridgeHub testHub = new BridgeHub(FakeTools.Hello, withTest);
            Check.Equal("test_review commit", "ack", Answer(testHub, "test_review", "{\"action\":\"commit\"}"));
            Check.Equal("test_review cancel", "ack", Answer(testHub, "test_review", "{\"action\":\"cancel\"}"));
            Check.Equal("test_review erase", "ack", Answer(testHub, "test_review", "{\"action\":\"erase\"}"));
            Check.Equal("test_review of the loads and units review (phase D2)", "ack",
                Answer(testHub, "test_review", "{\"action\":\"commit\",\"kind\":\"load_units\"}"));
            Check.Equal("test_review kind rooms", "ack", Answer(testHub, "test_review", "{\"action\":\"cancel\",\"kind\":\"rooms\"}"));
            Check.Equal("test_review unknown kind", "bad_args", Code(testHub, "test_review", "{\"action\":\"cancel\",\"kind\":\"routes\"}"));
            Check.Equal("test_review without action", "bad_args", Code(testHub, "test_review", null));
            Check.Equal("test_review unknown action", "bad_args", Code(testHub, "test_review", "{\"action\":\"save\"}"));
            Check.Equal("production hub has no test_review", "unknown_tool", Code(hubWithout(table), "test_review", "{\"action\":\"commit\"}"));

            BridgeHub hub = new BridgeHub(FakeTools.Hello, table);
            Check.Equal("units deep check refuses", "bad_args: max_kw must be at least 2.8 kW", Answer(hub, "propose_units", "{\"max_kw\":1.0}"));
            Check.Equal("units shape check first", "bad_args", Code(hub, "propose_units", "{\"max_kw\":0}"));
            Check.Equal("units deep check ran once", 1, unitCalls);
            Check.Equal("units ok", "ack", Answer(hub, "propose_units", null));
            Check.Equal("routes deep check refuses", "bad_args: deep route check said no", Answer(hub, "propose_routes", "{\"min_stub\":7}"));
            Check.Equal("routes shape check first", "bad_args", Code(hub, "propose_routes", "{\"target\":\"roof\"}"));
            Check.Equal("routes deep check ran for the shape-valid ones only", 1, routeCalls);
            Check.Equal("routes ok", "ack", Answer(hub, "propose_routes", "{\"target\":\"shaft\"}"));
            Check.Equal("the good requests were queued", 2, hub.Queue.WaitingCount);
        }

        private static BridgeHub hubWithout(BridgeToolSpec[] table)
        {
            return new BridgeHub(FakeTools.Hello, table);
        }

        private static void ApplyRoomsArgs()
        {
            BridgeHub hub = new BridgeHub(FakeTools.Hello, BridgeTools.CreateTable(false));
            Check.Contains("no snapshot", Answer(hub, "apply_rooms", null), "apply_rooms needs snapshot");
            Check.Equal("snapshot ..", "bad_args", Code(hub, "apply_rooms", "{\"snapshot\":\"..\"}"));
            Check.Equal("result with a folder", "bad_args", Code(hub, "apply_rooms", "{\"snapshot\":\"s1\",\"result\":\"a\\\\rooms.json\"}"));
            Check.Equal("result not json", "bad_args", Code(hub, "apply_rooms", "{\"snapshot\":\"s1\",\"result\":\"rooms.txt\"}"));
            Check.Equal("text height 0", "bad_args", Code(hub, "apply_rooms", "{\"snapshot\":\"s1\",\"text_height\":0}"));
            Check.Equal("text height not a number", "bad_args", Code(hub, "apply_rooms", "{\"snapshot\":\"s1\",\"text_height\":\"tall\"}"));
            Check.Equal("minimal", "ack", Answer(hub, "apply_rooms", "{\"snapshot\":\"s1\"}"));
            Check.Equal("full", "ack", Answer(hub, "apply_rooms", "{\"snapshot\":\"s-2\",\"result\":\"rooms.json\",\"text_height\":300}"));
            BridgeApplyRoomsArgs a = BridgeJson.FromJson<BridgeApplyRoomsArgs>("{\"snapshot\":\"s1\"}");
            Check.Equal("default result file", "rooms.json", a.ResultFile);
            Check.False("text height left out stays unset (the remembered value applies)", a.TextHeight.HasValue);

            // Phase C2: review. Left out or false = the Yes/No path of before; true = the review window.
            Check.False("review left out is the Yes/No path", a.Review.HasValue || a.ReviewRequested);
            Check.False("review false is the Yes/No path",
                BridgeJson.FromJson<BridgeApplyRoomsArgs>("{\"snapshot\":\"s1\",\"review\":false}").ReviewRequested);
            Check.True("review true asks for the review window",
                BridgeJson.FromJson<BridgeApplyRoomsArgs>("{\"snapshot\":\"s1\",\"review\":true}").ReviewRequested);
            Check.Equal("review true is accepted", "ack", Answer(hub, "apply_rooms", "{\"snapshot\":\"s1\",\"review\":true}"));
            Check.Equal("review false is accepted", "ack", Answer(hub, "apply_rooms", "{\"snapshot\":\"s1\",\"review\":false,\"text_height\":250}"));
            Check.Equal("review as text", "bad_args", Code(hub, "apply_rooms", "{\"snapshot\":\"s1\",\"review\":\"yes\"}"));
            Check.Equal("review as a list", "bad_args", Code(hub, "apply_rooms", "{\"snapshot\":\"s1\",\"review\":[true]}"));
            Check.Equal("the other step 6 tools take no review (it is ignored)", "ack",
                Answer(hub, "apply_loads", "{\"snapshot\":\"s1\",\"review\":true}"));
        }

        private static void ApplyLoadsArgs()
        {
            BridgeHub hub = new BridgeHub(FakeTools.Hello, BridgeTools.CreateTable(false));
            Check.Contains("no snapshot", Answer(hub, "apply_loads", "{}"), "apply_loads needs snapshot");
            Check.Equal("snapshot with a slash", "bad_args", Code(hub, "apply_loads", "{\"snapshot\":\"a/b\"}"));
            Check.Equal("result not json", "bad_args", Code(hub, "apply_loads", "{\"snapshot\":\"s1\",\"result\":\"loads.csv\"}"));
            Check.Equal("minimal", "ack", Answer(hub, "apply_loads", "{\"snapshot\":\"s1\"}"));
            Check.Equal("default result file", "loads.json", BridgeJson.FromJson<BridgeApplyLoadsArgs>("{\"snapshot\":\"s1\"}").ResultFile);
            BridgeLoadsHandles handles = BridgeJson.FromJson<BridgeLoadsHandles>(
                "{\"version\":1,\"status\":\"ok\",\"rooms\":[{\"id\":\"R1\"}],\"handles\":[\"2A3\"],\"total_kw\":1.5}");
            Check.Equal("handles read beside the heat_load fields", "2A3", handles.Handles.Single());
            Check.True("no handles: null", BridgeJson.FromJson<BridgeLoadsHandles>("{\"rooms\":[]}").Handles == null);
        }

        private static void UnitsArgs()
        {
            BridgeHub hub = new BridgeHub(FakeTools.Hello, BridgeTools.CreateTable(false));
            Check.Equal("no args", "ack", Answer(hub, "propose_units", null));
            Check.Equal("max_kw 0", "bad_args", Code(hub, "propose_units", "{\"max_kw\":0}"));
            Check.Equal("max_kw 101", "bad_args", Code(hub, "propose_units", "{\"max_kw\":101}"));
            Check.Equal("max_units 0", "bad_args", Code(hub, "propose_units", "{\"max_units\":0}"));
            Check.Equal("max_units 51", "bad_args", Code(hub, "propose_units", "{\"max_units\":51}"));
            Check.Equal("max_units 2.5", "bad_args", Code(hub, "propose_units", "{\"max_units\":2.5}"));
            Check.Equal("clearance -1", "bad_args", Code(hub, "propose_units", "{\"clearance\":-1}"));
            Check.Equal("clearance 5001", "bad_args", Code(hub, "propose_units", "{\"clearance\":5001}"));
            Check.Equal("tolerance 51 %", "bad_args", Code(hub, "propose_units", "{\"tolerance_pct\":51}"));
            Check.Equal("full", "ack", Answer(hub, "propose_units", "{\"max_kw\":14,\"max_units\":4,\"clearance\":500,\"tolerance_pct\":5}"));
            BridgeUnitsArgs a = BridgeJson.FromJson<BridgeUnitsArgs>("{\"max_kw\":14}");
            Check.True("fields left out stay unset", !a.MaxUnits.HasValue && !a.Clearance.HasValue && !a.TolerancePct.HasValue);
        }

        private static void LoadUnitsArgs()
        {
            int deepCalls = 0;
            BridgeArgChecks checks = new BridgeArgChecks
            {
                Units = a => { deepCalls++; return a.MaxKw == 1.0 ? "max_kw must be at least 2.8 kW" : null; }
            };
            BridgeHub hub = new BridgeHub(FakeTools.Hello, BridgeTools.CreateTable(false, checks));
            Check.Equal("no args: every setting is the remembered one", "ack", Answer(hub, "propose_load_units", null));
            Check.Equal("empty args", "ack", Answer(hub, "propose_load_units", "{}"));
            Check.Equal("safety 0.4", "bad_args", Code(hub, "propose_load_units", "{\"safety_factor\":0.4}"));
            Check.Equal("safety 3.1", "bad_args", Code(hub, "propose_load_units", "{\"safety_factor\":3.1}"));
            Check.Contains("safety message", Answer(hub, "propose_load_units", "{\"safety_factor\":9}"), "safety_factor must be between 0.5 and 3");
            Check.Equal("safety 0.5 and 3 are fine", "ack", Answer(hub, "propose_load_units", "{\"safety_factor\":0.5}"));
            Check.Equal("safety 3", "ack", Answer(hub, "propose_load_units", "{\"safety_factor\":3}"));
            Check.Equal("max_kw 0 (the propose_units shape check)", "bad_args", Code(hub, "propose_load_units", "{\"max_kw\":0}"));
            Check.Equal("max_units 51", "bad_args", Code(hub, "propose_load_units", "{\"max_units\":51}"));
            Check.Equal("clearance -1", "bad_args", Code(hub, "propose_load_units", "{\"clearance\":-1}"));
            Check.Equal("tolerance 51", "bad_args", Code(hub, "propose_load_units", "{\"tolerance_pct\":51}"));
            int before = deepCalls;
            Check.Equal("the add-in's deep unit check refuses", "bad_args: max_kw must be at least 2.8 kW",
                Answer(hub, "propose_load_units", "{\"max_kw\":1.0}"));
            Check.Equal("the deep check ran once more", before + 1, deepCalls);
            Check.Equal("full", "ack", Answer(hub, "propose_load_units",
                "{\"safety_factor\":1.2,\"max_kw\":14,\"max_units\":4,\"clearance\":500,\"tolerance_pct\":5}"));
            Check.Equal("an unknown field is ignored as everywhere", "ack", Answer(hub, "propose_load_units", "{\"review\":true}"));
            BridgeLoadUnitsArgs left = BridgeJson.FromJson<BridgeLoadUnitsArgs>("{\"max_kw\":14}");
            Check.True("fields left out stay unset", !left.SafetyFactor.HasValue && !left.MaxUnits.HasValue && !left.Clearance.HasValue && !left.TolerancePct.HasValue);
            BridgeUnitsArgs u = BridgeJson.FromJson<BridgeLoadUnitsArgs>("{\"max_kw\":14,\"clearance\":500,\"safety_factor\":2}").ToUnitsArgs();
            Check.True("ToUnitsArgs carries the unit fields", u.MaxKw == 14 && u.Clearance == 500 && !u.MaxUnits.HasValue);
        }

        private static void RoutesArgs()
        {
            BridgeHub hub = new BridgeHub(FakeTools.Hello, BridgeTools.CreateTable(false));
            Check.Equal("no args (pick)", "ack", Answer(hub, "propose_routes", null));
            Check.Equal("kinds empty", "bad_args", Code(hub, "propose_routes", "{\"kinds\":[]}"));
            Check.Equal("unknown kind", "bad_args", Code(hub, "propose_routes", "{\"kinds\":[\"water\"]}"));
            Check.Equal("kind twice", "bad_args", Code(hub, "propose_routes", "{\"kinds\":[\"drain\",\"drain\"]}"));
            Check.Equal("unknown target", "bad_args", Code(hub, "propose_routes", "{\"target\":\"roof\"}"));
            Check.Contains("point without coordinates", Answer(hub, "propose_routes", "{\"target\":\"point\"}"), "point = [x, y]");
            Check.Equal("point with one number", "bad_args", Code(hub, "propose_routes", "{\"target\":\"point\",\"point\":[1]}"));
            Check.Equal("coordinates without point", "bad_args", Code(hub, "propose_routes", "{\"target\":\"shaft\",\"point\":[1,2]}"));
            Check.Equal("coordinates alone", "bad_args", Code(hub, "propose_routes", "{\"point\":[1,2]}"));
            Check.Equal("bad drain target", "bad_args", Code(hub, "propose_routes", "{\"drain_target\":\"x\"}"));
            Check.Equal("power point without power_target", "bad_args", Code(hub, "propose_routes", "{\"power_point\":[1,2]}"));
            Check.Equal("unknown mode", "bad_args", Code(hub, "propose_routes", "{\"mode\":\"fastest\"}"));
            Check.Equal("unknown port mode", "bad_args", Code(hub, "propose_routes", "{\"port_mode\":\"centre\"}"));
            Check.Equal("negative stub", "bad_args", Code(hub, "propose_routes", "{\"min_stub\":-1}"));
            Check.Equal("full", "ack", Answer(hub, "propose_routes",
                "{\"kinds\":[\"refrig\",\"drain\",\"power\"],\"target\":\"point\",\"point\":[1000.5,-20],\"drain_target\":\"shaft\"," +
                "\"power_target\":\"pick\",\"mode\":\"trunk\",\"port_mode\":\"insertion\",\"min_stub\":1200}"));
            BridgeRoutesArgs a = BridgeJson.FromJson<BridgeRoutesArgs>("{\"target\":\"point\",\"point\":[1,2]}");
            Check.True("kinds left out stay unset (the dialog's remembered ticks apply)", a.Kinds == null && a.Mode == null && !a.MinStub.HasValue);
            Check.Near("point x", 1, a.Point[0]);
        }

        private static void SnapshotMeta()
        {
            BridgeSnapshotMeta meta = new BridgeSnapshotMeta { Drawing = "A.dwg", Pid = 7, Box = new[] { 1.0, 2.0, 3.0, 4.0 } };
            BridgeSnapshotMeta back = BridgeJson.FromJson<BridgeSnapshotMeta>(BridgeJson.ToJson(meta));
            Check.True("box round trip", back.Box != null && back.Box.Length == 4 && back.Box[3] == 4.0);
            Check.True("no box: left out", !BridgeJson.ToJson(new BridgeSnapshotMeta { Pid = 1 }).Contains("box"));
            Check.Contains("default tool in the message", meta.Mismatch(8, "A.dwg") ?? "", "Call propose_norm again");
            Check.Contains("tool named in the message", meta.Mismatch(8, "A.dwg", "propose_rooms") ?? "", "Call propose_rooms again");
        }
    }
}
