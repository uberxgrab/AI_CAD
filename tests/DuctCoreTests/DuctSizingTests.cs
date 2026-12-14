using System;
using System.Collections.Generic;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Sizing;

namespace DuctCoreTests
{
    /// <summary>
    /// Phase A1 of docs/SIZING_REVIEW_PLAN.md: FluidMathCore, FlowTreeCore, DuctSizingCore. The check values
    /// of the formulas are computed here from the formulas (not copied from the code); the size choices are
    /// checked as properties (limits met, nothing smaller meets them) against a brute-force search, plus a few
    /// sizes worked out by hand.
    /// </summary>
    internal static class DuctSizingTests
    {
        public static void Run()
        {
            AirFormulas();
            WaterFormulas();
            Colebrook();
            Grid();
            Presets();
            SizeByPreset();
            VelocityOnlyAnchors();
            HeightCapAndAspect();
            MonotoneInFlow();
            RoundSizes();
            FlowTrees();
            TreeSizing();
            Check.Case("dc check evaluation (phase E)", DuctCheck);
            Check.Case("dc terminal matching (phase E)", TerminalMatching);
        }

        // Phase E (HVACDUCTCHECK): the numbers worked out by hand / by an independent Darcy + Colebrook + Huebscher run
        // (500x400 at 3600 CMH: 5.00 m/s, 0.609 Pa/m, as in A1); the statuses follow from the preset's caps.
        private static DuctCheckInput Duct(DuctSize size, double? cmh, double lengthMm = 3000)
        {
            return new DuctCheckInput { Size = size, FlowCmh = cmh, LengthMm = lengthMm, Handle = "A1" };
        }

