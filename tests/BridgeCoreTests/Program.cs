using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using PipeCoreTests;

namespace BridgeCoreTests
{
    /// <summary>
    /// Exit code 0 means every check passed under en-US, vi-VN and tr-TR.
    /// "--fake-server [options]" runs a bridge with fake tools instead (see FakeServer.cs).
    /// </summary>
    internal static class Program
    {
        // vi-VN uses a decimal comma, tr-TR has the dotted and dotless I casing trap.
        private static readonly string[] Cultures = { "en-US", "vi-VN", "tr-TR" };

        private static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            if (args.Length > 0 && args[0] == "--fake-server")
                return FakeServer.Run(args);

            string scratch = Path.Combine(Path.GetTempPath(), "BridgeCoreTests", "run-" + System.Diagnostics.Process.GetCurrentProcess().Id);
            CultureInfo originalCulture = Thread.CurrentThread.CurrentCulture;
            try
            {
                foreach (string culture in Cultures)
                {
                    Thread.CurrentThread.CurrentCulture = new CultureInfo(culture);
                    Thread.CurrentThread.CurrentUICulture = new CultureInfo(culture);
                    Check.Scope = culture;
                    int passedBefore = Check.Passed;
                    int failedBefore = Check.Failed;

                    string folder = Path.Combine(scratch, culture);
                    ProtocolTests.Run(folder);
                    PipeTests.Run(folder);
                    ReadToolTests.Run(folder);
                    ProposalArgsTests.Run(folder);
                    Step6ArgsTests.Run();

                    Console.WriteLine("-- {0}: {1} passed, {2} failed", culture,
                        Check.Passed - passedBefore, Check.Failed - failedBefore);
                }
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = originalCulture;
                try
                {
                    if (Directory.Exists(scratch))
                        Directory.Delete(scratch, true);
                }
                catch (IOException)
                {
                }
            }

            Console.WriteLine("TOTAL: {0} passed, {1} failed", Check.Passed, Check.Failed);
            return Check.Failed == 0 ? 0 : 1;
        }
    }
}
