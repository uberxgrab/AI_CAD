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

        internal static void Run()
        {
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
                Check.Equal("target line", "Cover: erase 2 (1 on locked layers), copy 3; keeps 1 viewport", CopyLayouts.TargetLine(plan, plan.Targets[0]));
                Check.Equal("target line with boundary", "Detail: erase 1, copy 3; keeps 1 viewport and 1 clip boundary", CopyLayouts.TargetLine(plan, plan.Targets[1]));
                Check.Equal("target line empty", "Iso: erase 0, copy 3; keeps 0 viewports", CopyLayouts.TargetLine(plan, plan.Targets[2]));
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
                Check.Equal("summary head", "HVACCOPYTOLAYOUTS from Plan to 2 layouts: erased 2, copied 6.", lines[0]);
                Check.Equal("summary cover", "  Cover: erased 2 (1 on locked layers, which stay locked), copied 3; kept 1 viewport", lines[1]);
                Check.Equal("summary detail", "  Detail: erased 0, copied 3; kept 1 viewport and 1 clip boundary", lines[2]);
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
