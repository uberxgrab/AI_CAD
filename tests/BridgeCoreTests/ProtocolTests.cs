using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HvacAiCadAddin.Bridge;
using PipeCoreTests;

namespace BridgeCoreTests
{
    /// <summary>Framing, messages, versioning, ids, the queue, the hub, the log and the session file (no pipe).</summary>
    internal static class ProtocolTests
    {
        public static void Run(string scratch)
        {
            Check.Case("framing", Framing);
            Check.Case("json helpers", JsonHelpers);
            Check.Case("messages", Messages);
            Check.Case("envelope and versions", Envelopes);
            Check.Case("tool args", ToolArgs);
            Check.Case("queue", Queue);
            Check.Case("hub requests", HubRequests);
            Check.Case("hub cancel and timeout", HubCancelAndTimeout);
            Check.Case("hub results", HubResults);
            Check.Case("log", () => Log(Path.Combine(scratch, "log")));
            Check.Case("session file", () => SessionFile(Path.Combine(scratch, "sessions")));
        }

        // ---- framing ----------------------------------------------------------------------------------------

        private static void Framing()
        {
            byte[] encoded = BridgeFrame.Encode("{\"a\":\"Phòng\"}");
            Check.Equal("encode ends with LF", (byte)'\n', encoded[encoded.Length - 1]);
            Check.Equal("encode UTF-8 without BOM", (byte)'{', encoded[0]);
            Check.True("encode refuses a line break", Throws<ArgumentException>(() => BridgeFrame.Encode("{\n}")));
            Check.True("encode refuses CR", Throws<ArgumentException>(() => BridgeFrame.Encode("{\r}")));

            string text = "\uFEFF{\"a\":1}\r\n\n   \n{\"b\":\"Phòng ngủ\"}\n{\"c\":3}";
            byte[] bytes = new UTF8Encoding(false).GetBytes(text);
            foreach (int chunk in new[] { 1, 2, 3, 7, 4096 })
            {
                List<BridgeLine> lines = ReadAll(new ChunkStream(bytes, chunk), 1024);
                string label = " (chunks of " + chunk + ")";
                Check.Equal("three lines" + label, 3, lines.Count);
                if (lines.Count != 3)
                    continue;
                Check.Equal("BOM and CR dropped" + label, "{\"a\":1}", lines[0].Text);
                Check.Equal("multi-byte text across chunks" + label, "{\"b\":\"Phòng ngủ\"}", lines[1].Text);
                Check.Equal("last line without LF counts" + label, "{\"c\":3}", lines[2].Text);
            }

            // Exactly at the limit passes, one byte more is oversized; the next line still reads.
            string atLimit = "{\"x\":\"" + new string('a', 100 - 8) + "\"}";
            Check.Equal("test line is 100 bytes", 100, Encoding.UTF8.GetByteCount(atLimit));
            string over = "{\"x\":\"" + new string('a', 101 - 8) + "\"}";
            byte[] mixed = Encoding.UTF8.GetBytes(atLimit + "\n" + over + "\n{\"ok\":1}\n" + over);
            foreach (int chunk in new[] { 1, 13, 4096 })
            {
                List<BridgeLine> lines = ReadAll(new ChunkStream(mixed, chunk), 100);
                string label = " (chunks of " + chunk + ")";
                Check.Equal("4 lines" + label, 4, lines.Count);
                if (lines.Count != 4)
                    continue;
                Check.Equal("at the limit is text" + label, BridgeLineKind.Text, lines[0].Kind);
                Check.Equal("over the limit" + label, BridgeLineKind.Oversized, lines[1].Kind);
                Check.Equal("oversized byte count" + label, 101L, lines[1].ByteCount);
                Check.Equal("line after an oversized one" + label, "{\"ok\":1}", lines[2].Text);
                Check.Equal("oversized last line without LF" + label, BridgeLineKind.Oversized, lines[3].Kind);
            }

            byte[] invalid = { (byte)'{', 0xC3, 0x28, (byte)'}', (byte)'\n', (byte)'{', (byte)'}', (byte)'\n' };
            List<BridgeLine> bad = ReadAll(new MemoryStream(invalid), 1024);
            Check.Equal("invalid UTF-8 then a good line", 2, bad.Count);
            if (bad.Count == 2)
            {
                Check.Equal("invalid UTF-8", BridgeLineKind.InvalidText, bad[0].Kind);
                Check.Equal("good line after it", "{}", bad[1].Text);
            }

            Check.Equal("empty stream", 0, ReadAll(new MemoryStream(new byte[0]), 10).Count);
            Check.Equal("only blank lines", 0, ReadAll(new MemoryStream(Encoding.ASCII.GetBytes("\n\r\n  \n")), 10).Count);
            Check.Equal("default limit is 4 MB", 4 * 1024 * 1024, BridgeProtocol.MaxLineBytes);
        }

        // ---- json helpers -----------------------------------------------------------------------------------

