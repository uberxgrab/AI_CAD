using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using HvacAiCadAddin.Bridge;
using PipeCoreTests;

namespace BridgeCoreTests
{
    /// <summary>The per-user ACL and real named-pipe round trips inside this process.</summary>
    internal static class PipeTests
    {
        private static int counter;

        public static void Run(string scratch)
        {
            Check.Case("pipe ACL", Acl);
            Check.Case("pipe round trip", () => RoundTrip(Path.Combine(scratch, "pipe-log")));
            Check.Case("pipe slow reader", SlowReader);
        }

        internal static string UniqueName()
        {
            return "HvacAiCadTest-" + Process.GetCurrentProcess().Id + "-" + Interlocked.Increment(ref counter);
        }

        private static void Acl()
        {
            SecurityIdentifier user;
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                user = identity.User;
            SecurityIdentifier network = new SecurityIdentifier("S-1-5-2");

            PipeSecurity security = BridgePipeServer.CreateSecurity();
            Check.True("DACL protected (nothing inherited)", security.AreAccessRulesProtected);
            CheckRules("CreateSecurity", security.GetAccessRules(true, true, typeof(SecurityIdentifier)), user, network);

            // The DACL as Windows stores it on a live pipe instance.
            string name = UniqueName();
            using (NamedPipeServerStream server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 1024, 1024, BridgePipeServer.CreateSecurity()))
            {
                PipeSecurity live = server.GetAccessControl();
                CheckRules("live pipe", live.GetAccessRules(true, true, typeof(SecurityIdentifier)), user, network);
                using (NamedPipeClientStream client = new NamedPipeClientStream(".", name, PipeDirection.InOut))
                {
                    client.Connect(2000);
                    Check.True("the current user can connect", client.IsConnected);
                }
            }
        }

        private static void CheckRules(string label, AuthorizationRuleCollection rules, SecurityIdentifier user, SecurityIdentifier network)
        {
            PipeAccessRule[] all = rules.Cast<PipeAccessRule>().ToArray();
            PipeAccessRule[] allows = all.Where(r => r.AccessControlType == AccessControlType.Allow).ToArray();
            PipeAccessRule[] denies = all.Where(r => r.AccessControlType == AccessControlType.Deny).ToArray();
            Check.Equal(label + ": one allow entry", 1, allows.Length);
            Check.Equal(label + ": allow is the current user", user.Value, allows.Length == 1 ? allows[0].IdentityReference.Value : null);
            Check.True(label + ": user has full control",
                allows.Length == 1 && (allows[0].PipeAccessRights & PipeAccessRights.FullControl) == PipeAccessRights.FullControl);
            Check.Equal(label + ": one deny entry", 1, denies.Length);
            Check.Equal(label + ": deny is NETWORK", network.Value, denies.Length == 1 ? denies[0].IdentityReference.Value : null);
            Check.False(label + ": no Everyone", all.Any(r => r.IdentityReference.Value == "S-1-1-0"));
            Check.False(label + ": no Anonymous", all.Any(r => r.IdentityReference.Value == "S-1-5-7"));
            Check.False(label + ": nothing inherited", all.Any(r => r.IsInherited));
        }