        private static void DuctCheck()
        {
            DuctSizingSettings supply = DuctSizingSettings.ForPreset(DuctPreset.Supply);   // 7 / 5 / 3 m/s, R 0.8 Pa/m
            List<DuctCheckRow> rows = DuctChecker.Check(new List<DuctCheckInput>
            {
                Duct(DuctSize.Rect(500, 400), 3600),
                Duct(DuctSize.Rect(400, 300), 3600),
                Duct(DuctSize.Rect(400, 300), 1500),
                Duct(DuctSize.Rect(300, 200), 1500),
                Duct(DuctSize.Rect(500, 400), null),
                Duct(DuctSize.Rect(500, 400), 0)
            }, supply);
            Check.Equal("rows", 6, rows.Count);

            Check.Equal("3600 CMH is the largest: Main", FlowRole.Main, rows[0].Role);
            Check.Near("500x400 v", 5.0, rows[0].Result.Velocity, 1e-6);
            Check.Near("500x400 Pa/m", 0.6086, rows[0].Result.PaPerM, 0.6086 * 0.01);
            Check.Equal("500x400 at 3600 CMH is ok", DuctCheckStatus.Ok, rows[0].Status);
            Check.Equal("no note when ok", "", rows[0].Note);

            Check.Near("400x300 v at 3600 CMH", 8.3333, rows[1].Result.Velocity, 1e-3);
            Check.Equal("8.33 m/s is over the 7 m/s main cap", DuctCheckStatus.Over, rows[1].Status);
            Check.Contains("note names the velocity", rows[1].Note, "velocity over the 7 m/s cap");
            Check.Contains("friction is over R too (2.16 Pa/m)", rows[1].Note, "friction over R 0.8");

            Check.Equal("1500 CMH is 41.7 % of the largest: Branch", FlowRole.Branch, rows[2].Role);
            Check.Near("400x300 v at 1500 CMH", 3.4722, rows[2].Result.Velocity, 1e-3);
            Check.Near("400x300 Pa/m at 1500 CMH", 0.426, rows[2].Result.PaPerM, 0.426 * 0.01);
            Check.Equal("3.47 m/s and 0.43 Pa/m are ok", DuctCheckStatus.Ok, rows[2].Status);
            Check.Near("300x200 v at 1500 CMH", 6.9444, rows[3].Result.Velocity, 1e-3);
            Check.Equal("6.94 m/s is over the 5 m/s branch cap", DuctCheckStatus.Over, rows[3].Status);
            Check.Contains("branch cap in the note", rows[3].Note, "velocity over the 5 m/s cap");

            Check.Equal("no airflow known", DuctCheckStatus.NoFlow, rows[4].Status);
            Check.Equal("zero airflow is no airflow", DuctCheckStatus.NoFlow, rows[5].Status);
            Check.Contains("line of an unknown flow", DuctChecker.Line(rows[4]), "- CMH  - m/s  - Pa/m  no flow");

            // A duct with exactly half of the largest flow is Main (>= MainShare).
            List<DuctCheckRow> half = DuctChecker.Check(new List<DuctCheckInput>
            {
                Duct(DuctSize.Rect(500, 400), 4000), Duct(DuctSize.Rect(400, 300), 2000)
            }, supply);
            Check.Equal("half of the largest flow is Main", FlowRole.Main, half[1].Role);

            // Friction: 500x400 at 4000 CMH is 5.56 m/s (under 90 % of 7) and 0.740 Pa/m (90 % of R is 0.72): warning;
            // at 4300 CMH it is 0.847 Pa/m, over R 0.8: over.
            DuctCheckRow near = DuctChecker.Check(new List<DuctCheckInput> { Duct(DuctSize.Rect(500, 400), 4000) }, supply)[0];
            Check.Near("4000 CMH Pa/m", 0.7401, near.Result.PaPerM, 0.7401 * 0.01);
            Check.Equal("0.74 Pa/m is near R", DuctCheckStatus.Warning, near.Status);
            Check.Contains("friction note", near.Note, "friction near R 0.8");
            DuctCheckRow over = DuctChecker.Check(new List<DuctCheckInput> { Duct(DuctSize.Rect(500, 400), 4300) }, supply)[0];
            Check.Near("4300 CMH Pa/m", 0.8467, over.Result.PaPerM, 0.8467 * 0.01);
            Check.Equal("0.85 Pa/m is over R", DuctCheckStatus.Over, over.Status);
            Check.Equal("only the friction note (velocity 5.97 m/s is under the cap)", "friction over R 0.8 Pa/m", over.Note);

            // Velocity-only presets: Emergency caps 20 / 15 / 15 m/s and no R. 13320 CMH in 500x400 is 18.5 m/s: near the 20 m/s cap.
            DuctSizingSettings emergency = DuctSizingSettings.ForPreset(DuctPreset.Emergency);
            DuctCheckRow velocityOnly = DuctChecker.Check(new List<DuctCheckInput> { Duct(DuctSize.Rect(500, 400), 13320) }, emergency)[0];
            Check.Near("18.5 m/s", 18.5, velocityOnly.Result.Velocity, 1e-6);
            Check.Equal("18.5 m/s is near the 20 m/s cap, its 7.2 Pa/m is not judged", DuctCheckStatus.Warning, velocityOnly.Status);
            Check.Equal("velocity note only", "velocity near the 20 m/s cap", velocityOnly.Note);
            Check.Equal("over 20 m/s", DuctCheckStatus.Over,
                DuctChecker.Check(new List<DuctCheckInput> { Duct(DuctSize.Rect(500, 400), 14500) }, emergency)[0].Status);

            // The aspect ratio only warns: 1000x150 (6.7) at 1000 CMH is slow (1.85 m/s, 0.19 Pa/m).
            DuctCheckRow flat = DuctChecker.Check(new List<DuctCheckInput> { Duct(DuctSize.Rect(1000, 150), 1000) }, supply)[0];
            Check.Equal("aspect ratio over 4 is a warning", DuctCheckStatus.Warning, flat.Status);
            Check.Contains("aspect note", flat.Note, "aspect ratio 6.7 over 4");

            // Round ducts: D400 at 3600 CMH is 7.96 m/s (over 7), D500 is 5.09 m/s and 0.541 Pa/m (ok).
            List<DuctCheckRow> round = DuctChecker.Check(new List<DuctCheckInput>
            {
                Duct(DuctSize.Round(400), 3600), Duct(DuctSize.Round(500), 3600)
            }, supply);
            Check.Near("D400 v", 7.9577, round[0].Result.Velocity, 1e-3);
            Check.Equal("D400 is over", DuctCheckStatus.Over, round[0].Status);
            Check.Near("D500 v", 5.093, round[1].Result.Velocity, 1e-3);
            Check.Near("D500 Pa/m", 0.5407, round[1].Result.PaPerM, 0.5407 * 0.01);
            Check.Equal("D500 is ok", DuctCheckStatus.Ok, round[1].Status);

            // The command line and the counts.
            Check.Equal("line", "500x400  3.0 m  3600 CMH  5.0 m/s  0.61 Pa/m  ok", DuctChecker.Line(rows[0]));
            Check.Equal("line with a note", "300x200  3.0 m  1500 CMH  6.9 m/s  2.37 Pa/m  OVER (velocity over the 5 m/s cap; friction over R 0.8 Pa/m)",
                DuctChecker.Line(rows[3]));
            Check.Equal("ok count", 2, DuctChecker.Count(rows, DuctCheckStatus.Ok));
            Check.Equal("over count", 2, DuctChecker.Count(rows, DuctCheckStatus.Over));
            Check.Equal("no flow count", 2, DuctChecker.Count(rows, DuctCheckStatus.NoFlow));
            Check.Equal("warning count", 0, DuctChecker.Count(rows, DuctCheckStatus.Warning));
            Check.Equal("status texts", "ok,warning,OVER,no flow", string.Join(",", new[]
            {
                DuctChecker.StatusText(DuctCheckStatus.Ok), DuctChecker.StatusText(DuctCheckStatus.Warning),
                DuctChecker.StatusText(DuctCheckStatus.Over), DuctChecker.StatusText(DuctCheckStatus.NoFlow)
            }));
        }

        // Phase E: the AI names terminals by position; the nearest terminal within the tolerance takes the value, one value per terminal.
        private static void TerminalMatching()
        {
            List<double[]> terminals = new List<double[]>
            {
                new[] { 0.0, 0.0 }, new[] { 3000.0, -3000.0 }, new[] { 6000.0, 4000.0 }
            };
            List<double[]> given = new List<double[]>
            {
                new[] { 3100.0, -2950.0 },     // 111.8 mm from terminal 1
                new[] { 6000.0, 4000.0 },      // exactly terminal 2
                new[] { 90000.0, 0.0 },        // nowhere near a terminal
                new[] { 3005.0, -3000.0 }      // 5 mm from terminal 1, which the first one takes only if it is farther
            };
            int[] result = TerminalMatch.Assign(terminals, given, 500);
            Check.Equal("the closest pair wins terminal 1", 1, result[3]);
            Check.Equal("the other point near terminal 1 is left over", -1, result[0]);
            Check.Equal("an exact point", 2, result[1]);
            Check.Equal("a point far from all", -1, result[2]);

            int[] empty = TerminalMatch.Assign(terminals, new List<double[]>(), 500);
            Check.Equal("nothing given", 0, empty.Length);
            Check.Equal("no terminals", -1, TerminalMatch.Assign(new List<double[]>(), given, 500)[0]);
            Check.Equal("tolerance is a limit", -1, TerminalMatch.Assign(terminals, new List<double[]> { new[] { 3000.0, -2400.0 } }, 500)[0]);
            Check.Equal("exactly on the tolerance counts", 1, TerminalMatch.Assign(terminals, new List<double[]> { new[] { 3000.0, -2500.0 } }, 500)[0]);
        }