        private static void JsonHelpers()
        {
            string json = "{ \"v\" : 1, \"s\":\"a \\\" } {\", \"args\" : {\"m\":[1,{\"x\":\"]\"}],\"t\":\"Phòng\"} , \"z\":null}";
            string raw;
            Check.True("args found", BridgeJson.TryGetMemberRaw(json, "args", out raw));
            Check.Equal("args raw", "{\"m\":[1,{\"x\":\"]\"}],\"t\":\"Phòng\"}", raw);
            Check.True("number member", BridgeJson.TryGetMemberRaw(json, "v", out raw));
            Check.Equal("number raw", "1", raw);
            Check.True("null member", BridgeJson.TryGetMemberRaw(json, "z", out raw));
            Check.Equal("null raw", "null", raw);
            Check.False("missing member", BridgeJson.TryGetMemberRaw(json, "nope", out raw));
            Check.False("not an object", BridgeJson.TryGetMemberRaw("[1]", "v", out raw));
            Check.False("broken object", BridgeJson.TryGetMemberRaw("{\"v\":", "v", out raw));

            Check.True("single object", BridgeJson.IsSingleValue(" {\"a\":[1,2]} "));
            Check.True("single number", BridgeJson.IsSingleValue("12.5e3"));
            Check.False("two values", BridgeJson.IsSingleValue("{} {}"));
            Check.False("unbalanced", BridgeJson.IsSingleValue("{\"a\":[1}"));
            Check.False("unterminated string", BridgeJson.IsSingleValue("\"abc"));
            Check.False("empty", BridgeJson.IsSingleValue(""));

            Check.Equal("append to empty", "{\"d\":1}", BridgeJson.AppendMember("{}", "d", "1"));
            Check.Equal("append", "{\"a\":2,\"d\":[1]}", BridgeJson.AppendMember("{\"a\":2}", "d", "[1]"));

            Check.True("FromJson refuses an array", Throws<FormatException>(() => BridgeJson.FromJson<BridgeEnvelope>("[1]")));
            Check.True("FromJson refuses a number", Throws<FormatException>(() => BridgeJson.FromJson<BridgeEnvelope>("5")));
            Check.True("FromJson refuses text", Throws<FormatException>(() => BridgeJson.FromJson<BridgeEnvelope>("hello")));
            Check.True("FromJson refuses broken JSON", Throws<FormatException>(() => BridgeJson.FromJson<BridgeEnvelope>("{\"v\":1")));
            Check.True("FromJson refuses trailing data", Throws<FormatException>(() => BridgeJson.FromJson<BridgeEnvelope>("{\"v\":1} x")));
            Check.True("FromJson refuses a wrong type", Throws<FormatException>(() => BridgeJson.FromJson<BridgeEnvelope>("{\"v\":{}}")));
            Check.True("FromJson refuses empty", Throws<FormatException>(() => BridgeJson.FromJson<BridgeEnvelope>("  ")));
        }

        // ---- messages ---------------------------------------------------------------------------------------

        private static void Messages()
        {
            Check.Equal("ack", "{\"v\":1,\"type\":\"ack\",\"id\":\"r1\",\"position\":2}", BridgeMessages.Ack("r1", 2));
            Check.Equal("progress", "{\"v\":1,\"type\":\"progress\",\"id\":\"r1\",\"stage\":\"waiting_yes_no\"}",
                BridgeMessages.Progress("r1", BridgeStages.WaitingYesNo, null));
            Check.Equal("error without id", "{\"v\":1,\"type\":\"error\",\"code\":\"bad_request\",\"message\":\"m\"}",
                BridgeMessages.Error(null, BridgeErrorCodes.BadRequest, "m"));
            Check.Equal("result", "{\"v\":1,\"type\":\"result\",\"id\":\"r1\",\"ok\":true,\"data\":{\"answer\":\"no\"}}",
                BridgeMessages.Result("r1", "{\"answer\":\"no\"}"));
            Check.True("result refuses two values", Throws<ArgumentException>(() => BridgeMessages.Result("r1", "{} {}")));

            // Text with quotes, line breaks and Vietnamese stays one line; doubles are invariant under vi-VN.
            string error = BridgeMessages.Error("r2", BridgeErrorCodes.Failed, "Lỗi \"x\"\r\nline 2");
            Check.False("error is one line", error.Contains("\n") || error.Contains("\r"));
            Reply parsed = Reply.Parse(error);
            Check.Equal("error message round trip", "Lỗi \"x\"\r\nline 2", parsed.Message);
            string data = BridgeJson.ToJson(new Dictionary<string, double> { { "kW", 12.5 } });
            Check.Equal("data invariant", "{\"kW\":12.5}", data);

            Check.Equal("pipe name", "HvacAiCad-4242", BridgeProtocol.PipeName(4242));
            Check.Equal("pipe path", @"\\.\pipe\HvacAiCad-4242", BridgeProtocol.PipePath(BridgeProtocol.PipeName(4242)));
            Check.Equal("protocols", "1", string.Join(",", BridgeProtocol.SupportedVersions));
            BridgeProtocol.SupportedVersions[0] = 99;
            Check.Equal("protocols cannot be changed", "1", string.Join(",", BridgeProtocol.SupportedVersions));
            Check.True("error codes known", new[] { "bad_request", "bad_args", "unknown_tool", "version", "busy", "no_document",
                "document_changed", "cancelled", "nothing_selected", "failed" }.All(BridgeErrorCodes.IsKnown));
            Check.False("no waiting_user_selection stage", BridgeStages.IsKnown("waiting_user_selection"));
        }

