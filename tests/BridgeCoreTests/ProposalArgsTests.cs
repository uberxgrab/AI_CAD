using System;
using System.IO;
using System.Linq;
using HvacAiCadAddin.Bridge;
using PipeCoreTests;

namespace BridgeCoreTests
{
    /// <summary>
    /// The AutoCAD-free parts of step 4: the args of apply_norm, propose_ductline and export_boq (shape checks, the
    /// add-in's extra checks hook, all refused with bad_args before the request is queued), the suggested workbook
    /// name, the snapshot folder ids, the snapshot meta check and the test-mode bridge home.
    /// </summary>
    internal static class ProposalArgsTests
    {
        public static void Run(string scratch)
        {
            Check.Case("proposal tools in the table", Table);
            Check.Case("apply_norm args", ApplyNormArgs);
            Check.Case("propose_ductline args", DuctLineArgs);
            Check.Case("export_boq args", BoqArgs);
            Check.Case("workbook file name", WorkbookName);
            Check.Case("snapshot folder ids", SnapshotIds);
            Check.Case("snapshot meta", SnapshotMeta);
            Check.Case("test-mode bridge home", () => TestHome(Path.Combine(scratch, "testwork")));
        }

        private static string Request(string id, string tool, string args)
        {
            return ProtocolTests.Request(id, tool, args);
        }

        private static string Answer(BridgeHub hub, string line)
        {
            MemorySink sink = new MemorySink();
            hub.HandleText(line, sink);
            Reply reply = Reply.Parse(sink.Last);
            return reply.Type == "error" ? reply.Code + ": " + reply.Message : reply.Type;
        }

        private static void Table()
        {
            int ductCalls = 0;
            int boqCalls = 0;
            BridgeArgChecks checks = new BridgeArgChecks
            {
                DuctLine = a => { ductCalls++; return a.DefaultSize == "77x" ? "default_size must look like 600x300 or D250." : null; },
                Boq = a => { boqCalls++; return a.FileName == "deep.xml" ? "deep check said no" : null; }
            };
            BridgeToolSpec[] table = BridgeTools.CreateTable(false, checks);
            BridgeHub hub = new BridgeHub(FakeTools.Hello, table);
            Check.True("apply_norm is a command tool", table.Single(t => t.Name == BridgeToolNames.ApplyNorm).Kind == BridgeToolKind.Command);
            Check.False("apply_norm works on its snapshot (no pickfirst needed)", table.Single(t => t.Name == BridgeToolNames.ApplyNorm).NeedsSelection);
            Check.True("propose_ductline needs the pickfirst set", table.Single(t => t.Name == BridgeToolNames.ProposeDuctLine).NeedsSelection);
            Check.True("export_boq needs the pickfirst set", table.Single(t => t.Name == BridgeToolNames.ExportBoq).NeedsSelection);
            Check.False("no propose_norm in the add-in (the Python tool sends apply_norm)", table.Any(t => t.Name == "propose_norm"));

            Check.Equal("duct deep check refuses", "bad_args: default_size must look like 600x300 or D250.",
                Answer(hub, Request("d1", "propose_ductline", "{\"default_size\":\"77x\"}")));
            Check.Equal("deep check ran once", 1, ductCalls);
            Check.Equal("shape check first: weld 0", "bad_args", Answer(hub, Request("d2", "propose_ductline", "{\"weld_tolerance\":0}")).Split(':')[0]);
            Check.Equal("deep check skipped after a shape error", 1, ductCalls);
            Check.Equal("duct ok", "ack", Answer(hub, Request("d3", "propose_ductline", "{\"default_size\":\"600x300\"}")));
            Check.Equal("boq deep check refuses", "bad_args: deep check said no", Answer(hub, Request("b1", "export_boq", "{\"file_name\":\"deep.xml\"}")));
            Check.Equal("boq ok without args", "ack", Answer(hub, Request("b2", "export_boq", null)));
            Check.Equal("boq deep check ran for both", 2, boqCalls);
            Check.Equal("only the good requests were queued", 2, hub.Queue.WaitingCount);

            BridgeToolSpec[] plain = BridgeTools.CreateTable(false);
            Check.Equal("without the hook the shape checks still run", "bad_args",
                Answer(new BridgeHub(FakeTools.Hello, plain), Request("p1", "export_boq", "{\"contingency_factor\":0}")).Split(':')[0]);
        }