        private static double Rel(double expected, double actual)
        {
            return Math.Abs(actual - expected) / expected;
        }

        private static void AirFormulas()
        {
            Check.Case("ds air formulas", () =>
            {
                // 1000 L/s in 500x400, epsilon 0.09 mm, rho 1.2, nu 1.5e-5.
                FluidProps air = FluidProps.Air;
                Check.Near("ds air rho", 1.2, air.Density);
                double q = 1.0;
                double v = FluidMath.RectVelocity(q, 0.5, 0.4);
                Check.Near("ds air v 5.00 m/s", 5.0, v, 0.005);
                double de = FluidMath.EquivalentDiameter(500, 400);
                Check.Near("ds air De 488.1 mm", 488.1, de, 0.1);
                double deM = de / 1000.0;
                double vEq = q / (Math.PI * deM * deM / 4.0);
                double re = vEq * deM / air.KinematicViscosity;
                double f = FluidMath.FrictionFactor(re, air.RoughnessM / deM);
                Check.True("ds air f 0.01734 within 2%", Rel(0.01734, f) < 0.02, f.ToString("R"));
                double dp = FluidMath.RectPressureGradient(q, 500, 400, air);
                Check.True("ds air 0.609 Pa/m within 2%", Rel(0.609, dp) < 0.02, dp.ToString("R"));
                Check.Near("ds air dp = f/De rho v^2/2", f / deM * air.Density * vEq * vEq / 2.0, dp, 1e-9);
                Check.Near("ds no flow, no drop", 0, FluidMath.RectPressureGradient(0, 500, 400, air));
            });
        }

        private static void WaterFormulas()
        {
            Check.Case("ds water formulas", () =>
            {
                // DN100, ID 102.4 mm, 30 m3/h, epsilon 0.045 mm, nu 1.307e-6, rho 999.7.
                FluidProps water = FluidProps.Water;
                Check.Near("ds water rho", 999.7, water.Density);
                Check.Near("ds water nu", 1.307e-6, water.KinematicViscosity, 1e-12);
                Check.Near("ds water eps", 0.045e-3, water.RoughnessM, 1e-12);
                double q = 30.0 / 3600.0;
                double d = 0.1024;
                double v = FluidMath.CircleVelocity(q, d);
                Check.True("ds water v 1.014 within 1%", Rel(1.014, v) < 0.01, v.ToString("R"));
                double re = v * d / water.KinematicViscosity;
                double f = FluidMath.FrictionFactor(re, water.RoughnessM / d);
                Check.True("ds water f 0.02076 within 1%", Rel(0.02076, f) < 0.01, f.ToString("R"));
                double dp = FluidMath.PressureGradient(q, d, water);
                Check.True("ds water 104 Pa/m within 2%", Rel(104.0, dp) < 0.02, dp.ToString("R"));
            });
        }

        private static void Colebrook()
        {
            Check.Case("ds colebrook", () =>
            {
                foreach (double re in new[] { 4000.0, 5.0e4, 2.0e5, 1.0e6, 1.0e7 })
                {
                    foreach (double rr in new[] { 1e-5, 1e-4, 1e-3, 1e-2 })
                    {
                        double f = FluidMath.FrictionFactor(re, rr);
                        double rhs = -2.0 * Math.Log10(rr / 3.7 + 2.51 / (re * Math.Sqrt(f)));
                        Check.Near("ds colebrook residual Re " + re + " e/D " + rr, 1.0 / Math.Sqrt(f), rhs, 1e-9);
                    }
                }

                Check.Near("ds laminar 64/Re", 64.0 / 1000.0, FluidMath.FrictionFactor(1000, 1e-3), 1e-12);
                Check.Near("ds Re 0", 0, FluidMath.FrictionFactor(0, 1e-3));
            });
        }

        private static void Grid()
        {
            Check.Case("ds step grid", () =>
            {
                Check.Near("ds stepup 1", 50, DuctSizer.StepUp(1));
                Check.Near("ds stepup 150", 150, DuctSizer.StepUp(150));
                Check.Near("ds stepup 151", 200, DuctSizer.StepUp(151));
                Check.Near("ds stepup 975", 1000, DuctSizer.StepUp(975));
                Check.Near("ds stepup 1000", 1000, DuctSizer.StepUp(1000));
                Check.Near("ds stepup 1001", 1100, DuctSizer.StepUp(1001));
                Check.Near("ds stepup 1100", 1100, DuctSizer.StepUp(1100));
                Check.Near("ds stepup 1650", 1700, DuctSizer.StepUp(1650));
                Check.Near("ds stepnext 150", 200, DuctSizer.StepNext(150));
                Check.Near("ds stepnext 950", 1000, DuctSizer.StepNext(950));
                Check.Near("ds stepnext 1000", 1100, DuctSizer.StepNext(1000));
                Check.Near("ds stepnext 1100", 1200, DuctSizer.StepNext(1100));
            });
        }