        // ---- envelope, versions and ids ---------------------------------------------------------------------

        private static void Envelopes()
        {
            BridgeEnvelope request = BridgeJson.FromJson<BridgeEnvelope>(
                "{\"args\":{\"a\":1},\"extra\":[1,2],\"type\":\"request\",\"v\":1,\"id\":\"8c1f-aa_b.c\",\"tool\":\"echo\"," +
                "\"privacy\":\"redact\",\"queue_timeout_s\":30,\"user_timeout_s\":600.5,\"expect_drawing\":\"M-1-07.dwg\"}");
            Check.Equal("v (fields in any order, extras ignored)", (int?)1, request.V);
            Check.Equal("type", "request", request.Type);
            Check.Equal("id", "8c1f-aa_b.c", request.Id);
            Check.Equal("tool", "echo", request.Tool);
            Check.Equal("privacy", "redact", request.Privacy);
            Check.Equal("queue timeout", (double?)30, request.QueueTimeoutSeconds);
            Check.Equal("user timeout", (double?)600.5, request.UserTimeoutSeconds);
            Check.Equal("expect drawing", "M-1-07.dwg", request.ExpectDrawing);

            Check.True("uuid id", BridgeProtocol.IsValidId(Guid.NewGuid().ToString()));
            Check.False("empty id", BridgeProtocol.IsValidId(""));
            Check.False("null id", BridgeProtocol.IsValidId(null));
            Check.False("65 characters", BridgeProtocol.IsValidId(new string('a', 65)));
            Check.True("64 characters", BridgeProtocol.IsValidId(new string('a', 64)));
            Check.False("space in id", BridgeProtocol.IsValidId("a b"));
            Check.False("quote in id", BridgeProtocol.IsValidId("a\"b"));
            Check.False("non-ASCII id", BridgeProtocol.IsValidId("phòng"));

            BridgeHub hub = NewHub();
            Expect(hub, "{\"v\":1,\"type\":\"hello\"}", "hello", null, null);
            Expect(hub, "{\"type\":\"hello\",\"v\":7,\"protocols\":[7]}", "hello (another version still gets the server's list)", null, null);
            Expect(hub, "{\"type\":\"request\",\"id\":\"a\",\"tool\":\"echo\",\"privacy\":\"normal\"}", "missing v", "bad_request", "a");
            Expect(hub, "{\"v\":2,\"type\":\"request\",\"id\":\"b\",\"tool\":\"echo\",\"privacy\":\"normal\"}", "version 2", "version", "b");
            Expect(hub, "{\"v\":0,\"type\":\"request\",\"id\":\"c\",\"tool\":\"echo\",\"privacy\":\"normal\"}", "version 0", "version", "c");
            Expect(hub, "{\"v\":1,\"type\":\"launch\",\"id\":\"d\"}", "unknown type", "bad_request", "d");
            Expect(hub, "{\"v\":1}", "no type", "bad_request", null);
            Expect(hub, "[1,2]", "array", "bad_request", null);
            Expect(hub, "not json", "text", "bad_request", null);
            Expect(hub, "{\"v\":1,\"type\":\"request\",\"tool\":\"echo\",\"privacy\":\"normal\"}", "no id", "bad_request", null);
            Expect(hub, "{\"v\":1,\"type\":\"request\",\"id\":\"" + new string('x', 65) + "\",\"tool\":\"echo\",\"privacy\":\"normal\"}",
                "id too long (not echoed)", "bad_request", null);
            Expect(hub, "{\"v\":1,\"type\":\"request\",\"id\":\"e\",\"privacy\":\"normal\"}", "no tool", "bad_request", "e");
            Expect(hub, "{\"v\":1,\"type\":\"request\",\"id\":\"f\",\"tool\":\"command\",\"args\":{\"text\":\"_.ERASE\"},\"privacy\":\"normal\"}",
                "no arbitrary command tool", "unknown_tool", "f");
            Expect(hub, "{\"v\":1,\"type\":\"request\",\"id\":\"g\",\"tool\":\"echo\"}", "no privacy", "bad_request", "g");
            Expect(hub, "{\"v\":1,\"type\":\"request\",\"id\":\"h\",\"tool\":\"echo\",\"privacy\":\"open\"}", "unknown privacy", "bad_request", "h");
            Expect(hub, "{\"v\":1,\"type\":\"request\",\"id\":\"i\",\"tool\":\"echo\",\"privacy\":\"normal\",\"queue_timeout_s\":0}",
                "queue timeout 0", "bad_request", "i");
            Expect(hub, "{\"v\":1,\"type\":\"request\",\"id\":\"j\",\"tool\":\"echo\",\"privacy\":\"normal\",\"user_timeout_s\":90000}",
                "user timeout too long", "bad_request", "j");
            Expect(hub, "{\"v\":1,\"type\":\"request\",\"id\":\"k\",\"tool\":\"echo\",\"privacy\":\"numbers_only\",\"queue_timeout_s\":3600}",
                "valid request", "ack", "k");
            Expect(hub, "{\"v\":1,\"type\":\"cancel\"}", "cancel without id", "bad_request", null);

            MemorySink sink = new MemorySink();
            hub.HandleLine(new BridgeLine(BridgeLineKind.Oversized, null, 5000000), sink);
            Reply oversized = Reply.Parse(sink.Last);
            Check.Equal("oversized -> bad_request", "bad_request", oversized.Code);
            Check.Contains("oversized message", oversized.Message, "4194304");
            hub.HandleLine(new BridgeLine(BridgeLineKind.InvalidText, null, 3), sink);
            Check.Contains("invalid UTF-8 message", Reply.Parse(sink.Last).Message, "UTF-8");

            hub.HandleText("{\"v\":1,\"type\":\"hello\"}", sink);
            Reply hello = Reply.Parse(sink.Last);
            Check.Equal("hello v", (int?)1, hello.V);
            Check.Equal("hello cad", "FakeCAD", hello.Cad);
            Check.Equal("hello cad_version", "0.0", hello.CadVersion);
            Check.Equal("hello pid", (int?)System.Diagnostics.Process.GetCurrentProcess().Id, hello.Pid);
            Check.Equal("hello addin_version", "test", hello.AddinVersion);
            Check.Equal("hello protocols", "1", string.Join(",", hello.Protocols));
            Check.Equal("hello tools", "echo,slow,fail,needs_selection,review,end_review", string.Join(",", hello.Tools));
            Check.Equal("hello drawing", "fake.dwg", hello.Drawing);

            BridgeHub broken = new BridgeHub(() => { throw new InvalidOperationException("no document"); }, FakeTools.Table());
            broken.HandleText("{\"v\":1,\"type\":\"hello\"}", sink);
            Check.Equal("hello provider failure", "failed", Reply.Parse(sink.Last).Code);
        }