        private static void ApplyNormArgs()
        {
            BridgeHub hub = new BridgeHub(FakeTools.Hello, BridgeTools.CreateTable(false));
            Func<string, string, string> code = (id, args) => Answer(hub, Request(id, "apply_norm", args)).Split(':')[0];
            Check.Equal("no snapshot", "bad_args", code("n1", null));
            Check.Contains("no snapshot message", Answer(hub, Request("n2", "apply_norm", "{}")), "cad_selection(snapshot=true)");
            Check.Equal("snapshot ..", "bad_args", code("n3", "{\"snapshot\":\"..\"}"));
            Check.Equal("snapshot with ..", "bad_args", code("n4", "{\"snapshot\":\"a..b\"}"));
            Check.Equal("snapshot with a slash", "bad_args", code("n5", "{\"snapshot\":\"a/b\"}"));
            Check.Equal("result with a folder", "bad_args", code("n6", "{\"snapshot\":\"s1\",\"result\":\"..\\\\x.json\"}"));
            Check.Equal("result not json", "bad_args", code("n7", "{\"snapshot\":\"s1\",\"result\":\"norm.txt\"}"));
            Check.Equal("confidence is case-sensitive", "bad_args", code("n8", "{\"snapshot\":\"s1\",\"min_confidence\":\"LOW\"}"));
            Check.Equal("flag as text", "bad_args", code("n9", "{\"snapshot\":\"s1\",\"fix_overrides\":\"no\"}"));
            Check.Equal("minimal", "ack", code("n10", "{\"snapshot\":\"s1\"}"));
            Check.Equal("full", "ack", code("n11", "{\"snapshot\":\"s-1.x_2\",\"result\":\"norm.json\",\"map_name\":\"M1 thoát nước\"," +
                "\"min_confidence\":\"medium\",\"fix_overrides\":false,\"erase_duplicates\":true,\"move_to_standard\":false}"));

            BridgeWork minimal = hub.TakeNext();
            hub.Succeed(minimal, "{}");
            BridgeApplyNormArgs a = minimal.ArgsAs<BridgeApplyNormArgs>();
            Check.Equal("default result file", "norm.json", a.ResultFile);
            Check.True("flags left out stay unset (the remembered values apply)",
                !a.FixOverrides.HasValue && !a.EraseDuplicates.HasValue && !a.MoveToStandard.HasValue && a.MinConfidence == null);
            BridgeWork full = hub.TakeNext();
            BridgeApplyNormArgs b = full.ArgsAs<BridgeApplyNormArgs>();
            Check.True("false is kept as false", b.FixOverrides == false && b.MoveToStandard == false && b.EraseDuplicates == true);
            Check.Equal("map name kept", "M1 thoát nước", b.MapName);
            Check.Equal("confidence kept", "medium", b.MinConfidence);
            hub.Succeed(full, "{}");
        }

        private static void DuctLineArgs()
        {
            BridgeHub hub = new BridgeHub(FakeTools.Hello, BridgeTools.CreateTable(false));
            Func<string, string, string> code = (id, args) => Answer(hub, Request(id, "propose_ductline", args)).Split(':')[0];
            Check.Equal("no args", "ack", code("l1", null));
            Check.Equal("blank size", "bad_args", code("l2", "{\"default_size\":\"  \"}"));
            Check.Equal("blank layer", "bad_args", code("l3", "{\"default_layer\":\"\"}"));
            Check.Equal("weld 0.5", "bad_args", code("l4", "{\"weld_tolerance\":0.5}"));
            Check.Equal("weld 1001", "bad_args", code("l5", "{\"weld_tolerance\":1001}"));
            Check.Equal("weld 1000", "ack", code("l6", "{\"weld_tolerance\":1000}"));
            Check.Equal("erase as text", "bad_args", code("l7", "{\"erase_lines\":\"yes\"}"));
            Check.Equal("all fields", "ack", code("l8", "{\"default_size\":\"D250\",\"default_layer\":\"EIA_1 EXHAUST AIR\",\"weld_tolerance\":50,\"erase_lines\":true}"));
            BridgeWork work;
            BridgeDuctLineArgs last = null;
            while ((work = hub.TakeNext()) != null)
            {
                last = work.ArgsAs<BridgeDuctLineArgs>();
                hub.Succeed(work, "{}");
            }

            Check.True("fields kept", last != null && last.DefaultSize == "D250" && last.WeldTolerance == 50 && last.EraseLines == true
                && last.DefaultLayer == "EIA_1 EXHAUST AIR");
        }

