using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using HvacAiCadAddin.Bridge;

namespace BridgeCoreTests
{
    /// <summary>
    /// A bridge with the fake tools (FakeTools.cs), for contract tests of the Python client (docs/PHASE2_PLAN.md, step 4):
    ///
    ///   (tools: echo, slow, fail, needs_selection and cad_result)
    ///   BridgeCoreTests --fake-server [--pipe NAME] [--session-dir DIR] [--log-dir DIR] [--seconds N] [--paused]
    ///
    /// --pipe defaults to HvacAiCad-&lt;this pid&gt;; --session-dir writes &lt;pid&gt;.json there (removed at the end); --paused
    /// never takes requests (CAD busy, for busy tests). Prints "READY &lt;pipe path&gt;" when it listens and stops after N
    /// seconds (default 120), when stdin closes, or on a "quit" line.
    /// </summary>
    internal static class FakeServer
    {
        public static int Run(string[] args)
        {
            int pid = Process.GetCurrentProcess().Id;
            string pipe = BridgeProtocol.PipeName(pid);
            string sessionDir = null;
            string logDir = null;
            double seconds = 120;
            bool paused = false;
            for (int i = 1; i < args.Length; i++)
            {
                string value = i + 1 < args.Length ? args[i + 1] : null;
                switch (args[i])
                {
                    case "--pipe": pipe = value; i++; break;
                    case "--session-dir": sessionDir = value; i++; break;
                    case "--log-dir": logDir = value; i++; break;
                    case "--seconds": seconds = double.Parse(value, CultureInfo.InvariantCulture); i++; break;
                    case "--paused": paused = true; break;
                    default:
                        Console.Error.WriteLine("unknown option " + args[i]);
                        return 2;
                }
            }

            // The fake tools plus the real cad_result (an Immediate tool of the hub), for pending / cad_result tests.
            BridgeToolSpec[] table = FakeTools.Table().Concat(new[]
            {
                BridgeToolSpec.CreateImmediate<BridgeResultArgs>(BridgeToolNames.Result, (h, a) => BridgeTools.ResultData(h, a.Id),
                    BridgeTools.CheckResult)
            }).ToArray();
            BridgeHub hub = new BridgeHub(FakeTools.Hello, table, logDir == null ? null : new BridgeLog(logDir), null, pid);
            using (BridgePipeServer server = new BridgePipeServer(pipe, hub, diagnostics: m => Console.Error.WriteLine(m)))
            using (FakeDispatcher dispatcher = new FakeDispatcher(hub) { Paused = paused })
            {
                server.Start();
                if (sessionDir != null)
                    BridgeSessionFile.Write(sessionDir, BridgeSessionFile.Describe("FakeCAD", "0.0", pid, pipe, DateTime.UtcNow));
                Console.WriteLine("READY " + server.PipePath);
                Console.Out.Flush();

                ManualResetEvent quit = new ManualResetEvent(false);
                Thread input = new Thread(() =>
                {
                    try
                    {
                        string line;
                        while ((line = Console.ReadLine()) != null)
                        {
                            if (line.Trim() == "quit")
                                break;
                        }
                    }
                    catch (Exception)
                    {
                    }

                    quit.Set();
                }) { IsBackground = true };
                input.Start();
                quit.WaitOne(TimeSpan.FromSeconds(seconds));
                server.Stop();
                if (sessionDir != null)
                    BridgeSessionFile.Delete(sessionDir, pid);
            }

            return 0;
        }
    }
}