        // ---- second pass: tool args -------------------------------------------------------------------------

        private static void ToolArgs()
        {
            BridgeHub hub = NewHub();
            MemorySink sink = new MemorySink();
            hub.HandleText(Request("a1", "slow", "{\"ms\":5,\"answer\":\"no\"}"), sink);
            Check.Equal("typed args accepted", "ack", Reply.Parse(sink.Last).Type);
            hub.HandleText(Request("a2", "slow", null), sink);
            Check.Equal("missing args = defaults", "ack", Reply.Parse(sink.Last).Type);
            hub.HandleText(Request("a3", "slow", "{\"ms\":\"fast\"}"), sink);
            Check.Equal("wrong field type -> bad_args", "bad_args", Reply.Parse(sink.Last).Code);
            Check.Equal("bad_args keeps the id", "a3", Reply.Parse(sink.Last).Id);
            hub.HandleText(Request("a4", "slow", "{\"ms\":-1}"), sink);
            Check.Equal("validator -> bad_args", "bad_args", Reply.Parse(sink.Last).Code);
            Check.Equal("validator message", "ms must be 0 to 60000.", Reply.Parse(sink.Last).Message);
            hub.HandleText(Request("a5", "slow", "[1]"), sink);
            Check.Equal("args not an object -> bad_args", "bad_args", Reply.Parse(sink.Last).Code);
            hub.HandleText(Request("a6", "echo", "{\"text\":\"Phòng\",\"n\":1.5,\"unknown\":{}}"), sink);
            hub.HandleText(Request("a7", "slow", "{\"ms\":7}"), sink);
            Check.Equal("partial args get the defaults ([OnDeserializing])", "ack", Reply.Parse(sink.Last).Type);
            Check.Equal("unknown args fields ignored", "ack", Reply.Parse(sink.Last).Type);

            BridgeWork first = hub.TakeNext();
            Check.Equal("first queued", "a1", first.Id);
            Check.Equal("typed args ms", 5, first.ArgsAs<SlowArgs>().Ms);
            Check.Equal("typed args answer", "no", first.ArgsAs<SlowArgs>().Answer);
            Check.Equal("raw args kept", "{\"ms\":5,\"answer\":\"no\"}", first.RawArgs);
            Check.Equal("privacy kept", "redact", first.Privacy);
            Check.Equal("default queue timeout", 120.0, first.QueueTimeoutSeconds);
            Check.Equal("default user timeout", 600.0, first.UserTimeoutSeconds);
            Check.Equal("kind", BridgeToolKind.Command, first.Tool.Kind);
            hub.Succeed(first, "{}");
            BridgeWork second = hub.TakeNext();
            Check.Equal("defaults ms", 0, second.ArgsAs<SlowArgs>().Ms);
            Check.Equal("defaults answer", "yes", second.ArgsAs<SlowArgs>().Answer);
            hub.Succeed(second, "{}");
            BridgeWork third = hub.TakeNext();
            Check.Equal("a6 next", "a6", third.Id);
            hub.Succeed(third, "{}");
            BridgeWork partial = hub.TakeNext();
            Check.Equal("partial args: given field", 7, partial.ArgsAs<SlowArgs>().Ms);
            Check.Equal("partial args: default field", "yes", partial.ArgsAs<SlowArgs>().Answer);
            Check.True("needs_selection flag", FakeTools.Table().Single(t => t.Name == "needs_selection").NeedsSelection);
            Check.True("duplicate tool names refused",
                Throws<ArgumentException>(() => new BridgeHub(FakeTools.Hello, FakeTools.Table().Concat(FakeTools.Table()))));
        }