        private static void BoqArgs()
        {
            BridgeHub hub = new BridgeHub(FakeTools.Hello, BridgeTools.CreateTable(false));
            Func<string, string, string> code = (id, args) => Answer(hub, Request(id, "export_boq", args)).Split(':')[0];
            Check.Equal("factor 0", "bad_args", code("q1", "{\"contingency_factor\":0}"));
            Check.Equal("factor negative", "bad_args", code("q2", "{\"contingency_factor\":-1.05}"));
            Check.Equal("factor 101", "bad_args", code("q3", "{\"contingency_factor\":101}"));
            Check.Equal("factor 1.05", "ack", code("q4", "{\"contingency_factor\":1.05}"));
            Check.Equal("band without thickness", "bad_args", code("q5", "{\"gauge_bands\":[{\"from\":0,\"to\":450}]}"));
            Check.Equal("band null", "bad_args", code("q6", "{\"gauge_bands\":[null]}"));
            Check.Equal("bands", "ack", code("q7", "{\"gauge_bands\":[{\"from\":0,\"to\":450,\"thickness\":0.58},{\"from\":451,\"thickness\":0.75}]}"));
            Check.Equal("shaft without height", "bad_args", code("q8", "{\"shaft_pipes\":[{\"kind\":\"steel\",\"size\":\"DN100\"}]}"));
            Check.Equal("shaft count 0", "bad_args", code("q9", "{\"shaft_pipes\":[{\"kind\":\"steel\",\"size\":\"DN100\",\"height_m\":30,\"count\":0}]}"));
            Check.Equal("shaft height 0", "bad_args", code("q10", "{\"shaft_pipes\":[{\"kind\":\"steel\",\"size\":\"DN100\",\"height_m\":0}]}"));
            Check.Equal("shaft", "ack", code("q11", "{\"shaft_pipes\":[{\"kind\":\"steel\",\"size\":\"DN100\",\"height_m\":30}]}"));
            Check.Equal("no shafts", "ack", code("q12", "{\"shaft_pipes\":[]}"));
            Check.Equal("file name with a folder", "bad_args", code("q13", "{\"file_name\":\"C:\\\\x\\\\a.xml\"}"));
            Check.Equal("file name with a slash", "bad_args", code("q14", "{\"file_name\":\"a/b.xml\"}"));
            Check.Equal("file name ..", "bad_args", code("q15", "{\"file_name\":\"..\"}"));
            Check.Equal("file name", "ack", code("q16", "{\"file_name\":\"BOQ tầng 3\"}"));

            BridgeWork work;
            int taken = 0;
            while ((work = hub.TakeNext()) != null)
            {
                taken++;
                BridgeBoqArgs args = work.ArgsAs<BridgeBoqArgs>();
                if (work.Id == "q7")
                    Check.True("bands kept (to left out on the last)", args.GaugeBands.Length == 2 && !args.GaugeBands[1].To.HasValue
                        && args.GaugeBands[0].Thickness == 0.58);
                if (work.Id == "q12")
                    Check.True("[] is no shafts, not left out", args.ShaftPipes != null && args.ShaftPipes.Length == 0);
                if (work.Id == "q4")
                    Check.True("left-out lists stay null", args.GaugeBands == null && args.ShaftPipes == null && args.FileName == null);
                hub.Succeed(work, "{}");
            }

            Check.Equal("accepted requests", 5, taken);
        }

        private static void WorkbookName()
        {
            Check.Equal("default", "HVAC_Quantity_Takeoff.xml", BridgeProposalArgs.WorkbookFileName(null));
            Check.Equal(".xml added", "BOQ tầng 3.xml", BridgeProposalArgs.WorkbookFileName(" BOQ tầng 3 "));
            Check.Equal("other extension", "BOQ.xlsx.xml", BridgeProposalArgs.WorkbookFileName("BOQ.xlsx"));
            Check.Equal("extension case kept", "boq.XML", BridgeProposalArgs.WorkbookFileName("boq.XML"));
            Check.True("blank", BridgeProposalArgs.WorkbookFileName("  ") == null);
            Check.True("hidden name", BridgeProposalArgs.WorkbookFileName(".xml") == null);
            Check.True("invalid characters", BridgeProposalArgs.WorkbookFileName("a?b") == null && BridgeProposalArgs.WorkbookFileName("a:b") == null);
            Check.True("too long", BridgeProposalArgs.WorkbookFileName(new string('a', 121)) == null);
            // plan P4: review_read / review_edit on a window the user opened by hand (review_id omitted or "open", optional kind) [written, not run]
            Check.True("review target: id only", BridgeProposalArgs.CheckReviewTarget("review_read", "abc-1", null) == null);
            Check.True("review target: hand-opened, kind", BridgeProposalArgs.CheckReviewTarget("review_read", null, "rooms") == null);
            Check.True("review target: alias open + load_units", BridgeProposalArgs.CheckReviewTarget("review_edit", "open", "load_units") == null);
            Check.True("review target: nothing at all (one window open)", BridgeProposalArgs.CheckReviewTarget("review_read", null, null) == null);
            Check.True("review target: bad kind", BridgeProposalArgs.CheckReviewTarget("review_read", null, "floor") != null);
            Check.True("review target: bad id", BridgeProposalArgs.CheckReviewTarget("review_read", "a b", null) != null);
            Check.True("alias: null, empty, Open", BridgeProposalArgs.IsOpenAlias(null) && BridgeProposalArgs.IsOpenAlias("") && BridgeProposalArgs.IsOpenAlias("Open"));
            Check.False("alias: a real id", BridgeProposalArgs.IsOpenAlias("r1"));
            Check.True("plain json name", BridgeProposalArgs.IsPlainFileName("norm.json", ".json"));
            Check.False("json name with ..", BridgeProposalArgs.IsPlainFileName("a..json", ".json"));
            Check.False("json name with a space", BridgeProposalArgs.IsPlainFileName("a b.json", ".json"));
        }