        private static void Presets()
        {
            Check.Case("ds presets", () =>
            {
                Check.Equal("ds SA", DuctPreset.Supply, DuctSizingSettings.PresetForSystem("SA").Value);
                Check.Equal("ds OA", DuctPreset.Supply, DuctSizingSettings.PresetForSystem("OA").Value);
                Check.Equal("ds MA", DuctPreset.Supply, DuctSizingSettings.PresetForSystem("ma").Value);
                Check.Equal("ds PA", DuctPreset.Supply, DuctSizingSettings.PresetForSystem("PA").Value);
                Check.Equal("ds RA", DuctPreset.Return, DuctSizingSettings.PresetForSystem("RA").Value);
                Check.Equal("ds EA", DuctPreset.Return, DuctSizingSettings.PresetForSystem("EA").Value);
                Check.Equal("ds TA", DuctPreset.Return, DuctSizingSettings.PresetForSystem("TA").Value);
                Check.Equal("ds KE", DuctPreset.Return, DuctSizingSettings.PresetForSystem(" KE ").Value);
                Check.Equal("ds SE", DuctPreset.Emergency, DuctSizingSettings.PresetForSystem("SE").Value);
                Check.Equal("ds PE", DuctPreset.Process, DuctSizingSettings.PresetForSystem("PE").Value);
                Check.True("ds unknown code", !DuctSizingSettings.PresetForSystem("XX").HasValue);
                Check.True("ds null code", !DuctSizingSettings.PresetForSystem(null).HasValue);

                DuctSizingSettings supply = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                Check.Near("ds supply R", 0.8, supply.FrictionPaPerM);
                Check.Near("ds supply main", 7, supply.MaxVelocityMain);
                Check.Near("ds supply branch", 5, supply.MaxVelocityBranch);
                Check.Near("ds supply end", 3, supply.MaxVelocityEnd);
                Check.True("ds supply uses friction", supply.UseFriction);
                DuctSizingSettings ret = DuctSizingSettings.ForPreset(DuctPreset.Return);
                Check.Near("ds return R", 0.65, ret.FrictionPaPerM);
                Check.Near("ds return main", 7, ret.MaxVelocityMain);
                DuctSizingSettings emergency = DuctSizingSettings.ForPreset(DuctPreset.Emergency);
                Check.Near("ds emergency main", 20, emergency.MaxVelocityMain);
                Check.Near("ds emergency branch", 15, emergency.MaxVelocityBranch);
                Check.Near("ds emergency end", 15, emergency.MaxVelocityEnd);
                Check.False("ds emergency velocity only", emergency.UseFriction);
                DuctSizingSettings process = DuctSizingSettings.ForPreset(DuctPreset.Process);
                Check.Near("ds process main", 10, process.MaxVelocityMain);
                Check.Near("ds process branch", 10, process.MaxVelocityBranch);
                Check.Near("ds process end", 10, process.MaxVelocityEnd);
                Check.False("ds process velocity only", process.UseFriction);
                Check.Near("ds defaults min size", 150, supply.MinSize);
                Check.Near("ds defaults aspect warn", 4, supply.AspectWarn);
                Check.True("ds defaults keep height", supply.KeepHeight);
                Check.True("ds defaults no max height", !supply.MaxHeight.HasValue);

                // Changing the preset on settings that were edited resets the caps and R but not the limits.
                supply.MaxHeight = 300;
                supply.ApplyPreset(DuctPreset.Emergency);
                Check.Near("ds apply keeps max height", 300, supply.MaxHeight.Value);
                Check.Near("ds apply sets caps", 20, supply.MaxVelocityMain);
            });
        }

        // Independent search: smallest area over a grid of heights and widths meeting the limits, among sizes
        // with aspect ratio <= 4 when there are any (otherwise among all: the aspect ratio only warns).
        private static double BruteMinArea(double q, double vmax, bool friction, double r, double? maxHeight,
            double minSize, bool squareOrWider)
        {
            double within = BruteMinArea(q, vmax, friction, r, maxHeight, minSize, squareOrWider, 4);
            return within < double.MaxValue ? within : BruteMinArea(q, vmax, friction, r, maxHeight, minSize, squareOrWider, double.MaxValue);
        }

        private static double BruteMinArea(double q, double vmax, bool friction, double r, double? maxHeight,
            double minSize, bool squareOrWider, double maxAspect)
        {
            double best = double.MaxValue;
            double limit = maxHeight ?? 2000;
            for (double h = minSize; h <= limit + 1e-9; h += h < 1000 ? 50 : 100)
            {
                for (double w = minSize; w <= 6000; w += w < 1000 ? 50 : 100)
                {
                    if (squareOrWider && w < h)
                        continue;
                    if (q / (w * h / 1.0e6) > vmax || w / h > maxAspect)
                        continue;
                    if (friction && FluidMath.RectPressureGradient(q, w, h, FluidProps.Air) > r)
                        continue;
                    best = Math.Min(best, w * h / 1.0e6);
                    break;
                }
            }

            return best;
        }