        // ---- queue ------------------------------------------------------------------------------------------

        private static void Queue()
        {
            DateTime now = new DateTime(2026, 11, 29, 8, 0, 0, DateTimeKind.Utc);
            BridgeQueue queue = new BridgeQueue(3, 2, () => now);
            Check.Equal("position 1", 1, queue.Enqueue(Work("q1", 10, now)));
            Check.Equal("position 2", 2, queue.Enqueue(Work("q2", 10, now)));
            Check.Equal("position 3", 3, queue.Enqueue(Work("q3", 30, now)));
            Check.Equal("full -> busy", "busy", Code(() => queue.Enqueue(Work("q4", 10, now))));
            Check.Equal("duplicate -> bad_request", "bad_request", Code(() => queue.Enqueue(Work("q2", 10, now))));

            BridgeWork running = queue.TakeNext();
            Check.Equal("FIFO", "q1", running.Id);
            Check.Equal("running state", BridgeWorkState.Running, running.State);
            Check.Equal("started time", (DateTime?)now, running.StartedUtc);
            Check.True("one at a time", queue.TakeNext() == null);
            Check.Equal("running duplicate refused", "bad_request", Code(() => queue.Enqueue(Work("q1", 10, now))));

            bool isRunning;
            Check.True("cancel running -> null", queue.TryCancel("q1", out isRunning) == null);
            Check.True("cancel running reports it", isRunning);
            BridgeWork cancelled = queue.TryCancel("q2", out isRunning);
            Check.Equal("cancel waiting", "q2", cancelled == null ? null : cancelled.Id);
            Check.Equal("cancelled state", BridgeWorkState.Done, cancelled.State);
            Check.True("cancel unknown -> null", queue.TryCancel("zz", out isRunning) == null && !isRunning);

            now = now.AddSeconds(15);
            Check.Equal("expired: only past its own timeout", "", string.Join(",", queue.TakeExpired().Select(w => w.Id)));
            now = now.AddSeconds(15);
            Check.Equal("expired at 30 s", "q3", string.Join(",", queue.TakeExpired().Select(w => w.Id)));
            Check.Equal("running never expires", "q1", queue.Running.Id);

            queue.Finish(running, "final-1");
            string final;
            Check.True("final kept", queue.TryGetFinal("q1", out final) && final == "final-1");
            Check.True("finished id stays known", queue.IsKnown("q1"));
            Check.True("Finish of a non-running request throws", Throws<InvalidOperationException>(() => queue.Finish(running, "x")));
            queue.KeepFinal("q2", "final-2");
            queue.KeepFinal("q3", "final-3");
            Check.False("oldest final dropped (keeps 2)", queue.TryGetFinal("q1", out final));
            Check.True("newer finals kept", queue.TryGetFinal("q2", out final) && queue.TryGetFinal("q3", out final));
            Check.Equal("id reusable after its final is dropped", 1, queue.Enqueue(Work("q1", 10, now)));
        }

        // ---- hub --------------------------------------------------------------------------------------------