        private static void SnapshotIds()
        {
            Check.True("id", BridgePaths.IsFolderId("p-sel.1_a"));
            Check.False("dot", BridgePaths.IsFolderId("."));
            Check.False("dot dot", BridgePaths.IsFolderId(".."));
            Check.False("dots inside", BridgePaths.IsFolderId("a..b"));
            Check.False("empty", BridgePaths.IsFolderId(""));
            Check.Equal("folder", Path.Combine(BridgePaths.WorkDirectory, "s-1"), BridgePaths.SnapshotFolder("s-1"));
            bool threw = false;
            try
            {
                BridgePaths.SnapshotFolder("..");
            }
            catch (ArgumentException)
            {
                threw = true;
            }

            Check.True("a dot id never becomes a folder", threw);
        }

        private static void SnapshotMeta()
        {
            BridgeSnapshotMeta meta = new BridgeSnapshotMeta { Drawing = "M-1-07.dwg", Pid = 4242, Created = "2026-11-29T10:00:00Z", Objects = 12 };
            BridgeSnapshotMeta back = BridgeJson.FromJson<BridgeSnapshotMeta>(BridgeJson.ToJson(meta));
            Check.True("round trip", back.Drawing == "M-1-07.dwg" && back.Pid == 4242 && back.Objects == 12 && back.Version == 1);
            Check.True("same session and drawing (case)", meta.Mismatch(4242, "m-1-07.DWG") == null);
            Check.Contains("other session", meta.Mismatch(1, "M-1-07.dwg") ?? "", "another CAD session");
            Check.Contains("other drawing", meta.Mismatch(4242, "M-4-12.dwg") ?? "", "taken from M-1-07.dwg, but the active drawing is M-4-12.dwg");
            Check.Contains("unnamed", new BridgeSnapshotMeta { Pid = 1 }.Mismatch(1, "a.dwg") ?? "", "(unnamed)");
        }

        private static void TestHome(string testWork)
        {
            string home = Environment.GetEnvironmentVariable(BridgePaths.HomeVariable);
            string test = Environment.GetEnvironmentVariable("HVACAI_TEST");
            string work = Environment.GetEnvironmentVariable("HVACAI_TEST_WORK");
            try
            {
                Environment.SetEnvironmentVariable(BridgePaths.HomeVariable, null);
                Environment.SetEnvironmentVariable("HVACAI_TEST", "1");
                Environment.SetEnvironmentVariable("HVACAI_TEST_WORK", testWork);
                Check.Equal("test mode: home in the test work folder", Path.Combine(Path.GetFullPath(testWork), "bridge-home"), BridgePaths.Home);
                Environment.SetEnvironmentVariable(BridgePaths.HomeVariable, testWork + "-explicit");
                Check.Equal("HVACAI_BRIDGE_HOME still wins", Path.GetFullPath(testWork + "-explicit"), BridgePaths.Home);
                Environment.SetEnvironmentVariable(BridgePaths.HomeVariable, null);
                Environment.SetEnvironmentVariable("HVACAI_TEST", "0");
                string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HvacAiCad");
                Check.Equal("not in test mode: the user's folder", local, BridgePaths.Home);
                Environment.SetEnvironmentVariable("HVACAI_TEST", "1");
                Environment.SetEnvironmentVariable("HVACAI_TEST_WORK", null);
                Check.Equal("test mode without a work folder: the user's folder", local, BridgePaths.Home);
            }
            finally
            {
                Environment.SetEnvironmentVariable(BridgePaths.HomeVariable, home);
                Environment.SetEnvironmentVariable("HVACAI_TEST", test);
                Environment.SetEnvironmentVariable("HVACAI_TEST_WORK", work);
            }
        }
    }
}