        private static void SizeByPreset()
        {
            Check.Case("ds size by preset", () =>
            {
                double[] flowsCmh = { 100, 300, 800, 1500, 3600, 7200, 15000, 36000, 72000 };
                foreach (DuctPreset preset in new[] { DuctPreset.Supply, DuctPreset.Return })
                {
                    foreach (FlowRole role in new[] { FlowRole.Main, FlowRole.Branch, FlowRole.End })
                    {
                        foreach (double cmh in flowsCmh)
                        {
                            DuctSizingSettings s = DuctSizingSettings.ForPreset(preset);
                            double q = cmh / 3600.0;
                            DuctSizeResult r = DuctSizer.SizeRect(q, role, s, 0, null);
                            string name = "ds " + preset + " " + role + " " + cmh + " CMH " + r.Width + "x" + r.Height;
                            Check.True(name + " v <= cap", r.Velocity <= s.MaxVelocityOf(role) + 1e-9, r.Velocity.ToString("R"));
                            Check.True(name + " dp <= R", r.PaPerM <= s.FrictionPaPerM + 1e-9, r.PaPerM.ToString("R"));
                            Check.True(name + " side >= 150", r.Width >= 150 && r.Height >= 150);
                            Check.True(name + " on grid", Math.Abs(DuctSizer.StepUp(r.Width) - r.Width) < 1e-9
                                && Math.Abs(DuctSizer.StepUp(r.Height) - r.Height) < 1e-9);
                            Check.True(name + " no flags", r.Flags == DuctSizeFlags.None, r.Flags.ToString());
                            double brute = BruteMinArea(q, s.MaxVelocityOf(role), true, s.FrictionPaPerM, null, 150, true);
                            Check.True(name + " area within 3% of the brute-force minimum",
                                r.AreaM2 <= brute * 1.03 + 1e-9 && r.AreaM2 >= brute - 1e-9,
                                r.AreaM2.ToString("R") + " vs " + brute.ToString("R"));
                        }
                    }
                }

                // The return preset (0.65 Pa/m) never gives a smaller duct than the supply preset (0.8) for a main.
                foreach (double cmh in flowsCmh)
                {
                    DuctSizeResult sup = DuctSizer.SizeRect(cmh / 3600.0, FlowRole.Main, DuctSizingSettings.ForPreset(DuctPreset.Supply), 0, null);
                    DuctSizeResult ret = DuctSizer.SizeRect(cmh / 3600.0, FlowRole.Main, DuctSizingSettings.ForPreset(DuctPreset.Return), 0, null);
                    Check.True("ds return >= supply " + cmh, ret.AreaM2 >= sup.AreaM2 * 0.97, ret.AreaM2 + " vs " + sup.AreaM2);
                }

                // A lower cap on the end role gives a duct at least as big as the main cap for the same flow.
                DuctSizingSettings sset = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                DuctSizeResult asMain = DuctSizer.SizeRect(1500 / 3600.0, FlowRole.Main, sset, 0, null);
                DuctSizeResult asEnd = DuctSizer.SizeRect(1500 / 3600.0, FlowRole.End, sset, 0, null);
                Check.True("ds end role cap 3 m/s needs the bigger duct", asEnd.AreaM2 > asMain.AreaM2);
            });
        }

        private static void VelocityOnlyAnchors()
        {
            Check.Case("ds velocity only presets", () =>
            {
                // Emergency main 20 m/s, 1000 L/s: area 0.05 m2 exactly -> 250x200 (hand-worked, the only grid size with that area).
                DuctSizingSettings se = DuctSizingSettings.ForPreset(DuctPreset.Emergency);
                DuctSizeResult a = DuctSizer.SizeRect(1.0, FlowRole.Main, se, 0, null);
                Check.Near("ds SE main width", 250, a.Width);
                Check.Near("ds SE main height", 200, a.Height);
                Check.Near("ds SE main v", 20, a.Velocity, 1e-9);
                Check.True("ds SE main no flags", a.Flags == DuctSizeFlags.None, a.Flags.ToString());

                // Emergency branch 15 m/s, 900 L/s: area 0.06 -> 300x200 (aspect 1.5) or 400x150 (2.67); 300x200 and 400x150 share
                // the area, the aspect ratio closer to 2:1 wins: ln(1.5/2) = -0.288, ln(2.667/2) = 0.288 -> tie, smaller area equal,
                // so only the width/height facts are checked, not which one.
                DuctSizeResult b = DuctSizer.SizeRect(0.9, FlowRole.Branch, se, 0, null);
                Check.Near("ds SE branch area 0.06", 0.06, b.AreaM2, 1e-9);
                Check.Near("ds SE branch v 15", 15, b.Velocity, 1e-9);

                // Process 10 m/s, 800 L/s: area 0.08 -> 400x200 (aspect exactly 2).
                DuctSizingSettings pe = DuctSizingSettings.ForPreset(DuctPreset.Process);
                DuctSizeResult c = DuctSizer.SizeRect(0.8, FlowRole.Main, pe, 0, null);
                Check.Near("ds PE width", 400, c.Width);
                Check.Near("ds PE height", 200, c.Height);
                Check.Near("ds PE v", 10, c.Velocity, 1e-9);
                // Every role is capped at 10 m/s in the process preset.
                foreach (FlowRole role in new[] { FlowRole.Main, FlowRole.Branch, FlowRole.End })
                {
                    DuctSizeResult x = DuctSizer.SizeRect(0.8, role, pe, 0, null);
                    Check.Near("ds PE " + role + " same size", 0.08, x.AreaM2, 1e-9);
                }

                // Velocity only: the friction is reported but never limits (emergency pressure drop is far over 0.8 Pa/m).
                Check.True("ds SE friction well above 0.8 Pa/m", a.PaPerM > 0.8, a.PaPerM.ToString("R"));
                Check.False("ds SE no friction flag", a.Has(DuctSizeFlags.FrictionOver));
                // Switching the friction on for the same preset makes the duct bigger and the drop meet R.
                se.UseFriction = true;
                DuctSizeResult d = DuctSizer.SizeRect(1.0, FlowRole.Main, se, 0, null);
                Check.True("ds SE with friction bigger", d.AreaM2 > a.AreaM2);
                Check.True("ds SE with friction dp <= R", d.PaPerM <= 0.8 + 1e-9);
            });
        }