        private static void HubRequests()
        {
            BridgeHub hub = NewHub();
            MemorySink a = new MemorySink();
            MemorySink b = new MemorySink();
            hub.HandleText(Request("r1", "echo", "{\"text\":\"x\"}"), a);
            hub.HandleText(Request("r2", "fail", null), b);
            Reply ack1 = Reply.Parse(a.Last);
            Check.Equal("ack type", "ack", ack1.Type);
            Check.Equal("ack id", "r1", ack1.Id);
            Check.Equal("ack position 1", (int?)1, ack1.Position);
            Check.Equal("ack position 2", (int?)2, Reply.Parse(b.Last).Position);
            hub.HandleText(Request("r1", "echo", null), b);
            Check.Equal("reused id", "bad_request", Reply.Parse(b.Last).Code);
            Check.Equal("reused id keeps queue", 2, hub.Queue.WaitingCount);

            BridgeWork w1 = hub.TakeNext();
            Check.True("next is r1 while r2 waits", w1.Id == "r1" && hub.TakeNext() == null);
            Check.True("progress while running", hub.Progress(w1, BridgeStages.RunningPython));
            Check.Equal("progress line", "{\"v\":1,\"type\":\"progress\",\"id\":\"r1\",\"stage\":\"running_python\"}", a.Last);
            Check.True("unknown stage throws", Throws<ArgumentException>(() => hub.Progress(w1, "waiting_user_selection")));
            FakeTools.Run(hub, w1);
            Reply result = Reply.Parse(a.Last);
            Check.Equal("result type", "result", result.Type);
            Check.Equal("result ok", (bool?)true, result.Ok);
            Check.Equal("result data", "{\"tool\":\"echo\",\"args\":{\"text\":\"x\"}}", Data(a.Last));
            Check.False("no progress after the end", hub.Progress(w1, BridgeStages.RunningPython));
            Check.True("second end throws", Throws<InvalidOperationException>(() => hub.Succeed(w1, "{}")));
            Check.True("unknown error code throws", Throws<ArgumentException>(() => hub.Fail(w1, "oops", "x")));

            BridgeWork w2 = hub.TakeNext();
            int beforeA = a.Count;
            FakeTools.Run(hub, w2);
            Reply error = Reply.Parse(b.Last);
            Check.Equal("error to its own sink", "failed", error.Code);
            Check.Equal("error id", "r2", error.Id);
            Check.Equal("nothing to the other sink", beforeA, a.Count);

            // A dead or throwing connection does not break the hub; the final is still kept for cad_result.
            MemorySink dead = new MemorySink { Throws = true };
            hub.HandleText(Request("r3", "needs_selection", null), dead);
            BridgeWork w3 = hub.TakeNext();
            FakeTools.Run(hub, w3);
            string final;
            Check.True("final kept for a dead client", hub.TryGetFinal("r3", out final));
            Check.Equal("final is nothing_selected", "nothing_selected", Reply.Parse(final).Code);
            Check.True("hub still serves", hub.TakeNext() == null && hub.Queue.Running == null);
        }

        private static void HubCancelAndTimeout()
        {
            DateTime now = new DateTime(2026, 11, 29, 8, 0, 0, DateTimeKind.Utc);
            BridgeHub hub = new BridgeHub(FakeTools.Hello, FakeTools.Table(), null, new BridgeQueue(2, 64, () => now), 7);
            MemorySink sink = new MemorySink();
            MemorySink other = new MemorySink();
            hub.HandleText(Request("c1", "slow", null), sink);
            hub.HandleText(Request("c2", "slow", null, 5), sink);
            hub.HandleText(Request("c3", "slow", null), sink);
            Check.Equal("queue full -> busy now", "busy", Reply.Parse(sink.Last).Code);

            BridgeWork running = hub.TakeNext();
            int before = sink.Count;
            hub.HandleText("{\"v\":1,\"type\":\"cancel\",\"id\":\"c1\"}", other);
            Check.Equal("cancel of the running request: no message", before, sink.Count);
            Check.Equal("cancel of the running request: no reply", 0, other.Count);
            Check.Equal("still running", "c1", hub.Queue.Running.Id);
            hub.HandleText("{\"v\":1,\"type\":\"cancel\",\"id\":\"nobody\"}", other);
            Check.Equal("cancel of an unknown id: no reply", 0, other.Count);

            Check.Equal("not expired yet", 0, hub.ExpireWaiting());
            now = now.AddSeconds(5);
            Check.Equal("expired after 5 s", 1, hub.ExpireWaiting());
            Reply busy = Reply.Parse(sink.Last);
            Check.Equal("busy code", "busy", busy.Code);
            Check.Equal("busy id", "c2", busy.Id);
            Check.Contains("busy message", busy.Message, "5 s");
            string final;
            Check.True("busy kept as final", hub.TryGetFinal("c2", out final) && Reply.Parse(final).Code == "busy");

            hub.HandleText(Request("c4", "slow", null), sink);
            hub.HandleText("{\"v\":1,\"type\":\"cancel\",\"id\":\"c4\"}", other);
            Reply cancelled = Reply.Parse(sink.Last);
            Check.Equal("cancelled goes to the requester", "cancelled", cancelled.Code);
            Check.Equal("cancelled id", "c4", cancelled.Id);
            Check.Equal("nothing to the canceller", 0, other.Count);
            Check.True("cancelled kept as final", hub.TryGetFinal("c4", out final) && Reply.Parse(final).Code == "cancelled");
            Check.Equal("queue empty", 0, hub.Queue.WaitingCount);
            hub.Succeed(running, new AnswerData { Answer = "esc" });
            Check.Equal("refusal is a result", "result", Reply.Parse(sink.Last).Type);
            Check.Equal("esc answer", "{\"answer\":\"esc\"}", Data(sink.Last));
        }

