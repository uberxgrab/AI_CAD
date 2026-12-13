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
            Check.Case("sizing proposals (phase E)", SizingArgs);
            Check.Case("move_unit args (U5)", MoveUnitArgs);
            Check.Case("propose_risers args (R4)", RisersArgs);
            Check.Case("per-room loads and units, review_read / review_edit args (plan P1)", ReviewArgs);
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

        // Phase E: propose_ductline size_mode / preset / fill_cmh / terminals and propose_water_sizes (shape checks; the sizes are the user's).
        private static void SizingArgs()
        {
            BridgeHub hub = new BridgeHub(FakeTools.Hello, BridgeTools.CreateTable(false));
            Func<string, string> duct = args => Code(hub, "propose_ductline", args);
            Check.Equal("size_mode tags", "ack", duct("{\"size_mode\":\"tags\"}"));
            Check.Equal("size_mode fixed with a size", "ack", duct("{\"size_mode\":\"fixed\",\"default_size\":\"400x300\"}"));
            Check.Equal("size_mode unknown", "bad_args", duct("{\"size_mode\":\"auto\"}"));
            Check.Equal("size_mode case matters", "bad_args", duct("{\"size_mode\":\"Calculate\"}"));
            Check.Equal("calculate", "ack", duct("{\"size_mode\":\"calculate\"}"));
            Check.Equal("calculate with every input", "ack", duct(
                "{\"size_mode\":\"calculate\",\"preset\":\"return\",\"fill_cmh\":800,\"terminals\":[{\"point\":[3000,-3000],\"cmh\":1800},{\"point\":[6000,4000],\"cmh\":0}]}"));
            Check.Equal("preset without calculate", "bad_args", duct("{\"preset\":\"supply\"}"));
            Check.Equal("fill_cmh without calculate", "bad_args", duct("{\"size_mode\":\"fixed\",\"fill_cmh\":500}"));
            Check.Equal("terminals without calculate", "bad_args", duct("{\"terminals\":[]}"));
            Check.Equal("preset unknown", "bad_args", duct("{\"size_mode\":\"calculate\",\"preset\":\"gas\"}"));
            Check.Equal("fill_cmh negative", "bad_args", duct("{\"size_mode\":\"calculate\",\"fill_cmh\":-1}"));
            Check.Equal("fill_cmh too large", "bad_args", duct("{\"size_mode\":\"calculate\",\"fill_cmh\":100000000}"));
            Check.Equal("terminal without a point", "bad_args", duct("{\"size_mode\":\"calculate\",\"terminals\":[{\"cmh\":5}]}"));
            Check.Equal("terminal with one coordinate", "bad_args", duct("{\"size_mode\":\"calculate\",\"terminals\":[{\"point\":[1],\"cmh\":5}]}"));
            Check.Equal("terminal without cmh", "bad_args", duct("{\"size_mode\":\"calculate\",\"terminals\":[{\"point\":[1,2]}]}"));
            Check.Equal("terminal with negative cmh", "bad_args", duct("{\"size_mode\":\"calculate\",\"terminals\":[{\"point\":[1,2],\"cmh\":-5}]}"));
            Check.Equal("terminal with kw for a duct", "bad_args", duct("{\"size_mode\":\"calculate\",\"terminals\":[{\"point\":[1,2],\"cmh\":5,\"kw\":2}]}"));
            Check.Equal("flex args", "ack", duct("{\"flex_to_terminals\":true,\"flex_mm\":1234,\"flex_diameter\":200}"));
            Check.Equal("flex_mm 300 and 3000", "ack", duct("{\"flex_mm\":300}") == "ack" && duct("{\"flex_mm\":3000}") == "ack" ? "ack" : "no");
            Check.Equal("flex_mm 299", "bad_args", duct("{\"flex_mm\":299}"));
            Check.Equal("flex_mm 3001", "bad_args", duct("{\"flex_mm\":3001}"));
            Check.Equal("flex_diameter 49", "bad_args", duct("{\"flex_diameter\":49}"));
            Check.Equal("flex_diameter 1251", "bad_args", duct("{\"flex_diameter\":1251}"));
            Check.Equal("flex_to_terminals not a bool", "bad_args", duct("{\"flex_to_terminals\":\"yes\"}"));
            Check.Equal("labels size", "ack", duct("{\"labels\":\"size\",\"continue_existing\":false}"));
            Check.Equal("labels size_flow with calculate", "ack", duct("{\"size_mode\":\"calculate\",\"labels\":\"size_flow\"}"));
            Check.Equal("labels size_flow without calculate", "bad_args", duct("{\"labels\":\"size_flow\"}"));
            Check.Equal("labels unknown", "bad_args", duct("{\"labels\":\"flow\"}"));
            Check.Equal("continue_existing not a bool", "bad_args", duct("{\"continue_existing\":\"no\"}"));
            BridgeWork work;
            BridgeDuctLineArgs last = null;
            BridgeDuctLineArgs flex = null;
            while ((work = hub.TakeNext()) != null)
            {
                BridgeDuctLineArgs got = work.ArgsAs<BridgeDuctLineArgs>();
                if (got.FlexMm == 1234)
                    flex = got;
                if (got.Terminals != null && got.Terminals.Length == 2)
                    last = got;
                hub.Succeed(work, "{}");
            }

            Check.True("duct inputs kept", last != null && last.SizeMode == "calculate" && last.Preset == "return" && last.FillCmh == 800
                && last.Terminals[0].Point[1] == -3000 && last.Terminals[0].Cmh == 1800 && last.Terminals[1].Cmh == 0);

            Check.True("flex args kept", flex != null && flex.FlexToTerminals == true && flex.FlexDiameter == 200);
            Check.True("flex args absent by default", last != null && !last.FlexToTerminals.HasValue && !last.FlexMm.HasValue && !last.FlexDiameter.HasValue);

            Func<string, string> water = args => Code(hub, "propose_water_sizes", args);
            Check.Equal("water, no args (pick, remembered settings)", "ack", water(null));
            Check.Equal("water, pipe_type lower case", "ack", water("{\"pipe_type\":\"chwr\"}"));
            Check.Equal("water, pipe_type unknown", "bad_args", water("{\"pipe_type\":\"steam\"}"));
            Check.Equal("water, plant_end pick", "ack", water("{\"plant_end\":\"pick\"}"));
            Check.Equal("water, plant_end point", "ack", water("{\"plant_end\":\"point\",\"plant_point\":[100,250.5]}"));
            Check.Equal("water, plant_end point needs the point", "bad_args", water("{\"plant_end\":\"point\"}"));
            Check.Equal("water, plant_end point with one coordinate", "bad_args", water("{\"plant_end\":\"point\",\"plant_point\":[1]}"));
            Check.Equal("water, plant_point without point", "bad_args", water("{\"plant_point\":[1,2]}"));
            Check.Equal("water, plant_point with pick", "bad_args", water("{\"plant_end\":\"pick\",\"plant_point\":[1,2]}"));
            Check.Equal("water, plant_end unknown", "bad_args", water("{\"plant_end\":\"shaft\"}"));
            Check.Equal("water, delta_t 0.5", "bad_args", water("{\"delta_t\":0.5}"));
            Check.Equal("water, delta_t 21", "bad_args", water("{\"delta_t\":21}"));
            Check.Equal("water, delta_t 7", "ack", water("{\"delta_t\":7}"));
            Check.Equal("water, cop 0.5", "bad_args", water("{\"cop\":0.5}"));
            Check.Equal("water, cop 16", "bad_args", water("{\"cop\":16}"));
            Check.Equal("water, diversity 0", "bad_args", water("{\"diversity\":0}"));
            Check.Equal("water, diversity 1.1", "bad_args", water("{\"diversity\":1.1}"));
            Check.Equal("water, diversity 1", "ack", water("{\"diversity\":1}"));
            Check.Equal("water, fill_kw negative", "bad_args", water("{\"fill_kw\":-2}"));
            Check.Equal("water, min_dn 14", "bad_args", water("{\"min_dn\":14}"));
            Check.Equal("water, min_dn 601", "bad_args", water("{\"min_dn\":601}"));
            Check.Equal("water, min_dn 600", "ack", water("{\"min_dn\":600}"));
            Check.Equal("water, terminals", "ack", water("{\"terminals\":[{\"point\":[4000,-4000],\"kw\":2.2}]}"));
            Check.Equal("water, terminal without kw", "bad_args", water("{\"terminals\":[{\"point\":[4000,-4000]}]}"));
            Check.Equal("water, terminal with cmh", "bad_args", water("{\"terminals\":[{\"point\":[4000,-4000],\"kw\":2,\"cmh\":5}]}"));
            Check.Equal("water, terminal with a negative load", "bad_args", water("{\"terminals\":[{\"point\":[4000,-4000],\"kw\":-2}]}"));
            BridgeWaterSizesArgs kept = null;
            while ((work = hub.TakeNext()) != null)
            {
                BridgeWaterSizesArgs got = work.ArgsAs<BridgeWaterSizesArgs>();
                if (got.Terminals != null)
                    kept = got;
                hub.Succeed(work, "{}");
            }

            Check.True("water inputs kept", kept != null && kept.Terminals[0].Kw == 2.2 && kept.Terminals[0].Point[0] == 4000);
            Check.True("the new stage is known", BridgeStages.IsKnown(BridgeStages.WaitingUserTable) && BridgeStages.WaitingUserTable == "waiting_user_table");
        }

        private static void MoveUnitArgs()
        {
            BridgeHub hub = new BridgeHub(FakeTools.Hello, BridgeTools.CreateTable(false));
            Func<string, string> move = args => Code(hub, "move_unit", args);
            Check.Equal("no args: the user picks", "ack", move(null));
            Check.Equal("target pick with a turn", "ack", move("{\"target\":\"pick\",\"rotation\":90}"));
            Check.Equal("room and unit", "ack", move("{\"room\":\"R1\",\"unit\":2}"));
            Check.Equal("point", "ack", move("{\"target\":\"point\",\"point\":[1000,-250.5]}"));
            Check.Equal("wall with an offset", "ack", move("{\"target\":\"wall\",\"wall\":\"east\",\"offset_mm\":400}"));
            Check.Equal("wall without an offset", "ack", move("{\"target\":\"wall\",\"wall\":\"north\"}"));
            Check.Equal("target unknown", "bad_args", move("{\"target\":\"roof\"}"));
            Check.Equal("point needs the point", "bad_args", move("{\"target\":\"point\"}"));
            Check.Equal("point with one coordinate", "bad_args", move("{\"target\":\"point\",\"point\":[1]}"));
            Check.Equal("point with pick", "bad_args", move("{\"target\":\"pick\",\"point\":[1,2]}"));
            Check.Equal("wall needs a side", "bad_args", move("{\"target\":\"wall\"}"));
            Check.Equal("wall side unknown", "bad_args", move("{\"target\":\"wall\",\"wall\":\"up\"}"));
            Check.Equal("wall without target wall", "bad_args", move("{\"wall\":\"east\"}"));
            Check.Equal("offset without target wall", "bad_args", move("{\"offset_mm\":100}"));
            Check.Equal("offset negative", "bad_args", move("{\"target\":\"wall\",\"wall\":\"east\",\"offset_mm\":-1}"));
            Check.Equal("unit 0", "bad_args", move("{\"unit\":0}"));
            Check.Equal("room empty", "bad_args", move("{\"room\":\" \"}"));
            Check.Equal("rotation 400", "bad_args", move("{\"rotation\":400}"));
            // plan P3: keep_diffusers (no rotation with it)
            Check.Equal("keep_diffusers", "ack", move("{\"target\":\"point\",\"point\":[1000,-250.5],\"keep_diffusers\":true}"));
            Check.Equal("keep_diffusers with a wall", "ack", move("{\"target\":\"wall\",\"wall\":\"north\",\"keep_diffusers\":true}"));
            Check.Equal("keep_diffusers with a turn", "bad_args", move("{\"rotation\":90,\"keep_diffusers\":true}"));
            Check.Equal("keep_diffusers false with a turn", "ack", move("{\"rotation\":90,\"keep_diffusers\":false}"));
            Check.True("review op reads keep_diffusers", BridgeJson.FromJson<BridgeReviewOpArgs>("{\"op\":\"move_unit\",\"keep_diffusers\":true}").KeepDiffusers == true);
            BridgeWork work;
            BridgeMoveUnitArgs kept = null;
            while ((work = hub.TakeNext()) != null)
            {
                BridgeMoveUnitArgs got = work.ArgsAs<BridgeMoveUnitArgs>();
                if (got.Point != null)
                    kept = got;
                hub.Succeed(work, "{}");
            }

            Check.True("point kept", kept != null && kept.Target == "point" && kept.Point[0] == 1000 && kept.Point[1] == -250.5);
            Check.True("move_unit is a command tool that needs the pickfirst set",
                BridgeTools.CreateTable(false).Single(t => t.Name == BridgeToolNames.MoveUnit).Kind == BridgeToolKind.Command
                && BridgeTools.CreateTable(false).Single(t => t.Name == BridgeToolNames.MoveUnit).NeedsSelection);
        }

        private static void RisersArgs()
        {
            BridgeHub hub = new BridgeHub(FakeTools.Hello, BridgeTools.CreateTable(false));
            Func<string, string> risers = args => Code(hub, "propose_risers", args);
            Check.Equal("no args: kind is needed", "bad_args", risers(null));
            Check.Equal("kind unknown", "bad_args", risers("{\"kind\":\"gas\"}"));
            Check.Equal("kind case matters", "bad_args", risers("{\"kind\":\"Duct\"}"));
            Check.Equal("duct", "ack", risers("{\"kind\":\"duct\"}"));
            Check.Equal("duct, one riser with a preset", "ack", risers("{\"kind\":\"duct\",\"pair\":false,\"preset\":\"return\"}"));
            Check.Equal("preset with a pair", "bad_args", risers("{\"kind\":\"duct\",\"preset\":\"return\"}"));
            Check.Equal("preset unknown", "bad_args", risers("{\"kind\":\"duct\",\"pair\":false,\"preset\":\"gas\"}"));
            Check.Equal("preset for water", "bad_args", risers("{\"kind\":\"water\",\"pair\":false,\"preset\":\"supply\"}"));
            Check.Equal("water settings", "ack", risers("{\"kind\":\"water\",\"pipe_type\":\"CHWR\",\"delta_t\":6,\"cop\":4.5,\"diversity\":0.8,\"min_dn\":25}"));
            Check.Equal("water pipe_type unknown", "bad_args", risers("{\"kind\":\"water\",\"pipe_type\":\"steam\"}"));
            Check.Equal("water delta_t 40", "bad_args", risers("{\"kind\":\"water\",\"delta_t\":40}"));
            Check.Equal("water settings for a duct", "bad_args", risers("{\"kind\":\"duct\",\"pipe_type\":\"CHWS\"}"));
            Check.Equal("drain", "ack", risers("{\"kind\":\"drain\"}"));
            Check.Equal("drain is not a pair", "bad_args", risers("{\"kind\":\"drain\",\"pair\":true}"));
            Check.Equal("floors", "ack", risers(
                "{\"kind\":\"water\",\"floors\":[{\"name\":\"T3\",\"height_mm\":4000,\"demand\":120,\"demand_unit\":\"kw\"},{\"demand\":300,\"demand_unit\":\"lpm\"},{}],\"schedule_point\":[100,200.5]}"));
            Check.Equal("floors empty", "bad_args", risers("{\"kind\":\"duct\",\"floors\":[]}"));
            Check.Equal("floor height 500", "bad_args", risers("{\"kind\":\"duct\",\"floors\":[{\"height_mm\":500}]}"));
            Check.Equal("floor demand negative", "bad_args", risers("{\"kind\":\"duct\",\"floors\":[{\"demand\":-1}]}"));
            Check.Equal("floor name blank", "bad_args", risers("{\"kind\":\"duct\",\"floors\":[{\"name\":\" \"}]}"));
            Check.Equal("demand_unit for a duct", "bad_args", risers("{\"kind\":\"duct\",\"floors\":[{\"demand\":5,\"demand_unit\":\"kw\"}]}"));
            Check.Equal("demand_unit without a demand", "bad_args", risers("{\"kind\":\"water\",\"floors\":[{\"demand_unit\":\"kw\"}]}"));
            Check.Equal("demand_unit unknown", "bad_args", risers("{\"kind\":\"water\",\"floors\":[{\"demand\":5,\"demand_unit\":\"btu\"}]}"));
            Check.Equal("schedule_point with one coordinate", "bad_args", risers("{\"kind\":\"duct\",\"schedule_point\":[1]}"));
            BridgeWork work;
            BridgeRisersArgs kept = null;
            while ((work = hub.TakeNext()) != null)
            {
                BridgeRisersArgs got = work.ArgsAs<BridgeRisersArgs>();
                if (got.Floors != null && got.Floors.Length == 3)
                    kept = got;
                hub.Succeed(work, "{}");
            }

            Check.True("floors kept", kept != null && kept.Kind == "water" && kept.Floors[0].Name == "T3" && kept.Floors[0].HeightMm == 4000
                && kept.Floors[0].Demand == 120 && kept.Floors[1].DemandUnit == "lpm" && kept.Floors[2].Demand == null && kept.SchedulePoint[1] == 200.5);
            Check.True("propose_risers is a command tool that needs no selection (the user picks floors and shaft)",
                BridgeTools.CreateTable(false).Single(t => t.Name == BridgeToolNames.ProposeRisers).Kind == BridgeToolKind.Command
                && !BridgeTools.CreateTable(false).Single(t => t.Name == BridgeToolNames.ProposeRisers).NeedsSelection);
        }

        // Plan P1 of docs/AI_EDIT_FLEX_PLAN.md: model / units / offset_mm per room (both tools), type / w_per_m2 per room (propose_load_units only),
        // and the args of review_read / review_edit (commit and cancel refused, the ops of both review windows).
        private static void ReviewArgs()
        {
            BridgeHub hub = new BridgeHub(FakeTools.Hello, BridgeTools.CreateTable(false));
            Func<string, string> units = args => Code(hub, "propose_units", args);
            Func<string, string> loadUnits = args => Code(hub, "propose_load_units", args);
            Check.Equal("units: model, units, offset", "ack", units("{\"rooms\":[{\"room\":\"R1\",\"model\":7.1,\"units\":2,\"offset_mm\":600}]}"));
            Check.Equal("units: model alone is a choice", "ack", units("{\"rooms\":[{\"room\":\"R1\",\"model\":5.6}]}"));
            Check.Equal("units: type refused", "bad_args", units("{\"rooms\":[{\"room\":\"R1\",\"type\":\"office\"}]}"));
            Check.Contains("units: the refusal points to propose_loads", Answer(hub, "propose_units", "{\"rooms\":[{\"room\":\"R1\",\"w_per_m2\":200}]}"),
                "propose_loads");
            Check.Equal("units: model 0", "bad_args", units("{\"rooms\":[{\"room\":\"R1\",\"model\":0}]}"));
            Check.Equal("units: model 101", "bad_args", units("{\"rooms\":[{\"room\":\"R1\",\"model\":101}]}"));
            Check.Equal("units: 0 units", "bad_args", units("{\"rooms\":[{\"room\":\"R1\",\"units\":0}]}"));
            Check.Equal("units: 51 units", "bad_args", units("{\"rooms\":[{\"room\":\"R1\",\"units\":51}]}"));
            Check.Equal("units: offset -1", "bad_args", units("{\"rooms\":[{\"room\":\"R1\",\"offset_mm\":-1}]}"));
            Check.Equal("units: offset 5001", "bad_args", units("{\"rooms\":[{\"room\":\"R1\",\"offset_mm\":5001}]}"));
            // plan P3: reach_mm per room, 300-30000 mm, alone a choice of its own
            Check.Equal("units: reach", "ack", units("{\"rooms\":[{\"room\":\"R1\",\"reach_mm\":4500}]}"));
            Check.Equal("load units: reach", "ack", loadUnits("{\"rooms\":[{\"room\":\"R1\",\"reach_mm\":300}]}"));
            Check.Equal("units: reach 299", "bad_args", units("{\"rooms\":[{\"room\":\"R1\",\"reach_mm\":299}]}"));
            Check.Equal("units: reach 30001", "bad_args", units("{\"rooms\":[{\"room\":\"R1\",\"reach_mm\":30001}]}"));
            Check.Contains("units: the refusal names reach_mm", Answer(hub, "propose_units", "{\"rooms\":[{\"room\":\"R1\"}]}"), "reach_mm");
            // plan S4: wall_mm 0-5000, gap_along_mm / gap_across_mm 0 or 300-10000, rows 0-10, alone a choice of their own
            Check.Equal("units: wall", "ack", units("{\"rooms\":[{\"room\":\"R1\",\"wall_mm\":0}]}"));
            Check.Equal("units: gaps and rows", "ack", units("{\"rooms\":[{\"room\":\"R1\",\"gap_along_mm\":300,\"gap_across_mm\":10000,\"rows\":10}]}"));
            Check.Equal("load units: gap 0", "ack", loadUnits("{\"rooms\":[{\"room\":\"R1\",\"gap_along_mm\":0}]}"));
            Check.Equal("units: wall 5001", "bad_args", units("{\"rooms\":[{\"room\":\"R1\",\"wall_mm\":5001}]}"));
            Check.Equal("units: gap 200", "bad_args", units("{\"rooms\":[{\"room\":\"R1\",\"gap_along_mm\":200}]}"));
            Check.Equal("units: gap 10001", "bad_args", units("{\"rooms\":[{\"room\":\"R1\",\"gap_across_mm\":10001}]}"));
            Check.Equal("units: rows 11", "bad_args", units("{\"rooms\":[{\"room\":\"R1\",\"rows\":11}]}"));
            Check.Equal("units: rows -1", "bad_args", units("{\"rooms\":[{\"room\":\"R1\",\"rows\":-1}]}"));
            // plan S6: the project defaults wall_mm (alias clearance), gap_along_mm, gap_across_mm, rows
            Check.Equal("units: project spacing", "ack", units("{\"wall_mm\":800,\"gap_along_mm\":0,\"gap_across_mm\":1200,\"rows\":2}"));
            Check.Equal("load units: project spacing", "ack", loadUnits("{\"wall_mm\":0,\"gap_along_mm\":300,\"rows\":10}"));
            Check.Equal("units: clearance = wall_mm", "ack", units("{\"clearance\":500,\"wall_mm\":500}"));
            Check.Equal("units: clearance differs from wall_mm", "bad_args", units("{\"clearance\":500,\"wall_mm\":600}"));
            Check.Equal("units: project wall 5001", "bad_args", units("{\"wall_mm\":5001}"));
            Check.Equal("units: project gap 200", "bad_args", units("{\"gap_along_mm\":200}"));
            Check.Equal("load units: project gap 10001", "bad_args", loadUnits("{\"gap_across_mm\":10001}"));
            Check.Equal("load units: project rows 11", "bad_args", loadUnits("{\"rows\":11}"));
            BridgeWork drained;
            while ((drained = hub.TakeNext()) != null)   // the queue holds a few requests only: end the acked ones
                hub.Succeed(drained, "{}");
            // plan F2 (docs/UNIT_FACING_PLAN.md): row_facing same | face | back, project default and per room (alone a choice of its own)
            Check.Equal("units: room facing", "ack", units("{\"rooms\":[{\"room\":\"R1\",\"row_facing\":\"face\"}]}"));
            Check.Equal("load units: project facing", "ack", loadUnits("{\"row_facing\":\"Back\"}"));
            Check.Equal("units: project facing same", "ack", units("{\"row_facing\":\"same\"}"));
            Check.Equal("units: room facing sideways", "bad_args", units("{\"rooms\":[{\"room\":\"R1\",\"row_facing\":\"sideways\"}]}"));
            Check.Contains("units: the refusal lists the facings", Answer(hub, "propose_units", "{\"row_facing\":\"up\"}"), "same, face, back");
            Check.Equal("load units: project facing empty", "bad_args", loadUnits("{\"row_facing\":\"\"}"));
            Check.Contains("units: an empty room names row_facing", Answer(hub, "propose_units", "{\"rooms\":[{\"room\":\"R1\"}]}"), "row_facing");
            while ((drained = hub.TakeNext()) != null)
                hub.Succeed(drained, "{}");
            Check.Equal("F2 room item read", "face", BridgeJson.FromJson<BridgeUnitsArgs>("{\"rooms\":[{\"room\":\"R1\",\"row_facing\":\"face\"}]}").Rooms[0].RowFacing);
            Check.Equal("F2 project read (load units)", "back", BridgeJson.FromJson<BridgeLoadUnitsArgs>("{\"row_facing\":\"back\"}").ToUnitsArgs().RowFacing);
            BridgeUnitsArgs project =BridgeJson.FromJson<BridgeUnitsArgs>("{\"wall_mm\":900,\"gap_along_mm\":600,\"gap_across_mm\":0,\"rows\":2}");
            Check.True("S6 project read", project.WallMm == 900 && project.GapAlongMm == 600 && project.GapAcrossMm == 0 && project.Rows == 2);
            Check.True("S6 project read (load units)", BridgeJson.FromJson<BridgeLoadUnitsArgs>("{\"rows\":3}").ToUnitsArgs().Rows == 3);
            Check.True("S4 room item read", BridgeJson.FromJson<BridgeUnitsArgs>("{\"rooms\":[{\"room\":\"R1\",\"wall_mm\":900,\"rows\":2}]}").Rooms[0].Rows == 2);
            Check.Near("reach read", 4500, BridgeJson.FromJson<BridgeUnitsArgs>("{\"rooms\":[{\"room\":\"R1\",\"reach_mm\":4500}]}").Rooms[0].ReachMm.Value);
            Check.Equal("load units: type and W/m2", "ack", loadUnits("{\"rooms\":[{\"room\":\"R1\",\"type\":\"meeting\",\"w_per_m2\":180,\"model\":7.1}]}"));
            Check.Equal("load units: W/m2 alone is a choice", "ack", loadUnits("{\"rooms\":[{\"room\":\"R1\",\"w_per_m2\":0}]}"));
            Check.Equal("load units: W/m2 2001", "bad_args", loadUnits("{\"rooms\":[{\"room\":\"R1\",\"w_per_m2\":2001}]}"));
            Check.Equal("load units: type blank", "bad_args", loadUnits("{\"rooms\":[{\"room\":\"R1\",\"type\":\" \"}]}"));
            Check.Equal("load units: nothing for the room", "bad_args", loadUnits("{\"rooms\":[{\"room\":\"R1\"}]}"));
            BridgeRoomUnitArgs room = BridgeJson.FromJson<BridgeUnitsArgs>(
                "{\"rooms\":[{\"room\":\"R1\",\"model\":7.1,\"units\":2,\"offset_mm\":600,\"type\":\"office\",\"w_per_m2\":150}]}").Rooms[0];
            Check.True("room fields read", room.Model == 7.1 && room.Units == 2 && room.OffsetMm == 600 && room.Type == "office" && room.WPerM2 == 150);

            // B2 (docs/UNIT_BACKGAP_PLAN.md): gap_back_mm 0 or 300-10000, project default and per room (alone a choice of its own)
            while ((drained = hub.TakeNext()) != null)
                hub.Succeed(drained, "{}");
            Check.Equal("units: room back gap", "ack", units("{\"rooms\":[{\"room\":\"R1\",\"gap_back_mm\":1500}]}"));
            Check.Equal("units: project back gap 0", "ack", units("{\"gap_back_mm\":0}"));
            Check.Equal("load units: project back gap", "ack", loadUnits("{\"gap_back_mm\":10000}"));
            Check.Equal("units: room back gap 200", "bad_args", units("{\"rooms\":[{\"room\":\"R1\",\"gap_back_mm\":200}]}"));
            Check.Equal("load units: project back gap 10001", "bad_args", loadUnits("{\"gap_back_mm\":10001}"));
            Check.Contains("units: an empty room names gap_back_mm", Answer(hub, "propose_units", "{\"rooms\":[{\"room\":\"R2\"}]}"), "gap_back_mm");
            while ((drained = hub.TakeNext()) != null)
                hub.Succeed(drained, "{}");
            Check.Near("B2 room item read", 1500, BridgeJson.FromJson<BridgeUnitsArgs>("{\"rooms\":[{\"room\":\"R1\",\"gap_back_mm\":1500}]}").Rooms[0].GapBackMm.Value);
            Check.Near("B2 project read (load units)", 900, BridgeJson.FromJson<BridgeLoadUnitsArgs>("{\"gap_back_mm\":900}").ToUnitsArgs().GapBackMm.Value);

            Func<string, string> read = args => Code(hub, "review_read", args);
            Func<string, string> edit = args => Code(hub, "review_edit", args);
            Check.Equal("review_read", "ack", read("{\"review_id\":\"r12345678\"}"));
            Check.Equal("review_read without an id (a window opened by hand, plan P4)", "ack", read("{}"));
            Check.Equal("review_edit", "ack", edit("{\"review_id\":\"r1\",\"ops\":[{\"op\":\"set_wm2\",\"id\":\"R2\",\"value\":200},{\"op\":\"set_safety\",\"value\":1.2}," +
                "{\"op\":\"set_model\",\"id\":\"R3\",\"model\":7.1,\"count\":2},{\"op\":\"rename\",\"id\":\"R1\",\"name\":\"Kho\"},{\"op\":\"set_offset\",\"id\":\"R1\",\"value\":800}]}"));
            Check.Equal("review_edit set_reach (plan P3)", "ack", edit("{\"review_id\":\"r1\",\"ops\":[{\"op\":\"set_reach\",\"id\":\"R1\",\"value\":4500}]}"));
            Check.Equal("review_edit set_rows (plan S4)", "ack", edit("{\"review_id\":\"r1\",\"ops\":[{\"op\":\"set_rows\",\"id\":\"R1\",\"value\":2}]}"));
            Check.Equal("review_edit set_facing (plan F2)", "ack", edit("{\"review_id\":\"r1\",\"ops\":[{\"op\":\"set_facing\",\"id\":\"R1\",\"facing\":\"face\"}]}"));
            Check.Equal("review_edit set_facing cleared", "ack", edit("{\"review_id\":\"r1\",\"ops\":[{\"op\":\"set_facing\",\"id\":\"R1\"}]}"));
            Check.Equal("review_edit set_facing sideways", "bad_args", edit("{\"review_id\":\"r1\",\"ops\":[{\"op\":\"set_facing\",\"id\":\"R1\",\"facing\":\"sideways\"}]}"));
            Check.Equal("F2 op read", "back", BridgeJson.FromJson<BridgeReviewEditArgs>("{\"ops\":[{\"op\":\"set_facing\",\"id\":\"R1\",\"facing\":\"back\"}]}").Ops[0].Facing);
            Check.Equal("review_edit without ops", "bad_args", edit("{\"review_id\":\"r1\"}"));
            Check.Equal("review_edit with no op", "bad_args", edit("{\"review_id\":\"r1\",\"ops\":[]}"));
            Check.Contains("commit is the user's", Answer(hub, "review_edit", "{\"review_id\":\"r1\",\"ops\":[{\"op\":\"commit\"}]}"), "user's buttons");
            Check.Equal("cancel is the user's", "bad_args", edit("{\"review_id\":\"r1\",\"ops\":[{\"op\":\"Cancel\"}]}"));
            Check.Equal("an unknown op", "bad_args", edit("{\"review_id\":\"r1\",\"ops\":[{\"op\":\"explode\",\"id\":\"R1\"}]}"));
            Check.Equal("add_polyline is not offered", "bad_args", edit("{\"review_id\":\"r1\",\"ops\":[{\"op\":\"add_polyline\",\"id\":\"R1\"}]}"));
            Check.Equal("an op without the row", "bad_args", edit("{\"review_id\":\"r1\",\"ops\":[{\"op\":\"skip\"}]}"));
            Check.Equal("set_safety needs no row", "ack", edit("{\"review_id\":\"r1\",\"ops\":[{\"op\":\"set_safety\",\"value\":1.1}]}"));
            Check.Equal("a bad id", "bad_args", edit("{\"review_id\":\"bad id\",\"ops\":[{\"op\":\"skip\",\"id\":\"R1\"}]}"));
            string many = "{\"review_id\":\"r1\",\"ops\":[" + string.Join(",", Enumerable.Repeat("{\"op\":\"skip\",\"id\":\"R1\"}", 51)) + "]}";
            Check.Equal("51 ops", "bad_args", edit(many));
            BridgeReviewOpArgs op = BridgeJson.FromJson<BridgeReviewEditArgs>(
                "{\"review_id\":\"r1\",\"ops\":[{\"op\":\"move_vertex\",\"id\":\"R1\",\"index\":2,\"x\":10.5,\"y\":-3}]}").Ops[0];
            Check.True("op fields read", op.Op == "move_vertex" && op.Index == 2 && op.X == 10.5 && op.Y == -3 && !op.Value.HasValue && !op.Count.HasValue);
            BridgeToolSpec[] table = BridgeTools.CreateTable(false);
            Check.True("review_read is a read tool without selection",
                table.Single(t => t.Name == BridgeToolNames.ReviewRead).Kind == BridgeToolKind.Read && !table.Single(t => t.Name == BridgeToolNames.ReviewRead).NeedsSelection);
            Check.True("review_edit is a command tool without selection (one undo group in HVACAIRUN)",
                table.Single(t => t.Name == BridgeToolNames.ReviewEdit).Kind == BridgeToolKind.Command && !table.Single(t => t.Name == BridgeToolNames.ReviewEdit).NeedsSelection);
            BridgeWork work;
            while ((work = hub.TakeNext()) != null)
                hub.Succeed(work, "{}");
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
            Check.Equal("seventeen tools without test tools (move_unit U5, propose_risers R4, review_read / review_edit P1)", 17, table.Length);
            Check.True("propose_water_sizes is a command tool that needs the pickfirst set",
                table.Single(t => t.Name == BridgeToolNames.ProposeWaterSizes).Kind == BridgeToolKind.Command
                && table.Single(t => t.Name == BridgeToolNames.ProposeWaterSizes).NeedsSelection);
            Check.True("propose_load_units is a command tool that needs the pickfirst set",
                table.Single(t => t.Name == BridgeToolNames.ProposeLoadUnits).Kind == BridgeToolKind.Command
                && table.Single(t => t.Name == BridgeToolNames.ProposeLoadUnits).NeedsSelection);
            BridgeToolSpec[] withTest = BridgeTools.CreateTable(true);
            Check.Equal("test mode adds test_review and test_confirm", 19, withTest.Length);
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
            Check.Equal("reopen needs no snapshot", "ack", Answer(hub, "apply_rooms", "{\"reopen\":true,\"review\":true}"));
            Check.Equal("reopen alone", "ack", Answer(hub, "apply_rooms", "{\"reopen\":true}"));
            Check.Equal("reopen with review false", "bad_args", Code(hub, "apply_rooms", "{\"reopen\":true,\"review\":false}"));
            Check.Equal("reopen with a bad text height", "bad_args", Code(hub, "apply_rooms", "{\"reopen\":true,\"text_height\":0}"));
            Check.Equal("reopen false still needs the snapshot", "bad_args", Code(hub, "apply_rooms", "{\"reopen\":false}"));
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

            // docs/ROOM_ORDER_PLAN.md: floor_gap_mm, 100 to 100000, also with reopen.
            Check.False("floor gap left out stays unset (the remembered value applies)", a.FloorGapMm.HasValue);
            Check.Near("floor gap is read", 2500, BridgeJson.FromJson<BridgeApplyRoomsArgs>("{\"snapshot\":\"s1\",\"floor_gap_mm\":2500}").FloorGapMm.Value);
            Check.Equal("floor gap accepted", "ack", Answer(hub, "apply_rooms", "{\"snapshot\":\"s1\",\"floor_gap_mm\":2500}"));
            Check.Equal("the limits are accepted", "ack", Answer(hub, "apply_rooms", "{\"snapshot\":\"s1\",\"floor_gap_mm\":100}"));
            Check.Equal("floor gap 99", "bad_args", Code(hub, "apply_rooms", "{\"snapshot\":\"s1\",\"floor_gap_mm\":99}"));
            Check.Equal("floor gap 100001", "bad_args", Code(hub, "apply_rooms", "{\"snapshot\":\"s1\",\"floor_gap_mm\":100001}"));
            Check.Equal("floor gap not a number", "bad_args", Code(hub, "apply_rooms", "{\"snapshot\":\"s1\",\"floor_gap_mm\":\"far\"}"));
            Check.Equal("reopen with a floor gap", "ack", Answer(hub, "apply_rooms", "{\"reopen\":true,\"floor_gap_mm\":3000}"));
            Check.Equal("reopen with a bad floor gap", "bad_args", Code(hub, "apply_rooms", "{\"reopen\":true,\"floor_gap_mm\":5}"));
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
            Check.True("fields left out stay unset", !a.MaxUnits.HasValue && !a.Clearance.HasValue && !a.TolerancePct.HasValue
                && a.Family == null && a.Rooms == null);

            // U5: the project default family and the per-room choices (family names are the add-in's check, shapes and ranges are here).
            Check.Equal("family", "ack", Answer(hub, "propose_units", "{\"family\":\"FCU-DUCT\"}"));
            Check.Equal("family empty", "bad_args", Code(hub, "propose_units", "{\"family\":\" \"}"));
            Check.Equal("rooms", "ack", Answer(hub, "propose_units",
                "{\"rooms\":[{\"room\":\"R1\",\"family\":\"FCU-DUCT\",\"variant\":\"2\",\"flex_mm\":1800},{\"room\":\"R2\",\"flex_mm\":3000}]}"));
            Check.Equal("room without an id", "bad_args", Code(hub, "propose_units", "{\"rooms\":[{\"family\":\"IDU\"}]}"));
            Check.Equal("room without any choice", "bad_args", Code(hub, "propose_units", "{\"rooms\":[{\"room\":\"R1\"}]}"));
            Check.Equal("room named twice", "bad_args", Code(hub, "propose_units",
                "{\"rooms\":[{\"room\":\"R1\",\"flex_mm\":900},{\"room\":\"r1\",\"flex_mm\":900}]}"));
            Check.Equal("flex 299", "bad_args", Code(hub, "propose_units", "{\"rooms\":[{\"room\":\"R1\",\"flex_mm\":299}]}"));
            Check.Equal("flex 3001", "bad_args", Code(hub, "propose_units", "{\"rooms\":[{\"room\":\"R1\",\"flex_mm\":3001}]}"));
            Check.Equal("variant empty", "bad_args", Code(hub, "propose_units", "{\"rooms\":[{\"room\":\"R1\",\"variant\":\" \"}]}"));
            BridgeWork work;
            BridgeUnitsArgs kept = null;
            while ((work = hub.TakeNext()) != null)
            {
                BridgeUnitsArgs got = work.ArgsAs<BridgeUnitsArgs>();
                if (got.Rooms != null && got.Rooms.Length == 2)
                    kept = got;
                hub.Succeed(work, "{}");
            }

            Check.True("U5 fields kept", kept != null && kept.Rooms[0].Room == "R1" && kept.Rooms[0].Family == "FCU-DUCT"
                && kept.Rooms[0].Variant == "2" && kept.Rooms[0].FlexMm == 1800 && kept.Rooms[1].FlexMm == 3000 && kept.Rooms[1].Family == null);
            BridgeLoadUnitsArgs lu = BridgeJson.FromJson<BridgeLoadUnitsArgs>("{\"family\":\"IU-WALL\",\"rooms\":[{\"room\":\"R3\",\"variant\":\"1b\"}]}");
            BridgeUnitsArgs viaUnits = lu.ToUnitsArgs();
            Check.True("propose_load_units passes them through ToUnitsArgs", viaUnits.Family == "IU-WALL" && viaUnits.Rooms[0].Variant == "1b");
            Check.Equal("load units: rooms checked as for units", "bad_args", Code(hub, "propose_load_units",
                "{\"rooms\":[{\"room\":\"R1\",\"flex_mm\":10}]}"));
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
            Check.Equal("trunk line mode", "ack", Answer(hub, "propose_routes", "{\"mode\":\"line\",\"target\":\"pick\",\"drain_target\":\"pick\"}"));
            Check.Contains("trunk line mode with a shaft", Answer(hub, "propose_routes", "{\"mode\":\"line\",\"target\":\"shaft\"}"), "picks or draws the trunk");
            Check.Equal("trunk line mode with a drain point", "bad_args",
                Code(hub, "propose_routes", "{\"mode\":\"line\",\"drain_target\":\"point\",\"drain_point\":[1,2]}"));
            Check.Equal("unknown port mode", "bad_args", Code(hub, "propose_routes", "{\"port_mode\":\"centre\"}"));
            Check.Equal("negative stub", "bad_args", Code(hub, "propose_routes", "{\"min_stub\":-1}"));
            Check.Equal("full", "ack", Answer(hub, "propose_routes",
                "{\"kinds\":[\"refrig\",\"drain\",\"power\"],\"target\":\"point\",\"point\":[1000.5,-20],\"drain_target\":\"shaft\"," +
                "\"power_target\":\"pick\",\"mode\":\"trunk\",\"port_mode\":\"insertion\",\"min_stub\":1200}"));
            BridgeRoutesArgs a = BridgeJson.FromJson<BridgeRoutesArgs>("{\"target\":\"point\",\"point\":[1,2]}");
            Check.True("kinds left out stay unset (the dialog's remembered ticks apply)", a.Kinds == null && a.Mode == null && !a.MinStub.HasValue);
            Check.Near("point x", 1, a.Point[0]);
            Check.True("pick_ports left out stays unset (none)", a.PickPorts == null);
            Check.True("cross_tolerance_mm left out stays unset (the remembered value applies)", !a.CrossToleranceMm.HasValue);

            // cross_tolerance_mm: 0..1000, anything else refused before the request is queued.
            foreach (string value in new[] { "0", "300", "1000", "250.5" })
            {
                Check.Equal("cross_tolerance_mm " + value, "ack", Answer(hub, "propose_routes", "{\"target\":\"shaft\",\"cross_tolerance_mm\":" + value + "}"));
                Check.Near("cross_tolerance_mm " + value + " parsed", double.Parse(value, System.Globalization.CultureInfo.InvariantCulture),
                    BridgeJson.FromJson<BridgeRoutesArgs>("{\"cross_tolerance_mm\":" + value + "}").CrossToleranceMm.Value);
            }

            foreach (string value in new[] { "-1", "1001", "-0.5", "\"abc\"" })
                Check.Equal("cross_tolerance_mm " + value + " refused", "bad_args", Code(hub, "propose_routes", "{\"cross_tolerance_mm\":" + value + "}"));
            Check.Contains("cross_tolerance_mm message", Answer(hub, "propose_routes", "{\"cross_tolerance_mm\":2000}"), "cross_tolerance_mm must be between 0 and 1000");

            // pick_ports: none / missing / all, anything else refused before the request is queued.
            foreach (string value in new[] { "none", "missing", "all" })
            {
                Check.Equal("pick_ports " + value, "ack", Answer(hub, "propose_routes", "{\"target\":\"shaft\",\"pick_ports\":\"" + value + "\"}"));
                Check.Equal("pick_ports " + value + " parsed", value,
                    BridgeJson.FromJson<BridgeRoutesArgs>("{\"pick_ports\":\"" + value + "\"}").PickPorts);
            }

            Check.Equal("pick_ports with port_mode insertion is accepted (ignored in CAD)", "ack",
                Answer(hub, "propose_routes", "{\"port_mode\":\"insertion\",\"pick_ports\":\"all\"}"));
            Check.Equal("unknown pick_ports", "bad_args", Code(hub, "propose_routes", "{\"pick_ports\":\"some\"}"));
            Check.Equal("pick_ports is case-sensitive", "bad_args", Code(hub, "propose_routes", "{\"pick_ports\":\"All\"}"));
            Check.Equal("empty pick_ports", "bad_args", Code(hub, "propose_routes", "{\"pick_ports\":\"\"}"));
            Check.Contains("pick_ports message", Answer(hub, "propose_routes", "{\"pick_ports\":\"yes\"}"), "pick_ports must be none, missing or all");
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