        private static void HeightCapAndAspect()
        {
            Check.Case("ds height cap and aspect", () =>
            {
                double q = 10000 / 3600.0;
                DuctSizingSettings free = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                DuctSizeResult open = DuctSizer.SizeRect(q, FlowRole.Main, free, 0, null);
                Check.True("ds open aspect <= 4", open.Aspect <= 4 + 1e-9, open.Width + "x" + open.Height);
                Check.False("ds open no aspect flag", open.Has(DuctSizeFlags.AspectOver));
                Check.True("ds open uses a tall duct", open.Height > 300, open.Width + "x" + open.Height);

                foreach (double cap in new[] { 150.0, 200.0, 250.0, 300.0 })
                {
                    DuctSizingSettings s = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                    s.MaxHeight = cap;
                    DuctSizeResult r = DuctSizer.SizeRect(q, FlowRole.Main, s, 0, null);
                    string name = "ds cap " + cap + " " + r.Width + "x" + r.Height;
                    Check.True(name + " height never above the cap", r.Height <= cap + 1e-9);
                    Check.True(name + " v <= 7", r.Velocity <= 7 + 1e-9);
                    Check.True(name + " dp <= R", r.PaPerM <= 0.8 + 1e-9);
                    Check.True(name + " aspect over 4 only warns", r.Aspect > 4 && r.Has(DuctSizeFlags.AspectOver));
                    Check.True(name + " at the limit", r.Has(DuctSizeFlags.HeightAtLimit));
                    Check.False(name + " no velocity or friction flag", r.Has(DuctSizeFlags.VelocityOver) || r.Has(DuctSizeFlags.FrictionOver));
                    Check.False(name + " found a fit", r.Has(DuctSizeFlags.NoFit));
                    Check.True(name + " area is the brute-force minimum within the cap",
                        r.AreaM2 <= BruteMinArea(q, 7, true, 0.8, cap, 150, true) * 1.03 + 1e-9);

                    // The aspect warning limit changes only the flag, never the size.
                    DuctSizingSettings lax = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                    lax.MaxHeight = cap;
                    lax.AspectWarn = 100;
                    DuctSizeResult same = DuctSizer.SizeRect(q, FlowRole.Main, lax, 0, null);
                    Check.Near(name + " lax limit, same width", r.Width, same.Width);
                    Check.Near(name + " lax limit, same height", r.Height, same.Height);
                    Check.False(name + " lax limit, no flag", same.Has(DuctSizeFlags.AspectOver));
                }

                // A cap that leaves room for aspect <= 4 sizes does not flag.
                DuctSizingSettings roomy = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                roomy.MaxHeight = 1000;
                DuctSizeResult ok = DuctSizer.SizeRect(1500 / 3600.0, FlowRole.Main, roomy, 0, null);
                Check.True("ds roomy cap, no aspect flag", !ok.Has(DuctSizeFlags.AspectOver) && ok.Height <= 1000);

                // A width limit that cannot be met is reported, not hidden.
                DuctSizingSettings narrow = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                narrow.MaxHeight = 200;
                narrow.MaxWidth = 300;
                DuctSizeResult nofit = DuctSizer.SizeRect(q, FlowRole.Main, narrow, 0, null);
                Check.True("ds no fit flagged", nofit.Has(DuctSizeFlags.NoFit));
                Check.True("ds no fit keeps the limits", nofit.Height <= 200 && nofit.Width <= 300);
                Check.True("ds no fit shows the velocity", nofit.Has(DuctSizeFlags.VelocityOver));

                // Max width is a hard limit too.
                DuctSizingSettings wl = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                wl.MaxWidth = 600;
                DuctSizeResult wr = DuctSizer.SizeRect(3000 / 3600.0, FlowRole.Main, wl, 0, null);
                Check.True("ds max width respected", wr.Width <= 600 && !wr.Has(DuctSizeFlags.NoFit));
            });
        }

        private static void MonotoneInFlow()
        {
            Check.Case("ds area grows with flow", () =>
            {
                foreach (DuctPreset preset in new[] { DuctPreset.Supply, DuctPreset.Return, DuctPreset.Emergency, DuctPreset.Process })
                {
                    DuctSizingSettings s = DuctSizingSettings.ForPreset(preset);
                    for (double cmh = 100; cmh <= 100000; cmh *= 1.7)
                    {
                        DuctSizeResult one = DuctSizer.SizeRect(cmh / 3600.0, FlowRole.Main, s, 0, null);
                        DuctSizeResult two = DuctSizer.SizeRect(2 * cmh / 3600.0, FlowRole.Main, s, 0, null);
                        Check.True("ds " + preset + " double flow " + cmh + " area does not shrink", two.AreaM2 >= one.AreaM2 - 1e-12,
                            one.Width + "x" + one.Height + " -> " + two.Width + "x" + two.Height);
                    }
                }

                // A floor (the biggest child) is a minimum section, whatever the flow needs.
                DuctSizingSettings f = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                DuctSizeResult floored = DuctSizer.SizeRect(300 / 3600.0, FlowRole.Main, f, 0.3, null);
                Check.True("ds floor respected", floored.AreaM2 >= 0.3 - 1e-12);
            });
        }