        private static void HubResults()
        {
            BridgeHub hub = NewHub();
            MemorySink sink = new MemorySink();
            hub.HandleText(Request("big", "echo", null), sink);
            BridgeWork work = hub.TakeNext();
            hub.Succeed(work, "\"" + new string('x', BridgeProtocol.MaxLineBytes) + "\"");
            Reply reply = Reply.Parse(sink.Last);
            Check.Equal("oversized result -> failed", "failed", reply.Code);
            Check.Contains("oversized result message", reply.Message, "larger than");
            Check.True("reply fits a line", Encoding.UTF8.GetByteCount(sink.Last) < 1000);
        }

        // ---- log --------------------------------------------------------------------------------------------

        private static void Log(string folder)
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
            DateTime now = new DateTime(2026, 11, 29, 3, 0, 0, DateTimeKind.Utc);
            BridgeLog log = new BridgeLog(folder);
            BridgeHub hub = new BridgeHub(FakeTools.Hello, FakeTools.Table(), log, new BridgeQueue(16, 64, () => now), 4242);
            MemorySink sink = new MemorySink();
            hub.HandleText(Request("l1", "slow", "{\"answer\":\"no\",\"ms\":0}"), sink);
            hub.HandleText(Request("l2", "nope", "{\"x\":1}"), sink);
            hub.HandleText("garbage", sink);
            hub.HandleText(Request("l3", "echo", "{\"text\":\"" + new string('a', BridgeLog.MaxArgsChars) + "\"}"), sink);
            BridgeWork work = hub.TakeNext();
            now = now.AddSeconds(2);
            FakeTools.Run(hub, work);
            hub.HandleText("{\"v\":1,\"type\":\"cancel\",\"id\":\"l3\"}", sink);

            string path = log.PathFor(now);
            Check.Equal("log file name = local date", now.ToLocalTime().ToString("yyyy-MM-dd") + ".jsonl", Path.GetFileName(path));
            string[] lines = File.Exists(path) ? File.ReadAllLines(path, Encoding.UTF8) : new string[0];
            Check.Equal("one line per request event", 4, lines.Length);
            if (lines.Length != 4)
                return;
            Dictionary<string, string> rejected = Fields(lines[0]);
            Check.Equal("rejected: status", "unknown_tool", rejected["status"]);
            Check.Equal("rejected: tool", "nope", rejected["tool"]);
            Check.Equal("rejected: args as sent", "{\"x\":1}", rejected["args"]);
            Check.Equal("rejected: session", "4242", rejected["session"]);
            Check.Equal("garbage: status", "bad_request", Fields(lines[1])["status"]);
            Check.False("garbage: no id", Fields(lines[1]).ContainsKey("id"));
            Dictionary<string, string> done = Fields(lines[2]);
            Check.Equal("done: id", "l1", done["id"]);
            Check.Equal("done: status", "ok", done["status"]);
            Check.Equal("done: answer No logged", "no", done["answer"]);
            Check.Equal("done: duration", "2000", done["duration_ms"]);
            Check.Equal("done: queue time", "0", done["queue_ms"]);
            Check.Equal("done: args", "{\"answer\":\"no\",\"ms\":0}", done["args"]);
            Check.Contains("done: local time with offset", done["time"], now.ToLocalTime().ToString("yyyy-MM-dd'T'HH:mm:ss"));
            Dictionary<string, string> cancelled = Fields(lines[3]);
            Check.Equal("cancelled: status", "cancelled", cancelled["status"]);
            Check.False("cancelled: long args omitted", cancelled.ContainsKey("args"));
            Check.True("cancelled: omitted size", cancelled.ContainsKey("args_omitted_bytes"));
            Check.True("log has no write error", log.LastError == null);

            // Appends to an existing file, shared with another writer that keeps it open.
            using (FileStream other = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                Check.True("append while another process has it open", log.Append(new BridgeLogEntry { Status = "ok" }, "{}", now));
            }

            Check.Equal("appended", 5, File.ReadAllLines(path).Length);
            Check.True("unwritable log does not throw",
                !new BridgeLog(Path.Combine(path, "not-a-folder")).Append(new BridgeLogEntry { Status = "ok" }, null, now));
        }

        // ---- session file -----------------------------------------------------------------------------------

