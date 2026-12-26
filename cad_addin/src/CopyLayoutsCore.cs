using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace HvacAiCadAddin.Layouts
{
    // AutoCAD-free core of HVACCOPYTOLAYOUTS (docs/COPY_LAYOUTS_PLAN.md, approved 25/12): which paper space layouts are listed and
    // chosen by default, which objects of the source are copied and which objects of a target are erased (never a viewport, never a
    // viewport's clip boundary), the test-mode choice, the confirmation and the command-line summary. The CAD side describes every
    // object of a layout as a PaperItem (its handle, what it is) in the layout's draw order.
    // Alignment (the user's rule of 26/12): the copies keep the source's coordinates, and what a target keeps (its floating viewports and
    // their clip boundaries) is moved by "source mark - target mark". The mark is the insertion point of the largest block both layouts
    // have (the frame), else the lower left corner of the plot window when both plot by Window, else there is none (no move, flagged).

    public enum PaperItemKind
    {
        /// <summary>An ordinary object: copied from the source, erased on a target.</summary>
        Object,
        /// <summary>A Viewport entity, the layout's own paper space viewport included: never copied, never erased.</summary>
        Viewport,
        /// <summary>The non-rectangular clip boundary of a viewport of the same layout: never copied, never erased.</summary>
        ClipBoundary
    }

    public sealed class PaperItem
    {
        /// <summary>The handle of the object.</summary>
        public long Key;
        public PaperItemKind Kind;
        /// <summary>True when the object's layer is locked (it is erased all the same; the layer stays locked).</summary>
        public bool LockedLayer;
        /// <summary>The layout's own paper space viewport (number 1): it is never moved.</summary>
        public bool Overall;
    }

    /// <summary>A block reference of a layout, a candidate for the alignment mark: true block name, insertion point, transform and extents.</summary>
    public sealed class FrameBlock
    {
        public string Name;
        public double X, Y;
        public double ScaleX = 1, ScaleY = 1, ScaleZ = 1;
        /// <summary>Radians.</summary>
        public double Rotation;
        public double NormalX, NormalY, NormalZ = 1;
        /// <summary>Size of the reference's extents.</summary>
        public double Width, Height;
    }

    /// <summary>The plot window of a layout that plots by Window, in paper space coordinates.</summary>
    public sealed class PlotWindow
    {
        public double MinX, MinY, MaxX, MaxY;
    }

    /// <summary>How the kept viewports of a target are aligned with the source ("Align by" of the dialog).</summary>
    public enum LayoutAlign
    {
        /// <summary>Frame block, else plot window, else no move (flagged).</summary>
        Auto,
        Block,
        Window,
        /// <summary>No move.</summary>
        Keep
    }

    public enum LayoutMark
    {
        None,
        Block,
        Window,
        Keep
    }

    /// <summary>The mark of one target and the offset (source mark - target mark) by which its viewports are moved.</summary>
    public sealed class LayoutAlignment
    {
        public LayoutMark Mark;
        /// <summary>The block name when Mark is Block.</summary>
        public string Block;
        public double OffsetX, OffsetY;
        /// <summary>What the user must look at (yellow in the dialog): no mark, or the frame block and the plot window disagree; else null.</summary>
        public string Warning;
        /// <summary>Why a larger common block was not used ("A1-KT not used: 2 on P3"), else null.</summary>
        public string Note;

        public bool Moves
        {
            get { return Math.Abs(OffsetX) > CopyLayouts.NoMove || Math.Abs(OffsetY) > CopyLayouts.NoMove; }
        }
    }

    /// <summary>One layout of the drawing: name, tab order and, for a paper space layout, its objects in draw order (bottom first).</summary>
    public sealed class LayoutContent
    {
        public string Name;
        public int TabOrder;
        public bool IsModel;
        public List<PaperItem> Items = new List<PaperItem>();
        /// <summary>The block references of the layout (alignment marks).</summary>
        public List<FrameBlock> Blocks = new List<FrameBlock>();
        /// <summary>Null when the layout does not plot by Window, or its window is empty.</summary>
        public PlotWindow Window;
    }

    public sealed class CopyLayoutsChoice
    {
        public string Source;
        public List<string> Targets = new List<string>();
        /// <summary>Copy only the objects of the pickfirst selection (only possible when it lies on the source layout).</summary>
        public bool OnlySelected;
        public LayoutAlign Align = LayoutAlign.Auto;
        /// <summary>Copy the page setup of the source layout to every target.</summary>
        public bool PageSetup = true;
    }

    public sealed class TargetPlan
    {
        public string Name;
        /// <summary>The objects to erase, in draw order.</summary>
        public List<long> Erase = new List<long>();
        public int EraseOnLockedLayers;
        public int KeptViewports;
        public int KeptBoundaries;
        /// <summary>The kept viewports that are not the layout's own paper space viewport: moved by the alignment.</summary>
        public int FloatingViewports;
        public LayoutAlignment Alignment = new LayoutAlignment();

        public int MovedViewports
        {
            get { return Alignment.Moves ? FloatingViewports : 0; }
        }
    }

    public sealed class CopyLayoutsPlan
    {
        public string Source;
        public bool OnlySelected;
        public bool PageSetup;
        /// <summary>The source objects to copy, in the source's draw order (bottom first).</summary>
        public List<long> Copy = new List<long>();
        public int CopyOnLockedLayers;
        /// <summary>The source's objects that can be copied (not its viewports or clip boundaries), selected or not.</summary>
        public int SourceObjects;
        public int SourceViewports;
        /// <summary>Source objects left out, with the reason ("2 viewport(s) of P1: viewports are never copied").</summary>
        public List<string> Skipped = new List<string>();
        public List<TargetPlan> Targets = new List<TargetPlan>();

        public int TotalErase
        {
            get { return Targets.Sum(t => t.Erase.Count); }
        }
    }

    public sealed class TargetOutcome
    {
        public string Name;
        public int Erased;
        public int ErasedOnLockedLayers;
        public int Copied;
        public int KeptViewports;
        public int KeptBoundaries;
        public int MovedViewports;
        public LayoutAlignment Alignment = new LayoutAlignment();
        public bool PageSetupCopied;
        /// <summary>Kept viewports that are not where they should be after the command: "2A: ...".</summary>
        public List<string> Misplaced = new List<string>();
        /// <summary>Objects that could not be erased: "1A3 (Line): reason".</summary>
        public List<string> Failed = new List<string>();
    }

    public sealed class CopyLayoutsOutcome
    {
        public string Source;
        public List<TargetOutcome> Targets = new List<TargetOutcome>();
        public List<string> Skipped = new List<string>();
        /// <summary>Why the command changed nothing (nothing to copy), or null when it ran.</summary>
        public string NotDone;
    }

    public static class CopyLayouts
    {
        public const string TestVariable = "HVACAI_TEST_LAYOUTS";
        /// <summary>Test mode only: "erase" makes the command fail after its copies and erases, before the commit (nothing may change).</summary>
        public const string TestFailVariable = "HVACAI_TEST_LAYOUTS_FAIL";
        /// <summary>Offsets up to this are no move (rounding).</summary>
        internal const double NoMove = 1e-6;
        /// <summary>The frame block and the plot window disagree when their offsets differ by more than this (1 mm).</summary>
        public const double Disagreement = 1.0;

        /// <summary>The paper space layouts in tab order (the name breaks a tie); Model is never listed.</summary>
        public static List<LayoutContent> PaperLayouts(IEnumerable<LayoutContent> layouts)
        {
            return layouts.Where(l => l != null && !l.IsModel)
                .OrderBy(l => l.TabOrder)
                .ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>The layout of that name (layout names ignore case), or null.</summary>
        public static LayoutContent Find(IEnumerable<LayoutContent> paper, string name)
        {
            if (name == null)
                return null;
            return paper.FirstOrDefault(l => string.Equals(l.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The current layout when it is a paper space layout, otherwise the first one in tab order (null when there is none).</summary>
        public static string DefaultSource(IList<LayoutContent> paper, string currentLayout)
        {
            LayoutContent current = Find(paper, currentLayout);
            if (current != null)
                return current.Name;
            return paper.Count > 0 ? paper[0].Name : null;
        }

        /// <summary>Every paper space layout but the source, in tab order.</summary>
        public static List<string> DefaultTargets(IList<LayoutContent> paper, string source)
        {
            return paper.Where(l => !string.Equals(l.Name, source, StringComparison.OrdinalIgnoreCase)).Select(l => l.Name).ToList();
        }

        /// <summary>
        /// The objects of the pickfirst selection that lie on the source layout and can be copied (no viewport, no clip boundary).
        /// "Only the selected objects" is offered only when this is not empty and the source is the current layout.
        /// </summary>
        public static List<long> SelectedOnLayout(LayoutContent layout, ICollection<long> selected)
        {
            if (layout == null || selected == null || selected.Count == 0)
                return new List<long>();
            return layout.Items.Where(i => i.Kind == PaperItemKind.Object && selected.Contains(i.Key)).Select(i => i.Key).ToList();
        }

        /// <summary>Null when the choice can be carried out, otherwise why not.</summary>
        public static string Validate(IList<LayoutContent> paper, CopyLayoutsChoice choice)
        {
            if (choice == null || Find(paper, choice.Source) == null)
                return "The source layout " + Quote(choice == null ? null : choice.Source) + " is not a paper space layout of this drawing.";
            if (choice.Targets == null || choice.Targets.Count == 0)
                return "No target layout is ticked.";
            foreach (string target in choice.Targets)
            {
                if (Find(paper, target) == null)
                    return "The target layout " + Quote(target) + " is not a paper space layout of this drawing.";
                if (string.Equals(target.Trim(), choice.Source.Trim(), StringComparison.OrdinalIgnoreCase))
                    return "The source layout " + Quote(choice.Source) + " cannot be a target as well.";
            }

            if (choice.Targets.Select(t => t.Trim().ToUpperInvariant()).Distinct().Count() != choice.Targets.Count)
                return "A target layout is named twice.";
            return null;
        }

        /// <summary>
        /// What the command does: the source objects to copy (all of them, or only the selected ones when OnlySelected and the
        /// selection holds some), and per target the objects to erase. Viewports and clip boundaries are left out on both sides.
        /// The choice must be valid (Validate); targets follow the tab order.
        /// </summary>
        public static CopyLayoutsPlan Plan(IList<LayoutContent> paper, CopyLayoutsChoice choice, ICollection<long> selected)
        {
            LayoutContent source = Find(paper, choice.Source);
            CopyLayoutsPlan plan = new CopyLayoutsPlan { Source = source.Name, PageSetup = choice.PageSetup };
            List<long> chosen = choice.OnlySelected ? SelectedOnLayout(source, selected) : null;
            plan.OnlySelected = chosen != null && chosen.Count > 0;
            HashSet<long> only = plan.OnlySelected ? new HashSet<long>(chosen) : null;

            int viewports = 0, boundaries = 0, notSelected = 0;
            foreach (PaperItem item in source.Items)
            {
                if (item.Kind == PaperItemKind.Object)
                    plan.SourceObjects++;
                else if (item.Kind == PaperItemKind.Viewport)
                    plan.SourceViewports++;
                if (item.Kind == PaperItemKind.Viewport)
                {
                    if (only == null || (selected != null && selected.Contains(item.Key)))
                        viewports++;
                    continue;
                }

                if (item.Kind == PaperItemKind.ClipBoundary)
                {
                    if (only == null || (selected != null && selected.Contains(item.Key)))
                        boundaries++;
                    continue;
                }

                if (only != null && !only.Contains(item.Key))
                {
                    notSelected++;
                    continue;
                }

                plan.Copy.Add(item.Key);
                if (item.LockedLayer)
                    plan.CopyOnLockedLayers++;
            }

            if (viewports > 0)
                plan.Skipped.Add(Count(viewports, "viewport") + " of " + source.Name + ": viewports are never copied");
            if (boundaries > 0)
                plan.Skipped.Add(Count(boundaries, "viewport clip boundary", "viewport clip boundaries") + " of " + source.Name
                    + ": it belongs to its viewport, which is not copied");
            if (plan.OnlySelected && notSelected > 0)
                plan.Skipped.Add(Count(notSelected, "object") + " of " + source.Name + " not selected");
            if (plan.OnlySelected && selected != null)
            {
                HashSet<long> onSource = new HashSet<long>(source.Items.Select(i => i.Key));
                int elsewhere = selected.Count(k => !onSource.Contains(k));
                if (elsewhere > 0)
                    plan.Skipped.Add(Count(elsewhere, "selected object") + " not on " + source.Name + ": ignored");
            }

            HashSet<string> wanted = new HashSet<string>(choice.Targets.Select(t => t.Trim()), StringComparer.OrdinalIgnoreCase);
            foreach (LayoutContent layout in paper)
            {
                if (!wanted.Contains(layout.Name))
                    continue;
                TargetPlan target = new TargetPlan { Name = layout.Name, Alignment = Align(source, layout, choice.Align) };
                foreach (PaperItem item in layout.Items)
                {
                    if (item.Kind == PaperItemKind.Viewport)
                    {
                        target.KeptViewports++;
                        if (!item.Overall)
                            target.FloatingViewports++;
                    }
                    else if (item.Kind == PaperItemKind.ClipBoundary)
                        target.KeptBoundaries++;
                    else
                    {
                        target.Erase.Add(item.Key);
                        if (item.LockedLayer)
                            target.EraseOnLockedLayers++;
                    }
                }

                plan.Targets.Add(target);
            }

            return plan;
        }

        /// <summary>
        /// The mark of a target and the offset of its viewports, searched in the whole source layout. Auto: frame block, else plot window, else
        /// none. Flagged (Warning) without a mark, and when block and window give offsets more than 1 mm apart, whatever was chosen: a layout
        /// filled by the first version of the command has its frame at the source's place but its viewports and window still at the old one.
        /// </summary>
        public static LayoutAlignment Align(LayoutContent source, LayoutContent target, LayoutAlign by)
        {
            if (by == LayoutAlign.Keep)
                return new LayoutAlignment { Mark = LayoutMark.Keep };
            string note;
            LayoutAlignment block = BlockMark(source, target, out note);
            LayoutAlignment window = WindowMark(source, target);
            LayoutAlignment used = by == LayoutAlign.Block ? block : by == LayoutAlign.Window ? window : block ?? window;
            if (used == null)
            {
                string missing = by == LayoutAlign.Block ? "no frame block in common"
                    : by == LayoutAlign.Window ? "the two layouts do not both plot by Window"
                    : "no frame block in common and no plot window on both";
                return new LayoutAlignment { Mark = LayoutMark.None, Warning = "No mark: " + missing, Note = by == LayoutAlign.Window ? null : note };
            }

            used.Note = used.Mark == LayoutMark.Block || by == LayoutAlign.Auto ? note : null;
            if (block != null && window != null
                && (Math.Abs(block.OffsetX - window.OffsetX) > Disagreement || Math.Abs(block.OffsetY - window.OffsetY) > Disagreement))
                used.Warning = used.Mark == LayoutMark.Block
                    ? "but the plot window gives " + Offset(window) + ": check, or align by Plot window"
                    : "but the frame block " + block.Block + " gives " + Offset(block) + ": check";
            return used;
        }

        // The largest block (extents in the source) both layouts have exactly once with the same scale, rotation and normal; a larger common
        // block that is not clear is named in the note.
        private static LayoutAlignment BlockMark(LayoutContent source, LayoutContent target, out string note)
        {
            note = null;
            IEnumerable<IGrouping<string, FrameBlock>> groups = source.Blocks.GroupBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Max(b => b.Width * b.Height))
                .ThenByDescending(g => g.Max(b => b.Width + b.Height))
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
            foreach (IGrouping<string, FrameBlock> group in groups)
            {
                List<FrameBlock> there = target.Blocks.Where(b => string.Equals(b.Name, group.Key, StringComparison.OrdinalIgnoreCase)).ToList();
                if (there.Count == 0)
                    continue;
                FrameBlock from = group.First();
                string why = group.Count() > 1 ? group.Count().ToString(CultureInfo.InvariantCulture) + " on " + source.Name
                    : there.Count > 1 ? there.Count.ToString(CultureInfo.InvariantCulture) + " on " + target.Name
                    : SameTransform(from, there[0]) ? null : "other scale or rotation on " + target.Name;
                if (why == null)
                    return new LayoutAlignment { Mark = LayoutMark.Block, Block = from.Name, OffsetX = from.X - there[0].X, OffsetY = from.Y - there[0].Y };
                if (note == null)
                    note = group.Key + " not used: " + why;
            }

            return null;
        }

        private static bool SameTransform(FrameBlock a, FrameBlock b)
        {
            const double angle = 1e-4;
            double turn = Math.IEEERemainder(a.Rotation - b.Rotation, 2 * Math.PI);
            return SameScale(a.ScaleX, b.ScaleX) && SameScale(a.ScaleY, b.ScaleY) && SameScale(a.ScaleZ, b.ScaleZ) && Math.Abs(turn) <= angle
                && Math.Abs(a.NormalX - b.NormalX) <= angle && Math.Abs(a.NormalY - b.NormalY) <= angle && Math.Abs(a.NormalZ - b.NormalZ) <= angle;
        }

        private static bool SameScale(double a, double b)
        {
            return Math.Abs(a - b) <= 1e-4 * Math.Max(Math.Abs(a), Math.Abs(b));
        }

        private static LayoutAlignment WindowMark(LayoutContent source, LayoutContent target)
        {
            if (source.Window == null || target.Window == null)
                return null;
            return new LayoutAlignment
            {
                Mark = LayoutMark.Window,
                OffsetX = source.Window.MinX - target.Window.MinX,
                OffsetY = source.Window.MinY - target.Window.MinY
            };
        }

        private static string Offset(LayoutAlignment alignment)
        {
            return Number(alignment.OffsetX) + ", " + Number(alignment.OffsetY);
        }

        private static string Number(double value)
        {
            double rounded = Math.Round(value, 3);
            return (rounded == 0 ? 0 : rounded).ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static string MarkName(LayoutAlignment alignment)
        {
            return alignment.Mark == LayoutMark.Block ? "frame block " + alignment.Block : "plot window";
        }

        /// <summary>The mark and the move of a target for the dialog: "Frame block A1-KT, move viewports -1200, 0".</summary>
        public static string AlignmentText(LayoutAlignment alignment)
        {
            StringBuilder text = new StringBuilder();
            if (alignment.Mark == LayoutMark.Keep)
                return "Keep coordinates, no move";
            if (alignment.Mark == LayoutMark.None)
                text.Append(alignment.Warning).Append(", no move: check");
            else
            {
                string name = MarkName(alignment);
                text.Append(char.ToUpperInvariant(name[0])).Append(name.Substring(1)).Append(alignment.Moves ? ", move viewports " + Offset(alignment) : ", no move");
                if (alignment.Warning != null)
                    text.Append(", ").Append(alignment.Warning);
            }

            if (alignment.Note != null)
                text.Append(" (").Append(alignment.Note).Append(')');
            return text.ToString();
        }

        /// <summary>
        /// Null when the plan copies something; otherwise why the command must change nothing. Erasing the targets with nothing to copy
        /// would only empty them (the user's report 26/12: "it erases the objects but copies nothing"), so the dialog cannot be accepted and
        /// the command stops before it erases anything.
        /// </summary>
        public static string NothingToCopy(CopyLayoutsPlan plan)
        {
            if (plan == null || plan.Copy.Count > 0)
                return null;
            string what = plan.SourceViewports > 0
                ? "has no objects other than " + (plan.SourceViewports == 1 ? "its viewport" : "its " + Count(plan.SourceViewports, "viewport"))
                : "is empty";
            return "Nothing to copy: layout " + plan.Source + " " + what + " (viewports are never copied), so no layout was changed. "
                + "Choose the layout that holds the frame and the objects as the source.";
        }

        /// <summary>Why a copy to one target failed: fewer copies than objects. The command then changes nothing.</summary>
        public static string CopyFailed(string target, int copied, int wanted, IList<string> missing)
        {
            StringBuilder text = new StringBuilder("only ").Append(copied.ToString(CultureInfo.InvariantCulture)).Append(" of ")
                .Append(Count(wanted, "object")).Append(" could be copied to ").Append(target);
            if (missing != null && missing.Count > 0)
                text.Append(" (not copied: ").Append(string.Join(", ", missing.Take(10))).Append(missing.Count > 10 ? ", ..." : "").Append(')');
            return text.ToString();
        }

        /// <summary>The line of one target in the dialog and the confirmation: "P2: erase 5 (1 on locked layers), copy 7; keeps 2 viewports".</summary>
        public static string TargetLine(CopyLayoutsPlan plan, TargetPlan target)
        {
            StringBuilder text = new StringBuilder(target.Name).Append(": erase ").Append(target.Erase.Count.ToString(CultureInfo.InvariantCulture));
            if (target.EraseOnLockedLayers > 0)
                text.Append(" (").Append(target.EraseOnLockedLayers.ToString(CultureInfo.InvariantCulture)).Append(" on locked layers)");
            text.Append(", copy ").Append(plan.Copy.Count.ToString(CultureInfo.InvariantCulture));
            text.Append("; keeps ").Append(Count(target.KeptViewports, "viewport"));
            if (target.KeptBoundaries > 0)
                text.Append(" and ").Append(Count(target.KeptBoundaries, "clip boundary", "clip boundaries"));
            text.Append("; ").Append(AlignmentText(target.Alignment));
            return text.ToString();
        }

        /// <summary>The question the OK button asks before anything is changed.</summary>
        public static string Confirmation(CopyLayoutsPlan plan)
        {
            StringBuilder text = new StringBuilder();
            text.Append("On ").Append(Count(plan.Targets.Count, "layout")).Append(" EVERY object except the viewports is erased (")
                .Append(Count(plan.TotalErase, "object")).Append(" in all, locked, frozen and off layers included), then ")
                .Append(Count(plan.Copy.Count, plan.OnlySelected ? "selected object" : "object")).Append(" of ").Append(plan.Source)
                .Append(" are copied to each of them:\n\n");
            foreach (TargetPlan target in plan.Targets)
                text.Append(TargetLine(plan, target)).Append('\n');
            int flagged = plan.Targets.Count(t => t.Alignment.Warning != null);
            if (flagged > 0)
                text.Append("\nCHECK the alignment of ").Append(Count(flagged, "layout")).Append(" (yellow in the list).\n");
            text.Append(plan.PageSetup
                ? "\nThe page setup of " + plan.Source + " is copied to every one of them.\n"
                : "\nThe page setups are not changed.\n");
            text.Append("\nOne U undoes the whole command. Go on?");
            return text.ToString();
        }

        /// <summary>The command-line summary: one line per target, then the skipped objects with their reasons.</summary>
        public static List<string> Summary(CopyLayoutsOutcome outcome)
        {
            List<string> lines = new List<string>();
            if (outcome.NotDone != null)
            {
                lines.Add("HVACCOPYTOLAYOUTS: " + outcome.NotDone);
                return lines;
            }

            int erased = outcome.Targets.Sum(t => t.Erased), copied = outcome.Targets.Sum(t => t.Copied);
            lines.Add("HVACCOPYTOLAYOUTS from " + outcome.Source + " to " + Count(outcome.Targets.Count, "layout") + ": erased "
                + erased.ToString(CultureInfo.InvariantCulture) + ", copied " + copied.ToString(CultureInfo.InvariantCulture) + ", moved "
                + Count(outcome.Targets.Sum(t => t.MovedViewports), "viewport") + ", page setup "
                + (outcome.Targets.Any(t => t.PageSetupCopied) ? "copied" : "not copied") + ".");
            foreach (TargetOutcome target in outcome.Targets)
            {
                StringBuilder line = new StringBuilder("  ").Append(target.Name).Append(": erased ")
                    .Append(target.Erased.ToString(CultureInfo.InvariantCulture));
                if (target.ErasedOnLockedLayers > 0)
                    line.Append(" (").Append(target.ErasedOnLockedLayers.ToString(CultureInfo.InvariantCulture)).Append(" on locked layers, which stay locked)");
                line.Append(", copied ").Append(target.Copied.ToString(CultureInfo.InvariantCulture));
                line.Append("; kept ").Append(Count(target.KeptViewports, "viewport"));
                if (target.KeptBoundaries > 0)
                    line.Append(" and ").Append(Count(target.KeptBoundaries, "clip boundary", "clip boundaries"));
                if (target.MovedViewports > 0)
                    line.Append("; moved ").Append(Count(target.MovedViewports, "viewport")).Append(" by ").Append(Offset(target.Alignment))
                        .Append(" (").Append(MarkName(target.Alignment)).Append(')');
                else
                    line.Append("; no viewport moved");
                line.Append("; page setup ").Append(target.PageSetupCopied ? "copied" : "not copied");
                lines.Add(line.ToString());
                if (target.Alignment.Warning != null)
                    lines.Add("    check the alignment: " + AlignmentText(target.Alignment));
                foreach (string misplaced in target.Misplaced)
                    lines.Add("    viewport not at its place: " + misplaced);
                foreach (string failed in target.Failed)
                    lines.Add("    not erased: " + failed);
            }

            foreach (string skipped in outcome.Skipped)
                lines.Add("  skipped: " + skipped);
            if (outcome.Targets.Any(t => t.MovedViewports > 0))
                lines.Add("  The moved layouts now lie at the coordinates of " + outcome.Source + ": ZOOM Extents where a layout opens on an empty view.");
            return lines;
        }

        /// <summary>
        /// Test mode: HVACAI_TEST_LAYOUTS = "source=P1;targets=P2|P3;selected=no;align=window;setup=no" (every part optional: a missing part takes the
        /// dialog's default; align = auto, block, window or keep). Returns the choice, or null with an error.
        /// </summary>
        public static CopyLayoutsChoice ParseTestChoice(string text, IList<LayoutContent> paper, string currentLayout, out string error)
        {
            error = null;
            CopyLayoutsChoice choice = new CopyLayoutsChoice { OnlySelected = true };
            string targets = null;
            foreach (string part in (text ?? "").Split(';'))
            {
                if (part.Trim().Length == 0)
                    continue;
                int at = part.IndexOf('=');
                string key = at < 0 ? part.Trim() : part.Substring(0, at).Trim();
                string value = at < 0 ? "" : part.Substring(at + 1).Trim();
                if (string.Equals(key, "source", StringComparison.OrdinalIgnoreCase))
                    choice.Source = value;
                else if (string.Equals(key, "targets", StringComparison.OrdinalIgnoreCase))
                    targets = value;
                else if (string.Equals(key, "selected", StringComparison.OrdinalIgnoreCase))
                {
                    bool? flag = Flag(value);
                    if (flag == null)
                    {
                        error = "selected must be yes or no, not " + Quote(value);
                        return null;
                    }

                    choice.OnlySelected = flag.Value;
                }
                else if (string.Equals(key, "setup", StringComparison.OrdinalIgnoreCase))
                {
                    bool? flag = Flag(value);
                    if (flag == null)
                    {
                        error = "setup must be yes or no, not " + Quote(value);
                        return null;
                    }

                    choice.PageSetup = flag.Value;
                }
                else if (string.Equals(key, "align", StringComparison.OrdinalIgnoreCase))
                {
                    string name = Enum.GetNames(typeof(LayoutAlign)).FirstOrDefault(n => string.Equals(n, value, StringComparison.OrdinalIgnoreCase));
                    if (name == null)
                    {
                        error = "align must be auto, block, window or keep, not " + Quote(value);
                        return null;
                    }

                    choice.Align = (LayoutAlign)Enum.Parse(typeof(LayoutAlign), name);
                }
                else
                {
                    error = "unknown part " + Quote(part.Trim()) + " (source=, targets=, selected=, align=, setup=)";
                    return null;
                }
            }

            if (string.IsNullOrEmpty(choice.Source))
                choice.Source = DefaultSource(paper, currentLayout);
            LayoutContent source = Find(paper, choice.Source);
            if (source != null)
                choice.Source = source.Name;
            choice.Targets = targets == null
                ? DefaultTargets(paper, choice.Source)
                : targets.Split('|').Select(t => t.Trim()).Where(t => t.Length > 0)
                    .Select(t => { LayoutContent found = Find(paper, t); return found == null ? t : found.Name; }).ToList();
            error = Validate(paper, choice);
            return error == null ? choice : null;
        }

        private static bool? Flag(string value)
        {
            switch ((value ?? "").Trim().ToLowerInvariant())
            {
                case "yes":
                case "1":
                case "true":
                    return true;
                case "no":
                case "0":
                case "false":
                    return false;
                default:
                    return null;
            }
        }

        internal static string Count(int n, string one, string many = null)
        {
            return n.ToString(CultureInfo.InvariantCulture) + " " + (n == 1 ? one : many ?? one + "s");
        }

        private static string Quote(string text)
        {
            return "\"" + (text ?? "") + "\"";
        }
    }
}
