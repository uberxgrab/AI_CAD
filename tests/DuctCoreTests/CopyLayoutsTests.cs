using System;
using System.Collections.Generic;
using System.Linq;
using HvacAiCadAddin.Layouts;

namespace DuctCoreTests
{
    /// <summary>HVACCOPYTOLAYOUTS core: listed layouts and defaults, what is copied and erased, the test choice and the texts (docs/COPY_LAYOUTS_PLAN.md, approved 25/12).</summary>
    internal static class CopyLayoutsTests
    {
        // Tab order: Model (0), Cover (1), Plan (2), Detail (3), Iso (4). The dictionary order is not the tab order on purpose.
        // Plan (source): 1 viewport (overall), 2 viewport with clip boundary 3, objects 10 11 12 (12 on a locked layer), viewport 4.
        // Cover: overall viewport 20, objects 21 22 (22 locked). Detail: viewport 30 clipped by 31, object 32. Iso: nothing.
        private static List<LayoutContent> Drawing()
        {
            return new List<LayoutContent>
            {
                Layout("Detail", 3, Vp(30), Boundary(31), Obj(32)),
                Layout("Model", 0, Obj(90)),
                Layout("Plan", 2, Vp(1), Vp(2), Boundary(3), Obj(10), Obj(11), Obj(12, true), Vp(4)),
                Layout("Iso", 4),
                Layout("Cover", 1, Vp(20), Obj(21), Obj(22, true)),
            }.Select(l => { l.IsModel = l.Name == "Model"; return l; }).ToList();
        }

        private static LayoutContent Layout(string name, int tab, params PaperItem[] items)
        {
            return new LayoutContent { Name = name, TabOrder = tab, Items = items.ToList() };
        }

        private static PaperItem Obj(long key, bool locked = false)
        {
            return new PaperItem { Key = key, Kind = PaperItemKind.Object, LockedLayer = locked };
        }

        private static PaperItem Vp(long key)
        {
            return new PaperItem { Key = key, Kind = PaperItemKind.Viewport };
        }

        private static PaperItem Boundary(long key)
        {
            return new PaperItem { Key = key, Kind = PaperItemKind.ClipBoundary };
        }

        private static List<LayoutContent> Paper()
        {
            return CopyLayouts.PaperLayouts(Drawing());
        }

        private static string Keys(IEnumerable<long> keys)
        {
            return string.Join(",", keys);
        }

        private static CopyLayoutsChoice Choice(string source, bool onlySelected, params string[] targets)
        {
            return new CopyLayoutsChoice { Source = source, Targets = targets.ToList(), OnlySelected = onlySelected };
        }

        private const string NoMarkText = "No mark: no frame block in common and no plot window on both, no move: check";

        private static FrameBlock Block(string name, double x, double y, double width, double height)
        {
            return new FrameBlock { Name = name, X = x, Y = y, Width = width, Height = height };
        }

        private static LayoutContent Marked(string name, PlotWindow window, params FrameBlock[] blocks)
        {
            LayoutContent layout = Layout(name, 1, Vp(1), Vp(2));
            layout.Items[0].Overall = true;
            layout.Window = window;
            layout.Blocks.AddRange(blocks);
            return layout;
        }

        private static PlotWindow Win(double x, double y)
        {
            return new PlotWindow { MinX = x, MinY = y, MaxX = x + 841, MaxY = y + 594 };
        }