        private static void RoundSizes()
        {
            Check.Case("ds round sizes", () =>
            {
                // The series (user decision 14/12): 100 to 1250 in 50 mm steps, nothing else.
                Check.Equal("ds round series count", 24, DuctSizer.RoundSeries.Length);
                Check.Near("ds round series smallest", 100, DuctSizer.RoundSeries[0]);
                Check.Near("ds round series largest", 1250, DuctSizer.RoundSeries[DuctSizer.RoundSeries.Length - 1]);
                for (int i = 0; i < DuctSizer.RoundSeries.Length; i++)
                {
                    Check.Near("ds round series step " + i, 100 + 50 * i, DuctSizer.RoundSeries[i]);
                    Check.True("ds round series multiple of 50 " + i, Math.Abs(DuctSizer.RoundSeries[i] % 50) < 1e-9);
                }

                DuctSizingSettings s = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                s.Round = true;
                Check.Near("ds round 600 CMH end is D300 (no D315 any more)", 300,
                    DuctSizer.SizeRound(600 / 3600.0, FlowRole.End, s, 0).Width);
                foreach (double cmh in new[] { 100.0, 500.0, 1500.0, 5000.0, 20000.0 })
                {
                    double q = cmh / 3600.0;
                    DuctSizeResult r = DuctSizer.SizeRound(q, FlowRole.Main, s, 0);
                    string name = "ds round " + cmh + " CMH D" + r.Width;
                    Check.True(name + " is a series size", Array.IndexOf(DuctSizer.RoundSeries, r.Width) >= 0);
                    Check.True(name + " v <= 7", r.Velocity <= 7 + 1e-9);
                    Check.True(name + " dp <= R", r.PaPerM <= 0.8 + 1e-9);
                    int index = Array.IndexOf(DuctSizer.RoundSeries, r.Width);
                    if (index > 0)
                    {
                        double smaller = DuctSizer.RoundSeries[index - 1] / 1000.0;
                        bool smallerFits = FluidMath.CircleVelocity(q, smaller) <= 7
                            && FluidMath.PressureGradient(q, smaller, FluidProps.Air) <= 0.8;
                        Check.False(name + " the next smaller size does not fit", smallerFits);
                    }
                }
            });
        }

        private static IList<KeyValuePair<int, int>> Edges(params int[] pairs)
        {
            List<KeyValuePair<int, int>> list = new List<KeyValuePair<int, int>>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
                list.Add(new KeyValuePair<int, int>(pairs[i], pairs[i + 1]));
            return list;
        }

        private static void FlowTrees()
        {
            Check.Case("ds flow tree sums", () =>
            {
                //        0 (fan)
                //       / \
                //      1   2 (800)
                //     / \
                //    3   4        3: 1000, 4: 500 CMH
                FlowTree tree = FlowTree.Build(5, Edges(0, 1, 0, 2, 1, 3, 1, 4), 0);
                tree.SetDemand(3, 1000);
                tree.SetDemand(4, 500);
                tree.SetDemand(2, 800);
                tree.Accumulate(0.5);
                Check.Near("ds tree flow 3", 1000, tree[3].Flow);
                Check.Near("ds tree flow 4", 500, tree[4].Flow);
                Check.Near("ds tree flow 1", 1500, tree[1].Flow);
                Check.Near("ds tree flow 2", 800, tree[2].Flow);
                Check.Near("ds tree root = sum of the leaves", 2300, tree.RootFlow);
                Check.Near("ds tree terminal total", 2300, tree.TerminalTotal);
                Check.True("ds tree no loops", tree.Loops.Count == 0);
                Check.True("ds tree nothing unreached", tree.Unreached.Count == 0);
                Check.True("ds tree nothing missing", tree.MissingLeaves.Count == 0);
                Check.Equal("ds tree parent of 3", 1, tree[3].Parent);
                Check.Equal("ds tree depth of 4", 2, tree[4].Depth);
                Check.Equal("ds tree order starts at the root", 0, tree.Order[0]);
                // Roles: 50% of 2300 = 1150.
                Check.Equal("ds tree role 1 main", FlowRole.Main, tree[1].Role);
                Check.Equal("ds tree role 2 end", FlowRole.End, tree[2].Role);
                Check.Equal("ds tree role 3 end", FlowRole.End, tree[3].Role);
                Check.Equal("ds tree role 4 end", FlowRole.End, tree[4].Role);

                // A deeper branch that is not a leaf: role Branch.
                FlowTree deep = FlowTree.Build(5, Edges(0, 1, 1, 2, 1, 3, 3, 4), 0);
                deep.SetDemand(2, 3000);
                deep.SetDemand(4, 500);
                deep.Accumulate(0.5);
                Check.Equal("ds deep role of 3 is a branch", FlowRole.Branch, deep[3].Role);
                Check.Equal("ds deep role of 2 is main", FlowRole.Main, deep[2].Role);
                Check.Equal("ds deep role of 4 is an end", FlowRole.End, deep[4].Role);
            });

            Check.Case("ds flow tree loops, parts, missing data", () =>
            {
                // 0-1, 1-2, 2-0 closes a loop; 3 has no data; 4-5 is a separate part.
                FlowTree tree = FlowTree.Build(6, Edges(0, 1, 1, 2, 2, 0, 1, 3, 4, 5), 0);
                tree.SetDemand(2, 600);
                tree.Accumulate(0.5);
                Check.Equal("ds one loop", 1, tree.Loops.Count);
                Check.True("ds loop edge is one of the cycle", tree.Loops[0] == 2 || tree.Loops[0] == 1);
                Check.Equal("ds two unreached", 2, tree.Unreached.Count);
                Check.True("ds unreached are 4 and 5", tree.Unreached.Contains(4) && tree.Unreached.Contains(5));
                Check.Equal("ds one missing leaf", 1, tree.MissingLeaves.Count);
                Check.Equal("ds missing leaf is 3", 3, tree.MissingLeaves[0]);
                Check.Near("ds root flow ignores the missing leaf", 600, tree.RootFlow);

                // A node joined to itself and a doubled edge are loops.
                FlowTree dup = FlowTree.Build(2, Edges(0, 1, 0, 1, 1, 1), 0);
                Check.Equal("ds doubled edge and self edge", 2, dup.Loops.Count);
            });
        }

