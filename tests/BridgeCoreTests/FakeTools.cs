using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Runtime.Serialization;
using System.Threading;
using HvacAiCadAddin.Bridge;

// DataContract fields are written by the serializer, which the compiler cannot see.
#pragma warning disable 0649

namespace BridgeCoreTests
{
    [DataContract]
    internal sealed class EchoArgs
    {
        [DataMember(Name = "text", EmitDefaultValue = false)] public string Text;
        [DataMember(Name = "n", EmitDefaultValue = false)] public double? N;
    }

    [DataContract]
    internal sealed class SlowArgs
    {
        [DataMember(Name = "ms", EmitDefaultValue = false)] public int Ms;
        [DataMember(Name = "answer", EmitDefaultValue = false)] public string Answer;

        public SlowArgs()
        {
            SetDefaults();
        }

        // The serializer neither runs constructors nor field initializers, so defaults are set here as well.
        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            SetDefaults();
        }

        private void SetDefaults()
        {
            Answer = "yes";
        }
    }

    [DataContract]
    internal sealed class NoArgs
    {
    }

    [DataContract]
    internal sealed class EndReviewArgs
    {
        [DataMember(Name = "id", EmitDefaultValue = false)] public string Id;
        [DataMember(Name = "state", EmitDefaultValue = false)] public string State;
        [DataMember(Name = "data", EmitDefaultValue = false)] public string Data;
    }

    [DataContract]
    internal sealed class AnswerData
    {
        [DataMember(Name = "answer")] public string Answer;
        [DataMember(Name = "undo", EmitDefaultValue = false)] public string Undo;
    }

    /// <summary>
    /// The fake tool table of the tests and of --fake-server. echo (read) returns its args, slow (command) reports
    /// waiting_yes_no, waits args.ms and returns args.answer, fail (command) ends with error failed, needs_selection
    /// (command) is refused with nothing_selected as the CAD dispatcher does when the pickfirst set is empty. review
    /// (command, phase C2) answers review_open at once and leaves a review open, as apply_rooms with review does;
    /// end_review (command) records how a review ended (args id, state committed|cancelled|abandoned, data = a JSON
    /// object text), as the CAD does when the user presses Commit or Cancel.
    /// </summary>
    internal static class FakeTools
    {
        public static BridgeToolSpec[] Table()
        {
            return new[]
            {
                BridgeToolSpec.Create<EchoArgs>("echo", BridgeToolKind.Read, false),
                BridgeToolSpec.Create<SlowArgs>("slow", BridgeToolKind.Command, false, args =>
                {
                    if (args.Ms < 0 || args.Ms > 60000)
                        return "ms must be 0 to 60000.";
                    if (args.Answer != "yes" && args.Answer != "no" && args.Answer != "esc")
                        return "answer must be yes, no or esc.";
                    return null;
                }),
                BridgeToolSpec.Create<NoArgs>("fail", BridgeToolKind.Command, false),
                BridgeToolSpec.Create<NoArgs>("needs_selection", BridgeToolKind.Command, true),
                BridgeToolSpec.Create<NoArgs>("review", BridgeToolKind.Command, false),
                BridgeToolSpec.Create<EndReviewArgs>("end_review", BridgeToolKind.Command, false)
            };
        }

        public static BridgeHelloInfo Hello()
        {
            return new BridgeHelloInfo
            {
                Cad = "FakeCAD",
                CadVersion = "0.0",
                Pid = System.Diagnostics.Process.GetCurrentProcess().Id,
                AddinVersion = "test",
                Drawing = "fake.dwg"
            };
        }

        /// <summary>Runs one request the way the CAD dispatcher will: progress, then exactly one Succeed or Fail.</summary>
        public static void Run(BridgeHub hub, BridgeWork work)
        {
            switch (work.Tool.Name)
            {
                case "echo":
                    hub.Succeed(work, "{\"tool\":\"echo\",\"args\":" + (work.RawArgs ?? "null") + "}",
                        new BridgeOutcome { Counts = new Dictionary<string, double> { { "echoed", 1 } } });
                    return;
                case "slow":
                    SlowArgs slow = work.ArgsAs<SlowArgs>();
                    hub.Progress(work, BridgeStages.WaitingYesNo);
                    Thread.Sleep(slow.Ms);
                    hub.Succeed(work, new AnswerData { Answer = slow.Answer, Undo = slow.Answer == "yes" ? "U once" : null },
                        new BridgeOutcome { Answer = slow.Answer });
                    return;
                case "review":
                    hub.SucceedReview(work, "{\"answer\":\"review_open\",\"review_id\":\"" + work.Id +
                        "\",\"drafts\":3,\"rooms\":2,\"shafts\":1,\"items\":[{\"id\":\"R1\",\"kind\":\"room\",\"area_m2\":20,\"name\":\"VAN PHONG ACME\"}]}",
                        new BridgeOutcome { Answer = "review_open" });
                    return;
                case "end_review":
                    EndReviewArgs end = work.ArgsAs<EndReviewArgs>();
                    bool recorded = hub.EndReview(end.Id, "review", end.State, end.Data ?? "{}");
                    hub.Succeed(work, "{\"recorded\":" + (recorded ? "true" : "false") + "}");
                    return;
                case "needs_selection":
                    hub.Fail(work, BridgeErrorCodes.NothingSelected, "Nothing is selected in FakeCAD.");
                    return;
                default:
                    hub.Fail(work, BridgeErrorCodes.Failed, "The fake tool failed on purpose.");
                    return;
            }
        }
    }

    /// <summary>Stands in for the Idle dispatcher: takes requests on its own thread unless paused (CAD busy).</summary>
    internal sealed class FakeDispatcher : IDisposable
    {
        private readonly BridgeHub hub;
        private readonly Thread thread;
        private volatile bool stop;

        public FakeDispatcher(BridgeHub hub)
        {
            this.hub = hub;
            thread = new Thread(Loop) { IsBackground = true, Name = "fake dispatcher" };
            thread.Start();
        }

        public volatile bool Paused;

        public void Dispose()
        {
            stop = true;
            thread.Join(5000);
        }

        private void Loop()
        {
            while (!stop)
            {
                BridgeWork work = Paused ? null : hub.TakeNext();
                if (work == null)
                {
                    Thread.Sleep(10);
                    continue;
                }

                FakeTools.Run(hub, work);
            }
        }
    }

    /// <summary>Collects replies in memory; can pretend to be a broken connection.</summary>
    internal sealed class MemorySink : IBridgeReplySink
    {
        public readonly List<string> Lines = new List<string>();
        public bool Throws;

        public bool Send(string line)
        {
            if (Throws)
                throw new IOException("broken");
            lock (Lines)
                Lines.Add(line);
            return true;
        }

        public string Last
        {
            get { lock (Lines) return Lines.Count == 0 ? null : Lines[Lines.Count - 1]; }
        }

        public int Count
        {
            get { lock (Lines) return Lines.Count; }
        }
    }

    /// <summary>Any reply, read back by a client (a superset of the reply fields).</summary>
    [DataContract]
    internal sealed class Reply
    {
        [DataMember(Name = "v")] public int? V;
        [DataMember(Name = "type")] public string Type;
        [DataMember(Name = "id")] public string Id;
        [DataMember(Name = "position")] public int? Position;
        [DataMember(Name = "stage")] public string Stage;
        [DataMember(Name = "ok")] public bool? Ok;
        [DataMember(Name = "code")] public string Code;
        [DataMember(Name = "message")] public string Message;
        [DataMember(Name = "cad")] public string Cad;
        [DataMember(Name = "cad_version")] public string CadVersion;
        [DataMember(Name = "pid")] public int? Pid;
        [DataMember(Name = "addin_version")] public string AddinVersion;
        [DataMember(Name = "protocols")] public int[] Protocols;
        [DataMember(Name = "tools")] public string[] Tools;
        [DataMember(Name = "drawing")] public string Drawing;

        public static Reply Parse(string line)
        {
            return line == null ? null : BridgeJson.FromJson<Reply>(line);
        }
    }

    /// <summary>A pipe client with a reader thread, so reads can time out.</summary>
    internal sealed class TestClient : IDisposable
    {
        private readonly NamedPipeClientStream pipe;
        private readonly BlockingCollection<string> lines = new BlockingCollection<string>();
        private readonly Thread reader;

        public TestClient(string pipeName, int connectTimeoutMs = 3000)
        {
            pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            pipe.Connect(connectTimeoutMs);
            reader = new Thread(ReadLoop) { IsBackground = true, Name = "test client reader" };
            reader.Start();
        }

        public bool Ended { get; private set; }

        public void Send(string json)
        {
            SendBytes(BridgeFrame.Encode(json));
        }

        public void SendBytes(byte[] bytes)
        {
            pipe.Write(bytes, 0, bytes.Length);
            pipe.Flush();
        }

        public string Read(int timeoutMs = 5000)
        {
            string line;
            return lines.TryTake(out line, timeoutMs) ? line : null;
        }

        public Reply ReadReply(int timeoutMs = 5000)
        {
            return Reply.Parse(Read(timeoutMs));
        }

        /// <summary>True when the server closed the connection within the time.</summary>
        public bool WaitEnd(int timeoutMs)
        {
            return reader.Join(timeoutMs);
        }

        public void Dispose()
        {
            try
            {
                pipe.Dispose();
            }
            catch (Exception)
            {
            }

            reader.Join(2000);
        }

        private void ReadLoop()
        {
            try
            {
                BridgeLineReader lineReader = new BridgeLineReader(pipe);
                while (true)
                {
                    BridgeLine line = lineReader.ReadLine();
                    if (line == null)
                        break;
                    lines.Add(line.Kind == BridgeLineKind.Text ? line.Text : "<" + line.Kind + ">");
                }
            }
            catch (Exception)
            {
            }

            Ended = true;
        }
    }
}