        private static void RoundTrip(string logFolder)
        {
            if (Directory.Exists(logFolder))
                Directory.Delete(logFolder, true);
            string name = UniqueName();
            BridgeHub hub = new BridgeHub(FakeTools.Hello, FakeTools.Table(), new BridgeLog(logFolder), null, Process.GetCurrentProcess().Id);
            BridgePipeServer server = new BridgePipeServer(name, hub, housekeepingMs: 100);
            Check.Equal("pipe path", @"\\.\pipe\" + name, server.PipePath);
            server.Start();
            FakeDispatcher dispatcher = new FakeDispatcher(hub);
            try
            {
                Check.True("running", server.IsRunning);
                Check.True("Start twice throws", ProtocolTests.Throws<InvalidOperationException>(server.Start));
                using (BridgePipeServer second = new BridgePipeServer(name, hub))
                    Check.True("a second server on the same name fails", ThrowsAny(second.Start));

                using (TestClient a = new TestClient(name))
                {
                    a.Send("{\"v\":1,\"type\":\"hello\"}");
                    Reply hello = a.ReadReply();
                    Check.Equal("hello over the pipe", "hello", hello == null ? null : hello.Type);
                    Check.Equal("hello pid", (int?)Process.GetCurrentProcess().Id, hello == null ? null : hello.Pid);

                    a.Send(ProtocolTests.Request("p1", "echo", "{\"text\":\"Phòng ngủ 1\"}"));
                    Reply ack = a.ReadReply();
                    Check.Equal("ack over the pipe", "ack", ack == null ? null : ack.Type);
                    string result = a.Read();
                    Check.Equal("result over the pipe", "{\"tool\":\"echo\",\"args\":{\"text\":\"Phòng ngủ 1\"}}", ProtocolTests.Data(result));

                    a.Send("this is not json");
                    Check.Equal("malformed line -> bad_request", "bad_request", Code(a.ReadReply()));
                    a.SendBytes(new byte[] { (byte)'{', 0xFF, (byte)'}', (byte)'\n' });
                    Check.Equal("invalid UTF-8 -> bad_request", "bad_request", Code(a.ReadReply()));
                    byte[] huge = new byte[BridgeProtocol.MaxLineBytes + 10];
                    for (int i = 0; i < huge.Length; i++)
                        huge[i] = (byte)'a';
                    huge[huge.Length - 1] = (byte)'\n';
                    a.SendBytes(huge);
                    Reply oversized = a.ReadReply(10000);
                    Check.Equal("oversized line -> bad_request", "bad_request", Code(oversized));
                    Check.Contains("oversized message", oversized == null ? null : oversized.Message, "larger than");
                    a.Send(ProtocolTests.Request("p2", "echo", null));
                    Check.Equal("connection usable after bad lines", "ack", Type(a.ReadReply()));
                    Check.Equal("then its result", "result", Type(a.ReadReply()));

                    a.Send(ProtocolTests.Request("p3", "slow", "{\"ms\":300,\"answer\":\"no\"}"));
                    Check.Equal("slow: ack", "ack", Type(a.ReadReply()));
                    Reply progress = a.ReadReply();
                    Check.Equal("slow: progress", "waiting_yes_no", progress == null ? null : progress.Stage);
                    string slow = a.Read();
                    Check.Equal("slow: No is a result", "{\"answer\":\"no\"}", ProtocolTests.Data(slow));

                    a.Send(ProtocolTests.Request("p4", "needs_selection", null));
                    Check.Equal("needs_selection: ack", "ack", Type(a.ReadReply()));
                    Check.Equal("needs_selection: nothing_selected", "nothing_selected", Code(a.ReadReply()));

                    using (TestClient b = new TestClient(name))
                    {
                        b.Send("{\"v\":1,\"type\":\"hello\"}");
                        Check.Equal("second connection", "hello", Type(b.ReadReply()));
                        Check.Equal("two connections", 2, server.ConnectionCount);
                        Check.True("a third connection waits (two instances)", ThrowsTimeout(name));

                        // CAD busy: nothing is taken from the queue; housekeeping ends the request with busy.
                        dispatcher.Paused = true;
                        Stopwatch watch = Stopwatch.StartNew();
                        b.Send(ProtocolTests.Request("p5", "echo", null, 0.3));
                        Check.Equal("busy: ack first", "ack", Type(b.ReadReply()));
                        Reply busy = b.ReadReply(3000);
                        Check.Equal("busy after queue_timeout_s", "busy", Code(busy));
                        Check.True("busy on time", watch.ElapsedMilliseconds >= 250 && watch.ElapsedMilliseconds < 3000,
                            watch.ElapsedMilliseconds + " ms");

                        a.Send(ProtocolTests.Request("p6", "echo", null));
                        Check.Equal("cancel: ack", "ack", Type(a.ReadReply()));
                        b.Send("{\"v\":1,\"type\":\"cancel\",\"id\":\"p6\"}");
                        Reply cancelled = a.ReadReply();
                        Check.Equal("cancel from another connection ends it at the requester", "cancelled", Code(cancelled));
                        Check.True("the canceller gets no reply", b.Read(300) == null);
                        dispatcher.Paused = false;
                    }

                    // A request whose client left before the end: the final result is still kept (cad_result).
                    TestClient c = new TestClient(name);
                    c.Send(ProtocolTests.Request("p7", "slow", "{\"ms\":200}"));
                    Check.Equal("leaving client: ack", "ack", Type(c.ReadReply()));
                    c.Dispose();
                    string final = null;
                    for (int i = 0; i < 100 && !hub.TryGetFinal("p7", out final); i++)
                        Thread.Sleep(20);
                    Check.Equal("result kept after the client left", "{\"answer\":\"yes\",\"undo\":\"U once\"}", ProtocolTests.Data(final));

                    // Stop while a client is connected: quick, and the client sees the end of the stream.
                    Stopwatch stop = Stopwatch.StartNew();
                    server.Stop();
                    Check.True("Stop is quick", stop.ElapsedMilliseconds < 3000, stop.ElapsedMilliseconds + " ms");
                    Check.True("client sees the end", a.WaitEnd(3000));
                    Check.False("not running", server.IsRunning);
                    server.Stop();
                    Check.True("no pipe after Stop", ThrowsTimeout(name));
                }

                string log = Directory.GetFiles(logFolder).Select(File.ReadAllText).FirstOrDefault() ?? "";
                Check.Contains("log: echo ok", log, "\"id\":\"p1\",\"tool\":\"echo\",\"status\":\"ok\"");
                Check.Contains("log: No answer", log, "\"id\":\"p3\",\"tool\":\"slow\",\"status\":\"ok\",\"answer\":\"no\"");
                Check.Contains("log: busy", log, "\"id\":\"p5\",\"tool\":\"echo\",\"status\":\"busy\"");
                Check.Contains("log: cancelled", log, "\"id\":\"p6\",\"tool\":\"echo\",\"status\":\"cancelled\"");
                Check.Contains("log: nothing_selected", log, "\"id\":\"p4\",\"tool\":\"needs_selection\",\"status\":\"nothing_selected\"");
                Check.Contains("log: oversized", log, "larger than 4194304 bytes");

                // The same name can be served again after a Stop (HVACAIBRIDGE Stop, then Start).
                using (BridgePipeServer again = new BridgePipeServer(name, hub))
                {
                    again.Start();
                    using (TestClient d = new TestClient(name))
                    {
                        d.Send("{\"v\":1,\"type\":\"hello\"}");
                        Check.Equal("restart on the same name", "hello", Type(d.ReadReply()));
                    }
                }
            }
            finally
            {
                dispatcher.Dispose();
                server.Stop();
            }
        }

        // A client that sends but never reads is disconnected; the replies never block the sender.
        private static void SlowReader()
        {
            string name = UniqueName();
            BridgeHub hub = ProtocolTests.NewHub();
            using (BridgePipeServer server = new BridgePipeServer(name, hub, maxPendingReplies: 4))
            {
                server.Start();
                using (NamedPipeClientStream client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
                {
                    client.Connect(3000);
                    byte[] hello = BridgeFrame.Encode("{\"v\":1,\"type\":\"hello\"}");
                    Stopwatch watch = Stopwatch.StartNew();
                    try
                    {
                        for (int i = 0; i < 5000 && watch.ElapsedMilliseconds < 10000; i++)
                            client.Write(hello, 0, hello.Length);
                    }
                    catch (IOException)
                    {
                    }

                    bool dropped = false;
                    for (int i = 0; i < 250 && !dropped; i++)
                    {
                        dropped = server.ConnectionCount == 0;
                        if (!dropped)
                            Thread.Sleep(20);
                    }

                    Check.True("a client that does not read is disconnected", dropped, "connections " + server.ConnectionCount);
                }

                using (TestClient next = new TestClient(name))
                {
                    next.Send("{\"v\":1,\"type\":\"hello\"}");
                    Check.Equal("server still serves others", "hello", Type(next.ReadReply()));
                }
            }
        }

        private static bool ThrowsTimeout(string name)
        {
            using (NamedPipeClientStream client = new NamedPipeClientStream(".", name, PipeDirection.InOut))
            {
                try
                {
                    client.Connect(300);
                    return false;
                }
                catch (TimeoutException)
                {
                    return true;
                }
                catch (IOException)
                {
                    // .NET Framework reports ERROR_SEM_TIMEOUT (all instances busy) as an IOException.
                    return true;
                }
            }
        }

        private static bool ThrowsAny(Action action)
        {
            try
            {
                action();
                return false;
            }
            catch (Exception)
            {
                return true;
            }
        }

        private static string Code(Reply reply)
        {
            return reply == null ? "(no reply)" : reply.Code;
        }

        private static string Type(Reply reply)
        {
            return reply == null ? "(no reply)" : reply.Type;
        }
    }
}