        private static void TreeSizing()
        {
            Check.Case("ds tree sizing", () =>
            {
                //   0 -- 1 (main) -- 2 (branch) -- 4 (end, 1200)
                //         \                \-- 5 (end, 600)
                //          3 (end, 2400)
                FlowTree tree = FlowTree.Build(6, Edges(0, 1, 1, 2, 1, 3, 2, 4, 2, 5), 0);
                tree.SetDemand(3, 2400);
                tree.SetDemand(4, 1200);
                tree.SetDemand(5, 600);
                tree.Accumulate(0.5);

                DuctSizingSettings s = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                DuctSizeResult[] sizes = DuctSizer.SizeTree(tree, s);
                Check.True("ds root has no segment", sizes[0] == null);
                for (int id = 1; id < 6; id++)
                {
                    DuctSizeResult r = sizes[id];
                    string name = "ds tree node " + id + " " + r.Width + "x" + r.Height;
                    Check.True(name + " sized", r != null);
                    Check.Near(name + " flow m3/s", tree[id].Flow / 3600.0, r.FlowM3s, 1e-12);
                    Check.Equal(name + " role", tree[id].Role, r.Role);
                    Check.True(name + " v <= cap of the role", r.Velocity <= s.MaxVelocityOf(r.Role) + 1e-9);
                    Check.True(name + " dp <= R", r.PaPerM <= s.FrictionPaPerM + 1e-9);
                    if (tree[id].Parent > 0)
                        Check.True(name + " not bigger than its parent",
                            r.AreaM2 <= sizes[tree[id].Parent].AreaM2 + 1e-12);
                    foreach (int child in tree[id].Children)
                        Check.True(name + " not smaller than child " + child, r.AreaM2 >= sizes[child].AreaM2 - 1e-12);
                }

                // Root flow 4200: node 1 (4200) and node 3 (2400 >= 2100) are mains, node 2 (1800) a branch, 4 and 5 ends.
                Check.Equal("ds tree role 1", FlowRole.Main, tree[1].Role);
                Check.Equal("ds tree role 3", FlowRole.Main, tree[3].Role);
                Check.Equal("ds tree role 2", FlowRole.Branch, tree[2].Role);
                Check.Equal("ds tree role 4", FlowRole.End, tree[4].Role);
                Check.True("ds tree main 3 needs >= Q/7", sizes[3].AreaM2 >= 2400 / 3600.0 / 7.0 - 1e-9);
                Check.True("ds tree end 4 needs >= Q/3", sizes[4].AreaM2 >= 1200 / 3600.0 / 3.0 - 1e-9);
                Check.True("ds tree branch 2 needs >= Q/5", sizes[2].AreaM2 >= 1800 / 3600.0 / 5.0 - 1e-9);

                // Keep height: the children take the height of the main when the width works.
                DuctSizeResult mainSize = sizes[1];
                foreach (int id in new[] { 2, 3 })
                {
                    bool kept = Math.Abs(sizes[id].Height - mainSize.Height) < 1e-9;
                    DuctSizingSettings freeSettings = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                    freeSettings.KeepHeight = false;
                    DuctSizeResult[] freeSizes = DuctSizer.SizeTree(tree, freeSettings);
                    Check.True("ds keep height of " + id + ": kept, or the free choice (" + sizes[id].Width + "x" + sizes[id].Height + ")",
                        kept || (Math.Abs(sizes[id].Width - freeSizes[id].Width) < 1e-9 && Math.Abs(sizes[id].Height - freeSizes[id].Height) < 1e-9));
                    Check.True("ds keep height of " + id + " costs at most the slack",
                        sizes[id].AreaM2 <= freeSizes[id].AreaM2 * s.KeepHeightAreaSlack + 1e-12);
                }

                // A cap on the height holds for every segment of the tree.
                DuctSizingSettings capped = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                capped.MaxHeight = 250;
                DuctSizeResult[] cappedSizes = DuctSizer.SizeTree(tree, capped);
                for (int id = 1; id < 6; id++)
                    Check.True("ds capped tree node " + id + " height", cappedSizes[id].Height <= 250 + 1e-9);

                // Missing data: a leaf without demand is sized at the smallest duct and flagged.
                FlowTree gap = FlowTree.Build(3, Edges(0, 1, 1, 2), 0);
                gap.SetDemand(1, 0);
                gap.Accumulate(0.5);
                DuctSizeResult[] gapSizes = DuctSizer.SizeTree(gap, s);
                Check.True("ds no flow flagged", gapSizes[2].Has(DuctSizeFlags.NoFlow));
                Check.Near("ds no flow smallest width", 150, gapSizes[2].Width);

                // Round tree.
                DuctSizingSettings round = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                round.Round = true;
                DuctSizeResult[] roundSizes = DuctSizer.SizeTree(tree, round);
                Check.True("ds round tree is round", roundSizes[1].IsRound && roundSizes[4].IsRound);
                Check.True("ds round tree parent not smaller", roundSizes[2].Width >= roundSizes[4].Width);
            });
        }
    }
}