        private static void SessionFile(string folder)
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
            DateTime started = new DateTime(2026, 11, 29, 1, 2, 3, DateTimeKind.Utc);
            BridgeSessionInfo info = BridgeSessionFile.Describe("AutoCAD", "24.0", 4242, BridgeProtocol.PipeName(4242), started);
            string path = BridgeSessionFile.Write(folder, info);
            Check.Equal("session file name", "4242.json", Path.GetFileName(path));
            Check.Equal("session file JSON",
                "{\"cad\":\"AutoCAD\",\"version\":\"24.0\",\"pid\":4242,\"pipe\":\"\\\\\\\\.\\\\pipe\\\\HvacAiCad-4242\",\"started\":\"2026-11-29T01:02:03Z\"}",
                File.ReadAllText(path));
            BridgeSessionInfo read = BridgeSessionFile.Read(path);
            Check.Equal("read pipe", @"\\.\pipe\HvacAiCad-4242", read.Pipe);
            Check.Equal("read pid", 4242, read.Pid);
            info.Version = "25.0";
            BridgeSessionFile.Write(folder, info);
            Check.Equal("rewritten", "25.0", BridgeSessionFile.Read(path).Version);
            Check.Equal("no temporary file left", 1, Directory.GetFiles(folder).Length);
            Check.True("delete", BridgeSessionFile.Delete(folder, 4242));
            Check.False("deleted", File.Exists(path));
            Check.False("delete again", BridgeSessionFile.Delete(folder, 4242));
            Check.Contains("default sessions folder", BridgePaths.SessionsDirectory, @"HvacAiCad\bridge\sessions");
            Check.Contains("default log folder", BridgePaths.LogDirectory, @"HvacAiCad\bridge\log");
        }

        // ---- helpers ----------------------------------------------------------------------------------------

        internal static BridgeHub NewHub()
        {
            return new BridgeHub(FakeTools.Hello, FakeTools.Table());
        }

        internal static string Request(string id, string tool, string args, double? queueTimeout = null)
        {
            string json = "{\"v\":1,\"type\":\"request\",\"id\":\"" + id + "\",\"tool\":\"" + tool + "\",\"privacy\":\"redact\"";
            if (queueTimeout.HasValue)
                json += ",\"queue_timeout_s\":" + queueTimeout.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (args != null)
                json += ",\"args\":" + args;
            return json + "}";
        }

        internal static string Data(string resultLine)
        {
            string raw;
            return BridgeJson.TryGetMemberRaw(resultLine, "data", out raw) ? raw : null;
        }

        private static void Expect(BridgeHub hub, string line, string name, string code, string id)
        {
            MemorySink sink = new MemorySink();
            hub.HandleText(line, sink);
            Check.Equal(name + ": one reply", 1, sink.Count);
            Reply reply = Reply.Parse(sink.Last);
            if (reply == null)
                return;
            if (code == null)
                Check.Equal(name + ": hello", "hello", reply.Type);
            else if (code == "ack")
                Check.Equal(name + ": ack", "ack", reply.Type);
            else
            {
                Check.Equal(name + ": error", "error", reply.Type);
                Check.Equal(name + ": code", code, reply.Code);
                Check.True(name + ": message", !string.IsNullOrEmpty(reply.Message));
            }

            if (code != null)
                Check.Equal(name + ": id", id, reply.Id);
        }

        private static BridgeWork Work(string id, double queueTimeout, DateTime received)
        {
            // The core is compiled into this assembly, so its internal setters are reachable.
            return new BridgeWork
            {
                Id = id,
                Tool = FakeTools.Table()[0],
                QueueTimeoutSeconds = queueTimeout,
                ReceivedUtc = received
            };
        }

        private static Dictionary<string, string> Fields(string json)
        {
            Dictionary<string, string> fields = new Dictionary<string, string>();
            foreach (string name in new[] { "time", "session", "id", "tool", "status", "answer", "message", "duration_ms",
                         "queue_ms", "counts", "snapshot", "args", "args_omitted_bytes" })
            {
                string raw;
                if (BridgeJson.TryGetMemberRaw(json, name, out raw))
                    fields[name] = raw.StartsWith("\"") ? BridgeJson.FromJson<Wrapper>("{\"s\":" + raw + "}").S : raw;
            }

            return fields;
        }

#pragma warning disable 0649 // written by the serializer
        [System.Runtime.Serialization.DataContract]
        private sealed class Wrapper
        {
            [System.Runtime.Serialization.DataMember(Name = "s")] public string S;
        }
#pragma warning restore 0649

        private static string Code(Action action)
        {
            try
            {
                action();
                return "(no exception)";
            }
            catch (BridgeException ex)
            {
                return ex.Code;
            }
        }

        internal static bool Throws<T>(Action action) where T : Exception
        {
            try
            {
                action();
                return false;
            }
            catch (T)
            {
                return true;
            }
        }

        private static List<BridgeLine> ReadAll(Stream stream, int max)
        {
            BridgeLineReader reader = new BridgeLineReader(stream, max);
            List<BridgeLine> lines = new List<BridgeLine>();
            BridgeLine line;
            while ((line = reader.ReadLine()) != null)
                lines.Add(line);
            return lines;
        }

        /// <summary>Returns at most chunk bytes per Read, to split lines and characters across reads.</summary>
        private sealed class ChunkStream : MemoryStream
        {
            private readonly int chunk;

            public ChunkStream(byte[] bytes, int chunk)
                : base(bytes)
            {
                this.chunk = chunk;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                return base.Read(buffer, offset, Math.Min(count, chunk));
            }
        }
    }
}