        internal static void Run()
        {
            Check.Case("copylayouts alignment mark", () =>
            {
                LayoutContent source = Marked("P1", Win(-5, -5), Block("NORTH", 700, 500, 40, 40), Block("A1-KT", 0, 0, 841, 594), Block("ONLY-P1", 0, 0, 2000, 2000));
                LayoutContent far = Marked("P2", Win(1195, -5), Block("a1-kt", 1200, 0, 841, 594), Block("NORTH", 1900, 480, 40, 40), Block("OTHER", 0, 0, 9000, 9000));
                LayoutAlignment auto = CopyLayouts.Align(source, far, LayoutAlign.Auto);
                Check.Equal("largest common block", LayoutMark.Block, auto.Mark);
                Check.Equal("its name", "A1-KT", auto.Block);
                Check.Equal("source mark - target mark, x", -1200.0, auto.OffsetX);
                Check.Equal("y", 0.0, auto.OffsetY);
                Check.Equal("block and window agree", null, auto.Warning);
                Check.Equal("text", "Frame block A1-KT, move viewports -1200, 0", CopyLayouts.AlignmentText(auto));
                Check.Equal("by window", "Plot window, move viewports -1200, 0", CopyLayouts.AlignmentText(CopyLayouts.Align(source, far, LayoutAlign.Window)));
                LayoutAlignment keep = CopyLayouts.Align(source, far, LayoutAlign.Keep);
                Check.False("keep: no move", keep.Moves);
                Check.Equal("keep: not flagged", null, keep.Warning);
                Check.Equal("keep text", "Keep coordinates, no move", CopyLayouts.AlignmentText(keep));

                // Two frames on the target: not clear, the next largest common block.
                LayoutContent two = Marked("P3", null, Block("A1-KT", 5000, 0, 841, 594), Block("A1-KT", 6000, 0, 841, 594), Block("NORTH", 5700, 510, 40, 40));
                LayoutAlignment next = CopyLayouts.Align(source, two, LayoutAlign.Auto);
                Check.Equal("duplicates: the next block", "NORTH", next.Block);
                Check.Equal("duplicates: offset", "-5000|-10", next.OffsetX + "|" + next.OffsetY);
                Check.Equal("duplicates: text", "Frame block NORTH, move viewports -5000, -10 (A1-KT not used: 2 on P3)", CopyLayouts.AlignmentText(next));
                LayoutContent twoSource = Marked("P1", Win(0, 0), Block("F", 0, 0, 10, 10), Block("F", 900, 0, 10, 10));
                LayoutAlignment fall = CopyLayouts.Align(twoSource, Marked("P2", Win(100, 50), Block("F", 3, 3, 10, 10)), LayoutAlign.Auto);
                Check.Equal("duplicates on the source: the plot window", "Plot window, move viewports -100, -50 (F not used: 2 on P1)", CopyLayouts.AlignmentText(fall));

                // Another scale, rotation or normal is not the same frame.
                Action<string, FrameBlock> other = (what, block) => Check.Equal(what, LayoutMark.Window,
                    CopyLayouts.Align(Marked("P1", Win(0, 0), Block("F", 0, 0, 10, 10)), Marked("P2", Win(7, 0), block), LayoutAlign.Auto).Mark);
                FrameBlock scaled = Block("F", 3, 3, 10, 10), rotated = Block("F", 3, 3, 10, 10), mirrored = Block("F", 3, 3, 10, 10);
                scaled.ScaleX = scaled.ScaleY = scaled.ScaleZ = 2;
                rotated.Rotation = Math.PI / 2;
                mirrored.NormalZ = -1;
                other("other scale", scaled);
                other("other rotation", rotated);
                other("other normal", mirrored);
                FrameBlock turned = Block("F", 3, 3, 10, 10);
                turned.Rotation = 2 * Math.PI;
                Check.Equal("a full turn is the same rotation", LayoutMark.Block,
                    CopyLayouts.Align(Marked("P1", null, Block("F", 0, 0, 10, 10)), Marked("P2", null, turned), LayoutAlign.Auto).Mark);
            });

            Check.Case("copylayouts alignment flags", () =>
            {
                LayoutContent source = Marked("P1", Win(0, 0), Block("F", 0, 0, 841, 594));
                LayoutAlignment none = CopyLayouts.Align(source, Marked("P2", null, Block("G", 9, 9, 841, 594)), LayoutAlign.Auto);
                Check.Equal("no mark", LayoutMark.None, none.Mark);
                Check.False("no mark: no move", none.Moves);
                Check.Equal("no mark: text", NoMarkText, CopyLayouts.AlignmentText(none));
                Check.Equal("window asked, target without one", "No mark: the two layouts do not both plot by Window, no move: check",
                    CopyLayouts.AlignmentText(CopyLayouts.Align(source, Marked("P2", null, Block("F", 9, 9, 841, 594)), LayoutAlign.Window)));
                Check.Equal("block asked, only windows", "No mark: no frame block in common, no move: check",
                    CopyLayouts.AlignmentText(CopyLayouts.Align(source, Marked("P2", Win(9, 9)), LayoutAlign.Block)));

                // Filled by the first version of the command: the frame is at the source's place, the window still at the old one.
                LayoutContent old = Marked("P2", Win(9000, 0), Block("F", 0, 0, 841, 594));
                LayoutAlignment auto = CopyLayouts.Align(source, old, LayoutAlign.Auto);
                Check.False("old version: auto does not move", auto.Moves);
                Check.Equal("old version: flagged", "Frame block F, no move, but the plot window gives -9000, 0: check, or align by Plot window", CopyLayouts.AlignmentText(auto));
                LayoutAlignment window = CopyLayouts.Align(source, old, LayoutAlign.Window);
                Check.Equal("old version: by window", -9000.0, window.OffsetX);
                Check.Equal("old version: by window still says so", "Plot window, move viewports -9000, 0, but the frame block F gives 0, 0: check", CopyLayouts.AlignmentText(window));
                Check.Equal("1 mm apart is no disagreement", null, CopyLayouts.Align(source, Marked("P2", Win(10, 0), Block("F", 9, 0, 841, 594)), LayoutAlign.Auto).Warning);
                Check.True("more than 1 mm apart is", CopyLayouts.Align(source, Marked("P2", Win(10.1, 0), Block("F", 9, 0, 841, 594)), LayoutAlign.Auto).Warning != null);
            });

            Check.Case("copylayouts alignment plan and texts", () =>
            {
                LayoutContent source = Marked("P1", Win(0, 0), Block("F", 0, 0, 841, 594)), far = Marked("P2", Win(1200, 0), Block("F", 1200, 0, 841, 594));
                LayoutContent lost = Marked("P3", null);
                far.TabOrder = 2;
                lost.TabOrder = 3;
                far.Items.Add(Boundary(3));
                List<LayoutContent> paper = CopyLayouts.PaperLayouts(new[] { source, far, lost });
                source.Items.Add(Obj(10));
                CopyLayoutsPlan plan = CopyLayouts.Plan(paper, Choice("P1", false, "P2", "P3"), null);
                Check.True("page setup by default", plan.PageSetup);
                Check.Equal("the paper space viewport is kept but not moved", "2|1|1", plan.Targets[0].KeptViewports + "|" + plan.Targets[0].FloatingViewports + "|" + plan.Targets[0].MovedViewports);
                Check.Equal("no mark: nothing moved", 0, plan.Targets[1].MovedViewports);
                Check.Equal("target line", "P2: erase 0, copy 1; keeps 2 viewports and 1 clip boundary; Frame block F, move viewports -1200, 0", CopyLayouts.TargetLine(plan, plan.Targets[0]));
                string question = CopyLayouts.Confirmation(plan);
                Check.Contains("question: flagged", question, "CHECK the alignment of 1 layout (yellow in the list).");
                Check.Contains("question: page setup", question, "The page setup of P1 is copied to every one of them.");
                CopyLayoutsChoice without = Choice("P1", false, "P2");
                without.PageSetup = false;
                without.Align = LayoutAlign.Keep;
                CopyLayoutsPlan kept = CopyLayouts.Plan(paper, without, null);
                Check.Contains("question: no page setup", CopyLayouts.Confirmation(kept), "The page setups are not changed.");
                Check.False("question: nothing flagged", CopyLayouts.Confirmation(kept).Contains("CHECK"));
                Check.Equal("keep: nothing moved", 0, kept.Targets[0].MovedViewports);
                // The mark is searched in the whole source, whatever is selected (here an object that is not the frame).
                CopyLayoutsPlan selected = CopyLayouts.Plan(paper, Choice("P1", true, "P2"), new HashSet<long> { 10 });
                Check.True("only selected: on", selected.OnlySelected);
                Check.Equal("only selected: same alignment", -1200.0, selected.Targets[0].Alignment.OffsetX);

                CopyLayoutsOutcome outcome = new CopyLayoutsOutcome { Source = "P1" };
                outcome.Targets.Add(new TargetOutcome { Name = "P2", Copied = 1, KeptViewports = 2, KeptBoundaries = 1, MovedViewports = 1, PageSetupCopied = true, Alignment = plan.Targets[0].Alignment });
                TargetOutcome third = new TargetOutcome { Name = "P3", Copied = 1, KeptViewports = 2, PageSetupCopied = true, Alignment = plan.Targets[1].Alignment };
                third.Misplaced.Add("2A: its centre is wrong");
                outcome.Targets.Add(third);
                List<string> lines = CopyLayouts.Summary(outcome);
                Check.Equal("summary head", "HVACCOPYTOLAYOUTS from P1 to 2 layouts: erased 0, copied 2, moved 1 viewport, page setup copied.", lines[0]);
                Check.Equal("summary moved", "  P2: erased 0, copied 1; kept 2 viewports and 1 clip boundary; moved 1 viewport by -1200, 0 (frame block F); page setup copied", lines[1]);
                Check.Equal("summary not moved", "  P3: erased 0, copied 1; kept 2 viewports; no viewport moved; page setup copied", lines[2]);
                Check.Equal("summary flagged", "    check the alignment: " + NoMarkText, lines[3]);
                Check.Equal("summary misplaced", "    viewport not at its place: 2A: its centre is wrong", lines[4]);
                Check.Contains("summary zoom", lines[5], "now lie at the coordinates of P1: ZOOM Extents");
            });

            Check.Case("copylayouts listed layouts and defaults", () =>
            {
                List<LayoutContent> paper = Paper();
                Check.Equal("paper layouts in tab order, no Model", "Cover|Plan|Detail|Iso", string.Join("|", paper.Select(l => l.Name)));
                Check.Equal("current paper layout is the source", "Plan", CopyLayouts.DefaultSource(paper, "Plan"));
                Check.Equal("layout names ignore case", "Plan", CopyLayouts.DefaultSource(paper, "PLAN"));
                Check.Equal("from Model the first in tab order", "Cover", CopyLayouts.DefaultSource(paper, "Model"));
                Check.Equal("unknown current layout", "Cover", CopyLayouts.DefaultSource(paper, null));
                Check.Equal("targets: every other paper layout", "Cover|Detail|Iso", string.Join("|", CopyLayouts.DefaultTargets(paper, "Plan")));
                Check.Equal("no paper layout", null, CopyLayouts.DefaultSource(new List<LayoutContent>(), "Model"));
                Check.Equal("tie of tab order by name", "A|B", string.Join("|", CopyLayouts.PaperLayouts(new[]
                {
                    Layout("B", 1), Layout("A", 1)
                }).Select(l => l.Name)));
            });

            Check.Case("copylayouts plan: everything", () =>
            {
                List<LayoutContent> paper = Paper();
                CopyLayoutsPlan plan = CopyLayouts.Plan(paper, Choice("Plan", false, "Iso", "Cover", "Detail"), null);
                Check.Equal("copy: objects only, draw order", "10,11,12", Keys(plan.Copy));
                Check.Equal("copy on locked layers", 1, plan.CopyOnLockedLayers);
                Check.Equal("targets in tab order", "Cover|Detail|Iso", string.Join("|", plan.Targets.Select(t => t.Name)));
                TargetPlan cover = plan.Targets[0], detail = plan.Targets[1], iso = plan.Targets[2];
                Check.Equal("cover erase: not the viewport", "21,22", Keys(cover.Erase));
                Check.Equal("cover erase on locked layers", 1, cover.EraseOnLockedLayers);
                Check.Equal("cover keeps its viewport", 1, cover.KeptViewports);
                Check.Equal("detail erase: not the viewport, not its clip boundary", "32", Keys(detail.Erase));
                Check.Equal("detail keeps viewport", 1, detail.KeptViewports);
                Check.Equal("detail keeps boundary", 1, detail.KeptBoundaries);
                Check.Equal("empty target", 0, iso.Erase.Count);
                Check.Equal("total erase", 3, plan.TotalErase);
                Check.Equal("skipped: viewports and the boundary", 2, plan.Skipped.Count);
                Check.Contains("skipped viewports", plan.Skipped[0], "3 viewports of Plan");
                Check.Contains("skipped boundary", plan.Skipped[1], "1 viewport clip boundary of Plan");
                Check.False("not only selected", plan.OnlySelected);
            });

            Check.Case("copylayouts plan: only the selected objects", () =>
            {
                List<LayoutContent> paper = Paper();
                // 12 and 10 on Plan (order of the selection does not matter), viewport 2, model object 90, Cover object 21.
                HashSet<long> selected = new HashSet<long> { 12, 10, 2, 90, 21 };
                Check.Equal("selected on the layout", "10,12", Keys(CopyLayouts.SelectedOnLayout(paper.First(l => l.Name == "Plan"), selected)));
                CopyLayoutsPlan plan = CopyLayouts.Plan(paper, Choice("Plan", true, "Cover"), selected);
                Check.True("only selected", plan.OnlySelected);
                Check.Equal("copy: the selected objects in draw order", "10,12", Keys(plan.Copy));
                Check.Equal("target erase does not depend on the selection", "21,22", Keys(plan.Targets[0].Erase));
                Check.Equal("skipped lines", 3, plan.Skipped.Count);
                Check.Contains("selected viewport", plan.Skipped[0], "1 viewport of Plan");
                Check.Contains("not selected", plan.Skipped[1], "1 object of Plan not selected");
                Check.Contains("elsewhere", plan.Skipped[2], "2 selected objects not on Plan: ignored");

                CopyLayoutsPlan none = CopyLayouts.Plan(paper, Choice("Plan", true, "Cover"), new HashSet<long> { 90 });
                Check.False("a selection without objects on the source copies everything", none.OnlySelected);
                Check.Equal("everything copied", "10,11,12", Keys(none.Copy));
                CopyLayoutsPlan off = CopyLayouts.Plan(paper, Choice("Plan", false, "Cover"), selected);
                Check.Equal("option off copies everything", "10,11,12", Keys(off.Copy));
            });

            Check.Case("copylayouts validate", () =>
            {
                List<LayoutContent> paper = Paper();
                Check.Equal("valid", null, CopyLayouts.Validate(paper, Choice("plan", false, "cover")));
                Check.Contains("model as source", CopyLayouts.Validate(paper, Choice("Model", false, "Cover")), "not a paper space layout");
                Check.Contains("no target", CopyLayouts.Validate(paper, Choice("Plan", false)), "No target");
                Check.Contains("model as target", CopyLayouts.Validate(paper, Choice("Plan", false, "Model")), "\"Model\" is not a paper space layout");
                Check.Contains("source as target", CopyLayouts.Validate(paper, Choice("Plan", false, "Cover", "PLAN")), "cannot be a target");
                Check.Contains("target twice", CopyLayouts.Validate(paper, Choice("Plan", false, "Cover", "cover")), "named twice");
                Check.Contains("null choice", CopyLayouts.Validate(paper, null), "not a paper space layout");
            });

            Check.Case("copylayouts test choice", () =>
            {
                List<LayoutContent> paper = Paper();
                string error;
                CopyLayoutsChoice all = CopyLayouts.ParseTestChoice("", paper, "Plan", out error);
                Check.Equal("defaults: no error", null, error);
                Check.Equal("defaults: source", "Plan", all.Source);
                Check.Equal("defaults: targets", "Cover|Detail|Iso", string.Join("|", all.Targets));
                Check.True("defaults: selected yes", all.OnlySelected);

                CopyLayoutsChoice some = CopyLayouts.ParseTestChoice(" source = cover ; targets = iso|DETAIL ; selected=no ", paper, "Plan", out error);
                Check.Equal("given: no error", null, error);
                Check.Equal("given: source as named in the drawing", "Cover", some.Source);
                Check.Equal("given: targets as named", "Iso|Detail", string.Join("|", some.Targets));
                Check.False("given: selected no", some.OnlySelected);
                CopyLayoutsChoice other = CopyLayouts.ParseTestChoice("source=Detail", paper, "Plan", out error);
                Check.Equal("source only: the others are targets", "Cover|Plan|Iso", string.Join("|", other.Targets));

                Check.Equal("defaults: align", LayoutAlign.Auto, all.Align);
                Check.True("defaults: page setup", all.PageSetup);
                CopyLayoutsChoice aligned = CopyLayouts.ParseTestChoice("align=WINDOW;setup=no", paper, "Plan", out error);
                Check.Equal("given: align", LayoutAlign.Window, aligned.Align);
                Check.False("given: no page setup", aligned.PageSetup);
                Check.Equal("bad align", null, CopyLayouts.ParseTestChoice("align=1", paper, "Plan", out error));
                Check.Contains("bad align error", error, "auto, block, window or keep");
                Check.Equal("bad setup", null, CopyLayouts.ParseTestChoice("setup=x", paper, "Plan", out error));
                Check.Contains("bad setup error", error, "setup must be yes or no");

                Check.Equal("unknown key", null, CopyLayouts.ParseTestChoice("from=Plan", paper, "Plan", out error));
                Check.Contains("unknown key error", error, "unknown part");
                Check.Equal("bad flag", null, CopyLayouts.ParseTestChoice("selected=maybe", paper, "Plan", out error));
                Check.Contains("bad flag error", error, "yes or no");
                Check.Equal("unknown target", null, CopyLayouts.ParseTestChoice("targets=Nope", paper, "Plan", out error));
                Check.Contains("unknown target error", error, "\"Nope\"");
                Check.Equal("source among targets", null, CopyLayouts.ParseTestChoice("targets=Plan|Cover", paper, "Plan", out error));
                Check.Contains("source among targets error", error, "cannot be a target");
            });

            Check.Case("copylayouts texts", () =>
            {
                List<LayoutContent> paper = Paper();
                CopyLayoutsPlan plan = CopyLayouts.Plan(paper, Choice("Plan", false, "Cover", "Detail", "Iso"), null);
                Check.Equal("target line", "Cover: erase 2 (1 on locked layers), copy 3; keeps 1 viewport; " + NoMarkText, CopyLayouts.TargetLine(plan, plan.Targets[0]));
                Check.Equal("target line with boundary", "Detail: erase 1, copy 3; keeps 1 viewport and 1 clip boundary; " + NoMarkText, CopyLayouts.TargetLine(plan, plan.Targets[1]));
                Check.Equal("target line empty", "Iso: erase 0, copy 3; keeps 0 viewports; " + NoMarkText, CopyLayouts.TargetLine(plan, plan.Targets[2]));
                string question = CopyLayouts.Confirmation(plan);
                Check.Contains("question: all but viewports", question, "On 3 layouts EVERY object except the viewports is erased (3 objects in all");
                Check.Contains("question: copies", question, "then 3 objects of Plan are copied to each of them");
                Check.Contains("question: per target", question, "Detail: erase 1, copy 3");
                Check.Contains("question: undo", question, "One U undoes the whole command. Go on?");
                CopyLayoutsPlan selected = CopyLayouts.Plan(paper, Choice("Plan", true, "Cover"), new HashSet<long> { 11 });
                Check.Contains("question: selected", CopyLayouts.Confirmation(selected), "then 1 selected object of Plan are copied");

                CopyLayoutsOutcome outcome = new CopyLayoutsOutcome { Source = "Plan" };
                outcome.Targets.Add(new TargetOutcome { Name = "Cover", Erased = 2, ErasedOnLockedLayers = 1, Copied = 3, KeptViewports = 1 });
                TargetOutcome detail = new TargetOutcome { Name = "Detail", Erased = 0, Copied = 3, KeptViewports = 1, KeptBoundaries = 1 };
                detail.Failed.Add("1F (LINE): eWasErased");
                outcome.Targets.Add(detail);
                outcome.Skipped.AddRange(plan.Skipped);
                List<string> lines = CopyLayouts.Summary(outcome);
                Check.Equal("summary head", "HVACCOPYTOLAYOUTS from Plan to 2 layouts: erased 2, copied 6, moved 0 viewports, page setup not copied.", lines[0]);
                Check.Equal("summary cover", "  Cover: erased 2 (1 on locked layers, which stay locked), copied 3; kept 1 viewport; no viewport moved; page setup not copied", lines[1]);
                Check.Equal("summary detail", "  Detail: erased 0, copied 3; kept 1 viewport and 1 clip boundary; no viewport moved; page setup not copied", lines[2]);
                Check.Equal("summary failed", "    not erased: 1F (LINE): eWasErased", lines[3]);
                Check.Contains("summary skipped", lines[4], "  skipped: 3 viewports of Plan: viewports are never copied");
                Check.Equal("summary lines", 6, lines.Count);
            });

            // The user's report 26/12 ("it erases the objects but copies nothing"): a source without objects must change nothing.
            Check.Case("copylayouts nothing to copy", () =>
            {
                List<LayoutContent> paper = Paper();
                CopyLayoutsPlan plan = CopyLayouts.Plan(paper, Choice("Plan", false, "Cover"), null);
                Check.Equal("source objects counted", 3, plan.SourceObjects);
                Check.Equal("source viewports counted", 3, plan.SourceViewports);
                Check.Equal("something to copy", null, CopyLayouts.NothingToCopy(plan));

                CopyLayoutsPlan empty = CopyLayouts.Plan(paper, Choice("Iso", false, "Cover", "Plan"), null);
                Check.Equal("empty source: nothing copied", 0, empty.Copy.Count);
                Check.Equal("empty source: the targets would be erased", 5, empty.TotalErase);
                Check.Equal("empty source text", "Nothing to copy: layout Iso is empty (viewports are never copied), so no layout was changed. "
                    + "Choose the layout that holds the frame and the objects as the source.", CopyLayouts.NothingToCopy(empty));

                List<LayoutContent> onlyViewports = CopyLayouts.PaperLayouts(new[] { Layout("A", 1, Vp(1), Vp(2), Boundary(3)), Layout("B", 2, Vp(4), Obj(5)) });
                CopyLayoutsPlan viewports = CopyLayouts.Plan(onlyViewports, Choice("A", false, "B"), null);
                Check.Contains("viewports only", CopyLayouts.NothingToCopy(viewports), "layout A has no objects other than its 2 viewports");
                List<LayoutContent> oneViewport = CopyLayouts.PaperLayouts(new[] { Layout("A", 1, Vp(1)), Layout("B", 2, Obj(5)) });
                Check.Contains("one viewport", CopyLayouts.NothingToCopy(CopyLayouts.Plan(oneViewport, Choice("A", false, "B"), null)),
                    "layout A has no objects other than its viewport (");

                // Only the selected objects: a selection that holds only a viewport of the source copies everything (not nothing).
                CopyLayoutsPlan selectedViewport = CopyLayouts.Plan(paper, Choice("Plan", true, "Cover"), new HashSet<long> { 2 });
                Check.Equal("selected viewport only: everything copied", "10,11,12", Keys(selectedViewport.Copy));
                Check.Equal("selected viewport only: something to copy", null, CopyLayouts.NothingToCopy(selectedViewport));

                CopyLayoutsOutcome notDone = new CopyLayoutsOutcome { Source = "Iso", NotDone = CopyLayouts.NothingToCopy(empty) };
                List<string> lines = CopyLayouts.Summary(notDone);
                Check.Equal("summary of nothing: one line", 1, lines.Count);
                Check.Contains("summary of nothing", lines[0], "HVACCOPYTOLAYOUTS: Nothing to copy: layout Iso is empty");

                Check.Equal("copy failed text", "only 7 of 9 objects could be copied to P2 (not copied: 1A (LINE), 1B (TEXT))",
                    CopyLayouts.CopyFailed("P2", 7, 9, new List<string> { "1A (LINE)", "1B (TEXT)" }));
                Check.Equal("copy failed without list", "only 0 of 1 object could be copied to P2", CopyLayouts.CopyFailed("P2", 0, 1, null));
                List<string> many = Enumerable.Range(1, 12).Select(i => i.ToString()).ToList();
                Check.Contains("copy failed: at most ten named", CopyLayouts.CopyFailed("P2", 0, 12, many), "(not copied: 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, ...)");
            });
        }
    }
}
