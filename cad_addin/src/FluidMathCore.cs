using System;

namespace HvacAiCadAddin.Sizing
{
    // AutoCAD-free fluid maths shared by the duct sizing (phase A1 of docs/SIZING_REVIEW_PLAN.md) and the
    // planned water sizing (phase B). SI units throughout: m3/s, m, Pa, kg/m3, m2/s.

    /// <summary>Density, kinematic viscosity and wall roughness of a fluid in a pipe or duct.</summary>
    public sealed class FluidProps
    {
        public FluidProps(string name, double density, double kinematicViscosity, double roughnessM)
        {
            Name = name;
            Density = density;
            KinematicViscosity = kinematicViscosity;
            RoughnessM = roughnessM;
        }

        public string Name { get; private set; }
        /// <summary>kg/m3.</summary>
        public double Density { get; private set; }
        /// <summary>m2/s.</summary>
        public double KinematicViscosity { get; private set; }
        /// <summary>Absolute roughness in metres.</summary>
        public double RoughnessM { get; private set; }

        /// <summary>Air in galvanised duct: rho 1.2, nu 1.5e-5, epsilon 0.09 mm (plan section 3.A).</summary>
        public static FluidProps Air { get { return new FluidProps("air", 1.2, 1.5e-5, 0.09e-3); } }

        /// <summary>Chilled water in steel pipe: rho 999.7, nu 1.307e-6 (10 C), epsilon 0.045 mm (plan section 3.B).</summary>
        public static FluidProps Water { get { return new FluidProps("water", 999.7, 1.307e-6, 0.045e-3); } }
    }

    public static class FluidMath
    {
        /// <summary>Darcy friction factor: 64/Re when laminar, else Colebrook solved by fixed-point iteration.</summary>
        public static double FrictionFactor(double reynolds, double relativeRoughness)
        {
            if (reynolds <= 0)
                return 0;
            if (reynolds < 2300)
                return 64.0 / reynolds;

            // 1/sqrt(f) = -2 log10(e/(3.7 D) + 2.51 / (Re sqrt(f)))
            double x = 1.0 / Math.Sqrt(0.02);
            for (int i = 0; i < 100; i++)
            {
                double next = -2.0 * Math.Log10(relativeRoughness / 3.7 + 2.51 * x / reynolds);
                bool done = Math.Abs(next - x) < 1e-12;
                x = next;
                if (done)
                    break;
            }

            return 1.0 / (x * x);
        }

        /// <summary>Huebscher equivalent circular diameter of a rectangular duct, in the unit of a and b.</summary>
        public static double EquivalentDiameter(double a, double b)
        {
            return 1.30 * Math.Pow(a * b, 0.625) / Math.Pow(a + b, 0.25);
        }

        /// <summary>Mean velocity (m/s) of a flow (m3/s) in a circle of this diameter (m).</summary>
        public static double CircleVelocity(double flowM3s, double diameterM)
        {
            return flowM3s / (Math.PI * diameterM * diameterM / 4.0);
        }

        /// <summary>Mean velocity (m/s) of a flow (m3/s) in a rectangle of a x b metres.</summary>
        public static double RectVelocity(double flowM3s, double aM, double bM)
        {
            return flowM3s / (aM * bM);
        }

        /// <summary>
        /// Darcy-Weisbach pressure drop per metre (Pa/m) of a flow in a circle of this (hydraulic) diameter in
        /// metres: f / D * rho v^2 / 2 with v = Q / (pi D^2 / 4). For a rectangular duct pass the Huebscher
        /// equivalent diameter, as the plan does (the friction velocity is that of the equivalent circle).
        /// </summary>
        public static double PressureGradient(double flowM3s, double diameterM, FluidProps fluid)
        {
            if (flowM3s <= 0 || diameterM <= 0)
                return 0;
            double v = CircleVelocity(flowM3s, diameterM);
            double reynolds = v * diameterM / fluid.KinematicViscosity;
            double f = FrictionFactor(reynolds, fluid.RoughnessM / diameterM);
            return f / diameterM * fluid.Density * v * v / 2.0;
        }

        /// <summary>Pressure drop per metre (Pa/m) of a flow in a rectangular duct of a x b millimetres.</summary>
        public static double RectPressureGradient(double flowM3s, double widthMm, double heightMm, FluidProps fluid)
        {
            return PressureGradient(flowM3s, EquivalentDiameter(widthMm, heightMm) / 1000.0, fluid);
        }
    }
}
