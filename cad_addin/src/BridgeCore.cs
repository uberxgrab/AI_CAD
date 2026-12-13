using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace HvacAiCadAddin.Bridge
{
    // AutoCAD-free core of the AI bridge (docs/PHASE2_PLAN.md, sections 2.2 to 2.4): the versioned NDJSON
    // protocol, its DataContract messages, line framing, the request queue (one request runs at a time, queue
    // timeout, cancel), the session file and the JSONL request log. The named pipe itself is BridgePipeServer.cs.
    // Nothing here touches a CAD Database: the pipe threads only parse, validate and queue; the CAD side (the
    // Idle dispatcher and HVACAIRUN, step 3 of the plan) takes requests with BridgeHub.TakeNext on the main
    // thread and answers with Progress / Succeed / Fail. The console tests in tests/BridgeCoreTests link this file.
    //
    // Protocol, version 1 (one UTF-8 JSON object per line, at most 4 MB per line):
    //   client -> CAD  {"v":1,"type":"hello"}
    //                  {"v":1,"type":"request","id":"<id>","tool":"...","args":{...},"privacy":"redact",
    //                   "queue_timeout_s":120,"user_timeout_s":600,"expect_drawing":"M-1-07.dwg"}
    //                  {"v":1,"type":"cancel","id":"<id>"}
    //   CAD -> client  {"v":1,"type":"hello","cad":...,"cad_version":...,"pid":...,"addin_version":...,
    //                   "protocols":[1],"tools":[...],"drawing":"<file name>"}
    //                  {"v":1,"type":"ack","id":...,"position":n}       queued; n = 1 is the next to run
    //                  {"v":1,"type":"progress","id":...,"stage":...}   zero or more
    //                  {"v":1,"type":"result","id":...,"ok":true,"data":{...}}  or
    //                  {"v":1,"type":"error","id":...,"code":...,"message":...}  exactly one of the two per request
    // An error that cannot be tied to a request (unreadable line, invalid id) has no "id". A cancel of a request that
    // is still queued ends it with error "cancelled"; a cancel of a running or unknown request is ignored (a running
    // request is stopped by the user in CAD with No or Esc). A refusal by the user is a result, never an error.

    public static class BridgeProtocol
    {
        public const int Version = 1;
        public const int MaxLineBytes = 4 * 1024 * 1024;
        public const int MaxIdLength = 64;
        public const string PipePrefix = "HvacAiCad-";
        public const double DefaultQueueTimeoutSeconds = 120;
        public const double MaxQueueTimeoutSeconds = 3600;
        public const double DefaultUserTimeoutSeconds = 600;
        public const double MaxUserTimeoutSeconds = 86400;

        private static readonly int[] Supported = { 1 };

        public static int[] SupportedVersions
        {
            get { return (int[])Supported.Clone(); }
        }

        public static bool IsSupported(int version)
        {
            return Array.IndexOf(Supported, version) >= 0;
        }

        /// <summary>The pipe name of one CAD process (one pipe per process, so two CADs never share a name).</summary>
        public static string PipeName(int processId)
        {
            return PipePrefix + processId.ToString(CultureInfo.InvariantCulture);
        }

        public static string PipePath(string pipeName)
        {
            return @"\\.\pipe\" + pipeName;
        }

        /// <summary>A request id: 1 to 64 characters of A-Z, a-z, 0-9, '.', '_' and '-' (a uuid fits).</summary>
        public static bool IsValidId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength)
                return false;
            foreach (char c in id)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                    || c == '.' || c == '_' || c == '-';
                if (!ok)
                    return false;
            }

            return true;
        }
    }

    public static class BridgeMessageTypes
    {
        public const string Hello = "hello";
        public const string Request = "request";
        public const string Cancel = "cancel";
        public const string Ack = "ack";
        public const string Progress = "progress";
        public const string Result = "result";
        public const string Error = "error";
    }

    public static class BridgeErrorCodes
    {
        public const string BadRequest = "bad_request";
        public const string BadArgs = "bad_args";
        public const string UnknownTool = "unknown_tool";
        public const string Version = "version";
        public const string Busy = "busy";
        public const string NoDocument = "no_document";
        public const string DocumentChanged = "document_changed";
        public const string Cancelled = "cancelled";
        public const string NothingSelected = "nothing_selected";
        public const string Failed = "failed";

        private static readonly string[] All =
        {
            BadRequest, BadArgs, UnknownTool, Version, Busy, NoDocument, DocumentChanged, Cancelled, NothingSelected, Failed
        };

        public static bool IsKnown(string code)
        {
            return code != null && Array.IndexOf(All, code) >= 0;
        }
    }

    /// <summary>Progress stages. There is no "waiting_user_selection": the bridge never asks the user to select.</summary>
    public static class BridgeStages
    {
        public const string WaitingCadIdle = "waiting_cad_idle";
        public const string WaitingUserPick = "waiting_user_pick";
        public const string WaitingYesNo = "waiting_yes_no";
        public const string WaitingSaveDialog = "waiting_save_dialog";
        public const string RunningPython = "running_python";

        /// <summary>The sizing table (phase E: propose_ductline size_mode calculate, propose_water_sizes) is open in CAD for the user.</summary>
        public const string WaitingUserTable = "waiting_user_table";

        private static readonly string[] All =
            { WaitingCadIdle, WaitingUserPick, WaitingYesNo, WaitingSaveDialog, RunningPython, WaitingUserTable };

        public static bool IsKnown(string stage)
        {
            return stage != null && Array.IndexOf(All, stage) >= 0;
        }
    }

    public static class BridgePrivacy
    {
        public const string Normal = "normal";
        public const string Redact = "redact";
        public const string NumbersOnly = "numbers_only";

        public static bool IsKnown(string mode)
        {
            return mode == Normal || mode == Redact || mode == NumbersOnly;
        }
    }

    /// <summary>A refusal of a message, with its protocol error code.</summary>
    public sealed class BridgeException : Exception
    {
        public BridgeException(string code, string message)
            : base(message)
        {
            Code = code;
        }

        public string Code { get; private set; }
    }

    // ---- Messages -------------------------------------------------------------------------------------------

    /// <summary>First pass over any incoming line: the envelope fields, args are left for the tool's own type.</summary>
    [DataContract]
    public class BridgeEnvelope
    {
        [DataMember(Name = "v", EmitDefaultValue = false)] public int? V;
        [DataMember(Name = "type", EmitDefaultValue = false)] public string Type;
        [DataMember(Name = "id", EmitDefaultValue = false)] public string Id;
        [DataMember(Name = "tool", EmitDefaultValue = false)] public string Tool;
        [DataMember(Name = "privacy", EmitDefaultValue = false)] public string Privacy;
        [DataMember(Name = "queue_timeout_s", EmitDefaultValue = false)] public double? QueueTimeoutSeconds;
        [DataMember(Name = "user_timeout_s", EmitDefaultValue = false)] public double? UserTimeoutSeconds;
        [DataMember(Name = "expect_drawing", EmitDefaultValue = false)] public string ExpectDrawing;
        [DataMember(Name = "protocols", EmitDefaultValue = false)] public int[] Protocols;
    }

    /// <summary>Second pass: the same line read with the tool's own args type.</summary>
    [DataContract]
    public class BridgeRequest<TArgs> : BridgeEnvelope where TArgs : class
    {
        [DataMember(Name = "args", EmitDefaultValue = false)] public TArgs Args;
    }

    [DataContract]
    public sealed class BridgeHelloReply
    {
        [DataMember(Name = "v", Order = 0)] public int V = BridgeProtocol.Version;
        [DataMember(Name = "type", Order = 1)] public string Type = BridgeMessageTypes.Hello;
        [DataMember(Name = "cad", Order = 2)] public string Cad;
        [DataMember(Name = "cad_version", Order = 3)] public string CadVersion;
        [DataMember(Name = "pid", Order = 4)] public int Pid;
        [DataMember(Name = "addin_version", Order = 5)] public string AddinVersion;
        [DataMember(Name = "protocols", Order = 6)] public int[] Protocols;
        [DataMember(Name = "tools", Order = 7)] public string[] Tools;
        [DataMember(Name = "drawing", Order = 8)] public string Drawing;
    }

    [DataContract]
    public sealed class BridgeAckMessage
    {
        [DataMember(Name = "v", Order = 0)] public int V = BridgeProtocol.Version;
        [DataMember(Name = "type", Order = 1)] public string Type = BridgeMessageTypes.Ack;
        [DataMember(Name = "id", Order = 2)] public string Id;
        [DataMember(Name = "position", Order = 3)] public int Position;
    }

    [DataContract]
    public sealed class BridgeProgressMessage
    {
        [DataMember(Name = "v", Order = 0)] public int V = BridgeProtocol.Version;
        [DataMember(Name = "type", Order = 1)] public string Type = BridgeMessageTypes.Progress;
        [DataMember(Name = "id", Order = 2)] public string Id;
        [DataMember(Name = "stage", Order = 3)] public string Stage;
        [DataMember(Name = "message", Order = 4, EmitDefaultValue = false)] public string Message;
    }

    [DataContract]
    public sealed class BridgeErrorMessage
    {
        [DataMember(Name = "v", Order = 0)] public int V = BridgeProtocol.Version;
        [DataMember(Name = "type", Order = 1)] public string Type = BridgeMessageTypes.Error;
        [DataMember(Name = "id", Order = 2, EmitDefaultValue = false)] public string Id;
        [DataMember(Name = "code", Order = 3)] public string Code;
        [DataMember(Name = "message", Order = 4)] public string Message;
    }

    /// <summary>The result line without its data; <see cref="BridgeMessages.Result"/> appends "data".</summary>
    [DataContract]
    public sealed class BridgeResultHead
    {
        [DataMember(Name = "v", Order = 0)] public int V = BridgeProtocol.Version;
        [DataMember(Name = "type", Order = 1)] public string Type = BridgeMessageTypes.Result;
        [DataMember(Name = "id", Order = 2)] public string Id;
        [DataMember(Name = "ok", Order = 3)] public bool Ok = true;
    }

    public static class BridgeMessages
    {
        public static string Ack(string id, int position)
        {
            return BridgeJson.ToJson(new BridgeAckMessage { Id = id, Position = position });
        }

        public static string Progress(string id, string stage, string message)
        {
            return BridgeJson.ToJson(new BridgeProgressMessage { Id = id, Stage = stage, Message = message });
        }

        public static string Error(string id, string code, string message)
        {
            return BridgeJson.ToJson(new BridgeErrorMessage { Id = id, Code = code, Message = message ?? "" });
        }

        /// <summary>A result line; <paramref name="dataJson"/> must be one JSON value (normally an object).</summary>
        public static string Result(string id, string dataJson)
        {
            if (!BridgeJson.IsSingleValue(dataJson))
                throw new ArgumentException("The result data is not one JSON value.", "dataJson");
            return BridgeJson.AppendMember(BridgeJson.ToJson(new BridgeResultHead { Id = id }), "data", dataJson.Trim());
        }
    }

    // ---- JSON helpers -------------------------------------------------------------------------------------

    public static class BridgeJson
    {
        private static DataContractJsonSerializerSettings Settings
        {
            get { return new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true }; }
        }

        /// <summary>Compact JSON (DataContractJsonSerializer writes no line breaks and escapes control characters).</summary>
        public static string ToJson<T>(T value)
        {
            DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(T), Settings);
            using (MemoryStream stream = new MemoryStream())
            {
                serializer.WriteObject(stream, value);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        /// <summary>Parses one JSON object; anything else (array, number, text, broken JSON) is a FormatException.</summary>
        public static T FromJson<T>(string json) where T : class
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new FormatException("The message is empty.");
            string trimmed = json.Trim().TrimStart('\uFEFF');
            if (trimmed.Length == 0 || trimmed[0] != '{')
                throw new FormatException("The message is not a JSON object.");
            if (SkipValue(trimmed, 0) != trimmed.Length)
                throw new FormatException("The message is not one JSON object.");
            DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(T), Settings);
            try
            {
                using (MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(trimmed)))
                {
                    T value = serializer.ReadObject(stream) as T;
                    if (value == null)
                        throw new FormatException("The message is empty.");
                    return value;
                }
            }
            catch (SerializationException ex)
            {
                throw new FormatException("The message is not valid JSON for this type: " + ex.Message, ex);
            }
            catch (InvalidCastException ex)
            {
                throw new FormatException("The message is not valid JSON for this type: " + ex.Message, ex);
            }
        }

        /// <summary>
        /// The raw JSON text of a top-level member of a JSON object (for the request log, which keeps args as
        /// given). Keys are compared as written, without unescaping.
        /// </summary>
        public static bool TryGetMemberRaw(string json, string name, out string raw)
        {
            raw = null;
            if (json == null)
                return false;
            int i = SkipWhitespace(json, 0);
            if (i < json.Length && json[i] == '\uFEFF')
                i = SkipWhitespace(json, i + 1);
            if (i >= json.Length || json[i] != '{')
                return false;
            i++;
            while (true)
            {
                i = SkipWhitespace(json, i);
                if (i >= json.Length || json[i] == '}')
                    return false;
                if (json[i] != '"')
                    return false;
                int keyEnd = SkipString(json, i);
                if (keyEnd < 0)
                    return false;
                string key = json.Substring(i + 1, keyEnd - i - 2);
                i = SkipWhitespace(json, keyEnd);
                if (i >= json.Length || json[i] != ':')
                    return false;
                int valueStart = SkipWhitespace(json, i + 1);
                int valueEnd = SkipValue(json, valueStart);
                if (valueEnd < 0)
                    return false;
                if (string.Equals(key, name, StringComparison.Ordinal))
                {
                    raw = json.Substring(valueStart, valueEnd - valueStart);
                    return true;
                }

                i = SkipWhitespace(json, valueEnd);
                if (i < json.Length && json[i] == ',')
                {
                    i++;
                    continue;
                }

                return false;
            }
        }

        /// <summary>True when the text is exactly one JSON value (a light syntax check, brackets and strings).</summary>
        public static bool IsSingleValue(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return false;
            int start = SkipWhitespace(json, 0);
            int end = SkipValue(json, start);
            return end > start && SkipWhitespace(json, end) == json.Length;
        }

        /// <summary>Adds "name":rawValue as the last member of a compact JSON object.</summary>
        public static string AppendMember(string objectJson, string name, string rawValue)
        {
            string trimmed = objectJson.TrimEnd();
            if (trimmed.Length < 2 || trimmed[trimmed.Length - 1] != '}')
                throw new ArgumentException("Not a JSON object.", "objectJson");
            string body = trimmed.Substring(0, trimmed.Length - 1).TrimEnd();
            string separator = body.EndsWith("{", StringComparison.Ordinal) ? "" : ",";
            return body + separator + "\"" + name + "\":" + rawValue + "}";
        }

        private static int SkipWhitespace(string s, int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n'))
                i++;
            return i;
        }

        // i is at the opening quote; returns the index after the closing quote, or -1.
        private static int SkipString(string s, int i)
        {
            i++;
            while (i < s.Length)
            {
                char c = s[i];
                if (c == '\\')
                    i += 2;
                else if (c == '"')
                    return i + 1;
                else if (c < ' ')
                    return -1;
                else
                    i++;
            }

            return -1;
        }

        // Returns the index after the JSON value that starts at i, or -1.
        private static int SkipValue(string s, int i)
        {
            if (i >= s.Length)
                return -1;
            char first = s[i];
            if (first == '"')
                return SkipString(s, i);
            if (first == '{' || first == '[')
            {
                Stack<char> open = new Stack<char>();
                while (i < s.Length)
                {
                    char c = s[i];
                    if (c == '"')
                    {
                        i = SkipString(s, i);
                        if (i < 0)
                            return -1;
                        continue;
                    }

                    if (c == '{' || c == '[')
                    {
                        open.Push(c);
                    }
                    else if (c == '}' || c == ']')
                    {
                        if (open.Count == 0 || open.Pop() != (c == '}' ? '{' : '['))
                            return -1;
                        if (open.Count == 0)
                            return i + 1;
                    }

                    i++;
                }

                return -1;
            }

            int start = i;
            while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '-' || s[i] == '+' || s[i] == '.'))
                i++;
            return i > start ? i : -1;
        }
    }

    // ---- Framing ------------------------------------------------------------------------------------------

    public enum BridgeLineKind
    {
        Text,
        /// <summary>The line was longer than the limit; its bytes were skipped up to the next line break.</summary>
        Oversized,
        /// <summary>The line is not valid UTF-8.</summary>
        InvalidText
    }

    public sealed class BridgeLine
    {
        public BridgeLine(BridgeLineKind kind, string text, long byteCount)
        {
            Kind = kind;
            Text = text;
            ByteCount = byteCount;
        }

        public BridgeLineKind Kind { get; private set; }
        public string Text { get; private set; }
        public long ByteCount { get; private set; }
    }

    public static class BridgeFrame
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        /// <summary>One NDJSON line: UTF-8 without BOM, ending with "\n". The JSON itself must have no line break.</summary>
        public static byte[] Encode(string json)
        {
            if (json == null)
                throw new ArgumentNullException("json");
            if (json.IndexOf('\n') >= 0 || json.IndexOf('\r') >= 0)
                throw new ArgumentException("A bridge message must be one line.", "json");
            return Utf8.GetBytes(json + "\n");
        }
    }

    /// <summary>
    /// Reads NDJSON lines from a stream without ever holding more than the limit of one line. "\r\n" and "\n" both end
    /// a line, a leading UTF-8 BOM is dropped and blank lines are skipped. A last line without a line break counts.
    /// </summary>
    public sealed class BridgeLineReader
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private readonly Stream stream;
        private readonly int maxLineBytes;
        private readonly byte[] buffer = new byte[64 * 1024];
        private readonly MemoryStream line = new MemoryStream();
        private int start;
        private int end;
        private bool endOfStream;
        private bool discarding;
        private long discarded;

        public BridgeLineReader(Stream stream, int maxLineBytes = BridgeProtocol.MaxLineBytes)
        {
            if (stream == null)
                throw new ArgumentNullException("stream");
            if (maxLineBytes < 1)
                throw new ArgumentOutOfRangeException("maxLineBytes");
            this.stream = stream;
            this.maxLineBytes = maxLineBytes;
        }

        /// <summary>The next line, or null at the end of the stream.</summary>
        public BridgeLine ReadLine()
        {
            while (true)
            {
                if (start >= end)
                {
                    if (endOfStream)
                    {
                        if (line.Length == 0 && !discarding)
                            return null;
                        BridgeLine last = Complete();
                        if (last != null)
                            return last;
                        continue;
                    }

                    int read = stream.Read(buffer, 0, buffer.Length);
                    if (read <= 0)
                    {
                        endOfStream = true;
                        continue;
                    }

                    start = 0;
                    end = read;
                }

                int newline = Array.IndexOf(buffer, (byte)'\n', start, end - start);
                int chunkEnd = newline >= 0 ? newline : end;
                int count = chunkEnd - start;
                if (discarding)
                {
                    discarded += count;
                }
                else if (line.Length + count > maxLineBytes)
                {
                    discarding = true;
                    discarded = line.Length + count;
                    line.SetLength(0);
                }
                else
                {
                    line.Write(buffer, start, count);
                }

                start = newline >= 0 ? newline + 1 : end;
                if (newline >= 0)
                {
                    BridgeLine complete = Complete();
                    if (complete != null)
                        return complete;
                }
            }
        }

        // Ends the current line; null for a blank line.
        private BridgeLine Complete()
        {
            if (discarding)
            {
                long size = discarded;
                discarding = false;
                discarded = 0;
                return new BridgeLine(BridgeLineKind.Oversized, null, size);
            }

            byte[] bytes = line.ToArray();
            line.SetLength(0);
            int offset = 0;
            int length = bytes.Length;
            if (length > 0 && bytes[length - 1] == (byte)'\r')
                length--;
            if (length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                offset = 3;
                length -= 3;
            }

            string text;
            try
            {
                text = StrictUtf8.GetString(bytes, offset, length);
            }
            catch (DecoderFallbackException)
            {
                return new BridgeLine(BridgeLineKind.InvalidText, null, bytes.Length);
            }

            if (text.Trim().Length == 0)
                return null;
            return new BridgeLine(BridgeLineKind.Text, text, bytes.Length);
        }
    }

    // ---- Tools, queued work, outcome ------------------------------------------------------------------------

    public enum BridgeToolKind
    {
        /// <summary>Runs in Idle without a command: no prompt, no change to the drawing.</summary>
        Read,
        /// <summary>Runs inside HVACAIRUN: prompts, preview, Yes/No, one undo group.</summary>
        Command,
        /// <summary>
        /// Answered by the hub on the pipe thread, never queued and never touching CAD (cad_result: it must answer
        /// while another request waits for the user's Yes/No). The replies are ack with position 0, then the result.
        /// </summary>
        Immediate
    }

    /// <summary>One entry of the fixed tool table. Args are parsed (second pass) and validated when the request arrives.</summary>
    public sealed class BridgeToolSpec
    {
        private BridgeToolSpec()
        {
        }

        public string Name { get; private set; }
        public BridgeToolKind Kind { get; private set; }

        /// <summary>The tool works on the pickfirst set and is refused with nothing_selected when it is empty.</summary>
        public bool NeedsSelection { get; private set; }

        internal Func<string, object> ParseArgs { get; private set; }

        /// <summary>The answer of an Immediate tool: the result data JSON (a BridgeException becomes its error).</summary>
        internal Func<BridgeHub, object, string> Answer { get; private set; }

        /// <summary>An Immediate tool (see <see cref="BridgeToolKind.Immediate"/>); it never needs a selection.</summary>
        public static BridgeToolSpec CreateImmediate<TArgs>(string name, Func<BridgeHub, TArgs, string> answer,
            Func<TArgs, string> validate = null) where TArgs : class, new()
        {
            if (answer == null)
                throw new ArgumentNullException("answer");
            BridgeToolSpec spec = Create(name, BridgeToolKind.Immediate, false, validate);
            spec.Answer = (hub, args) => answer(hub, (TArgs)args);
            return spec;
        }

        /// <summary>
        /// A tool whose args are read as <typeparamref name="TArgs"/>. Missing args are a new TArgs (the defaults).
        /// DataContractJsonSerializer runs neither constructors nor field initializers, so a TArgs with defaults sets
        /// them in an [OnDeserializing] method too, or fields left out by the client stay null / 0.
        /// <paramref name="validate"/> returns null when the args are acceptable, otherwise the bad_args message.
        /// </summary>
        public static BridgeToolSpec Create<TArgs>(string name, BridgeToolKind kind, bool needsSelection,
            Func<TArgs, string> validate = null) where TArgs : class, new()
        {
            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("A tool needs a name.", "name");
            return new BridgeToolSpec
            {
                Name = name,
                Kind = kind,
                NeedsSelection = needsSelection,
                ParseArgs = line =>
                {
                    // The serializer reads e.g. "args":[1] as an empty object, so the shape is checked first.
                    string raw;
                    if (BridgeJson.TryGetMemberRaw(line, "args", out raw) && raw != "null" && !raw.StartsWith("{", StringComparison.Ordinal))
                        throw new BridgeException(BridgeErrorCodes.BadArgs, "The args of " + name + " must be a JSON object.");
                    BridgeRequest<TArgs> request;
                    try
                    {
                        request = BridgeJson.FromJson<BridgeRequest<TArgs>>(line);
                    }
                    catch (FormatException ex)
                    {
                        throw new BridgeException(BridgeErrorCodes.BadArgs, "The args of " + name + " are not valid: " + ex.Message);
                    }

                    TArgs args = request.Args ?? new TArgs();
                    string problem = validate == null ? null : validate(args);
                    if (problem != null)
                        throw new BridgeException(BridgeErrorCodes.BadArgs, problem);
                    return args;
                }
            };
        }
    }

    /// <summary>Where the replies of one request go (one pipe connection). Send never throws; false = not delivered.</summary>
    public interface IBridgeReplySink
    {
        bool Send(string line);
    }

    public enum BridgeWorkState
    {
        Queued,
        Running,
        Done
    }

    /// <summary>A request accepted into the queue.</summary>
    public sealed class BridgeWork
    {
        internal BridgeWork()
        {
        }

        public string Id { get; internal set; }
        public BridgeToolSpec Tool { get; internal set; }
        public object Args { get; internal set; }
        public string RawArgs { get; internal set; }
        public string Privacy { get; internal set; }
        public double QueueTimeoutSeconds { get; internal set; }
        public double UserTimeoutSeconds { get; internal set; }
        public string ExpectDrawing { get; internal set; }
        public DateTime ReceivedUtc { get; internal set; }
        public DateTime? StartedUtc { get; internal set; }
        public BridgeWorkState State { get; internal set; }
        internal IBridgeReplySink Sink { get; set; }

        public T ArgsAs<T>() where T : class
        {
            return Args as T;
        }
    }

    /// <summary>What the request log keeps of a finished request besides status and timing.</summary>
    public sealed class BridgeOutcome
    {
        /// <summary>yes / no / esc / nothing_to_do / saved / cancelled, or null.</summary>
        public string Answer { get; set; }
        public Dictionary<string, double> Counts { get; set; }
        public string Snapshot { get; set; }
    }

    /// <summary>What the hello reply says about this CAD session. The provider runs on a pipe thread.</summary>
    public sealed class BridgeHelloInfo
    {
        public string Cad { get; set; }
        public string CadVersion { get; set; }
        public int Pid { get; set; }
        public string AddinVersion { get; set; }
        public string Drawing { get; set; }
    }

    /// <summary>What the queue knows about one request id (for cad_result).</summary>
    public sealed class BridgeLookup
    {
        public const string Queued = "queued";
        public const string Running = "running";
        public const string Done = "done";
        public const string Unknown = "unknown";

        public BridgeLookup(string state, int position, string tool, string finalLine, string reviewState = null, string reviewJson = null)
        {
            State = state;
            Position = position;
            Tool = tool;
            FinalLine = finalLine;
            ReviewState = reviewState;
            ReviewJson = reviewJson;
        }

        public string State { get; private set; }

        /// <summary>1-based position among the waiting requests when queued, otherwise 0.</summary>
        public int Position { get; private set; }

        /// <summary>The tool of a queued or running request.</summary>
        public string Tool { get; private set; }

        /// <summary>The final result or error line of a finished request.</summary>
        public string FinalLine { get; private set; }

        /// <summary>
        /// Where the review that a finished request opened stands (<see cref="BridgeReviewStates"/>), or null when the request
        /// opened none (phase C2 of docs/SIZING_REVIEW_PLAN.md). The request itself is done; the review ends later.
        /// </summary>
        public string ReviewState { get; private set; }

        /// <summary>The data object of the review state (what was written, or why it was abandoned), or null.</summary>
        public string ReviewJson { get; private set; }
    }

    /// <summary>
    /// The states of a review window that a request opened and left open (propose_rooms with review: the request returns
    /// review_open at once and frees the queue; the end is recorded later and read with cad_result).
    /// </summary>
    public static class BridgeReviewStates
    {
        public const string Open = "review_open";
        public const string Committed = "committed";
        public const string Cancelled = "cancelled";
        public const string Abandoned = "abandoned";

        public static bool IsKnown(string state)
        {
            return state == Open || state == Committed || state == Cancelled || state == Abandoned;
        }

        public static bool IsEnd(string state)
        {
            return state == Committed || state == Cancelled || state == Abandoned;
        }
    }

    // ---- Queue ----------------------------------------------------------------------------------------------

    /// <summary>
    /// FIFO of accepted requests, at most one running. Also keeps the final line of the last finished requests, for
    /// cad_result and for refusing a reused id. Thread-safe; it never sends anything itself.
    /// </summary>
    public sealed class BridgeQueue
    {
        private readonly object gate = new object();
        private readonly LinkedList<BridgeWork> waiting = new LinkedList<BridgeWork>();
        private readonly Dictionary<string, string> finals = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Queue<string> finalOrder = new Queue<string>();
        private readonly Dictionary<string, KeyValuePair<string, string>> reviews = new Dictionary<string, KeyValuePair<string, string>>(StringComparer.Ordinal);
        private readonly List<string> reviewOrder = new List<string>();
        private readonly Func<DateTime> utcNow;
        private BridgeWork running;

        public BridgeQueue(int capacity = 16, int finalsKept = 64, Func<DateTime> utcNow = null)
        {
            if (capacity < 1)
                throw new ArgumentOutOfRangeException("capacity");
            if (finalsKept < 1)
                throw new ArgumentOutOfRangeException("finalsKept");
            Capacity = capacity;
            FinalsKept = finalsKept;
            this.utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        public int Capacity { get; private set; }
        public int FinalsKept { get; private set; }

        public int WaitingCount
        {
            get { lock (gate) return waiting.Count; }
        }

        public BridgeWork Running
        {
            get { lock (gate) return running; }
        }

        /// <summary>True when the id is queued, running or among the kept finished requests.</summary>
        public bool IsKnown(string id)
        {
            lock (gate)
                return Find(id) != null || (running != null && running.Id == id) || finals.ContainsKey(id) || reviews.ContainsKey(id);
        }

        /// <summary>Queues the work and returns its 1-based position among the waiting requests.</summary>
        public int Enqueue(BridgeWork work)
        {
            lock (gate)
            {
                if (Find(work.Id) != null || (running != null && running.Id == work.Id) || finals.ContainsKey(work.Id) || reviews.ContainsKey(work.Id))
                    throw new BridgeException(BridgeErrorCodes.BadRequest, "The request id " + work.Id + " is already in use.");
                if (waiting.Count >= Capacity)
                    throw new BridgeException(BridgeErrorCodes.Busy,
                        "The queue is full (" + Capacity.ToString(CultureInfo.InvariantCulture) + " requests are waiting).");
                work.State = BridgeWorkState.Queued;
                waiting.AddLast(work);
                return waiting.Count;
            }
        }

        /// <summary>Removes a waiting request. Null when it is running (isRunning true), finished or unknown.</summary>
        public BridgeWork TryCancel(string id, out bool isRunning)
        {
            lock (gate)
            {
                isRunning = running != null && running.Id == id;
                LinkedListNode<BridgeWork> node = FindNode(id);
                if (node == null)
                    return null;
                waiting.Remove(node);
                node.Value.State = BridgeWorkState.Done;
                return node.Value;
            }
        }

        /// <summary>The oldest waiting request, now running; null when one is already running or none waits.</summary>
        public BridgeWork TakeNext()
        {
            lock (gate)
            {
                if (running != null || waiting.Count == 0)
                    return null;
                BridgeWork work = waiting.First.Value;
                waiting.RemoveFirst();
                work.State = BridgeWorkState.Running;
                work.StartedUtc = utcNow();
                running = work;
                return work;
            }
        }

        /// <summary>Removes and returns the waiting requests whose queue timeout has passed.</summary>
        public List<BridgeWork> TakeExpired()
        {
            List<BridgeWork> expired = new List<BridgeWork>();
            lock (gate)
            {
                DateTime now = utcNow();
                LinkedListNode<BridgeWork> node = waiting.First;
                while (node != null)
                {
                    LinkedListNode<BridgeWork> next = node.Next;
                    if ((now - node.Value.ReceivedUtc).TotalSeconds >= node.Value.QueueTimeoutSeconds)
                    {
                        waiting.Remove(node);
                        node.Value.State = BridgeWorkState.Done;
                        expired.Add(node.Value);
                    }

                    node = next;
                }
            }

            return expired;
        }

        /// <summary>Ends the running request and keeps its final line.</summary>
        public void Finish(BridgeWork work, string finalLine)
        {
            lock (gate)
            {
                if (running != work)
                    throw new InvalidOperationException("Request " + work.Id + " is not the running request.");
                running = null;
                work.State = BridgeWorkState.Done;
                KeepFinal(work.Id, finalLine);
            }
        }

        /// <summary>Keeps the final line of a request that ended without running (cancelled, busy).</summary>
        public void KeepFinal(string id, string finalLine)
        {
            lock (gate)
            {
                if (!finals.ContainsKey(id))
                    finalOrder.Enqueue(id);
                finals[id] = finalLine;
                while (finalOrder.Count > FinalsKept)
                    finals.Remove(finalOrder.Dequeue());
            }
        }

        public bool TryGetFinal(string id, out string finalLine)
        {
            lock (gate)
                return finals.TryGetValue(id ?? "", out finalLine);
        }

        /// <summary>How many reviews are remembered (open ones are dropped last).</summary>
        public const int ReviewsKept = 16;

        /// <summary>
        /// Records where the review opened by request <paramref name="id"/> stands (a late end: the request itself finished
        /// when it returned review_open). The newest end replaces the earlier state. When more than <see cref="ReviewsKept"/>
        /// reviews are kept the oldest ended one goes first, then the oldest open one.
        /// </summary>
        public void SetReview(string id, string state, string dataJson)
        {
            if (string.IsNullOrEmpty(id))
                throw new ArgumentException("A review needs the id of its request.", "id");
            if (!BridgeReviewStates.IsKnown(state))
                throw new ArgumentException("Unknown review state " + state + ".", "state");
            lock (gate)
            {
                if (!reviews.ContainsKey(id))
                    reviewOrder.Add(id);
                reviews[id] = new KeyValuePair<string, string>(state, string.IsNullOrWhiteSpace(dataJson) ? "{}" : dataJson);
                while (reviewOrder.Count > ReviewsKept)
                {
                    string drop = reviewOrder.FirstOrDefault(r => BridgeReviewStates.IsEnd(reviews[r].Key)) ?? reviewOrder[0];
                    reviewOrder.Remove(drop);
                    reviews.Remove(drop);
                }
            }
        }

        /// <summary>The state of a review opened by a request (null state when the request opened none).</summary>
        public bool TryGetReview(string id, out string state, out string dataJson)
        {
            lock (gate)
            {
                KeyValuePair<string, string> found;
                if (id != null && reviews.TryGetValue(id, out found))
                {
                    state = found.Key;
                    dataJson = found.Value;
                    return true;
                }
            }

            state = null;
            dataJson = null;
            return false;
        }

        public DateTime UtcNow()
        {
            return utcNow();
        }

        /// <summary>Where a request is now: queued (with its position), running, done (with its final line) or unknown.</summary>
        public BridgeLookup Lookup(string id)
        {
            lock (gate)
            {
                if (running != null && string.Equals(running.Id, id, StringComparison.Ordinal))
                    return new BridgeLookup(BridgeLookup.Running, 0, running.Tool.Name, null);
                int position = 1;
                foreach (BridgeWork work in waiting)
                {
                    if (string.Equals(work.Id, id, StringComparison.Ordinal))
                        return new BridgeLookup(BridgeLookup.Queued, position, work.Tool.Name, null);
                    position++;
                }

                string finalLine = null;
                KeyValuePair<string, string> review = default(KeyValuePair<string, string>);
                bool hasFinal = id != null && finals.TryGetValue(id, out finalLine);
                bool hasReview = id != null && reviews.TryGetValue(id, out review);
                if (hasFinal || hasReview)
                    return new BridgeLookup(BridgeLookup.Done, 0, null, hasFinal ? finalLine : null,
                        hasReview ? review.Key : null, hasReview ? review.Value : null);
                return new BridgeLookup(BridgeLookup.Unknown, 0, null, null);
            }
        }

        private BridgeWork Find(string id)
        {
            LinkedListNode<BridgeWork> node = FindNode(id);
            return node == null ? null : node.Value;
        }

        private LinkedListNode<BridgeWork> FindNode(string id)
        {
            for (LinkedListNode<BridgeWork> node = waiting.First; node != null; node = node.Next)
            {
                if (string.Equals(node.Value.Id, id, StringComparison.Ordinal))
                    return node;
            }

            return null;
        }
    }

    // ---- Hub ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Protocol handling between the pipe connections (any thread) and the CAD dispatcher (main thread): answers hello,
    /// validates and queues requests (ack), cancels, expires waiting requests (busy), and sends and logs the final
    /// result or error of each request exactly once. Replies are sent outside the queue lock; a sink must not block.
    /// </summary>
    public sealed class BridgeHub
    {
        private readonly Func<BridgeHelloInfo> helloProvider;
        private readonly Dictionary<string, BridgeToolSpec> tools = new Dictionary<string, BridgeToolSpec>(StringComparer.Ordinal);
        private readonly List<string> toolNames = new List<string>();
        private readonly BridgeLog log;
        private readonly object finishGate = new object();

        public BridgeHub(Func<BridgeHelloInfo> helloProvider, IEnumerable<BridgeToolSpec> toolTable, BridgeLog log = null,
            BridgeQueue queue = null, int sessionPid = 0)
        {
            if (helloProvider == null)
                throw new ArgumentNullException("helloProvider");
            this.helloProvider = helloProvider;
            foreach (BridgeToolSpec tool in toolTable ?? Enumerable.Empty<BridgeToolSpec>())
            {
                if (tools.ContainsKey(tool.Name))
                    throw new ArgumentException("Tool " + tool.Name + " is registered twice.", "toolTable");
                tools.Add(tool.Name, tool);
                toolNames.Add(tool.Name);
            }

            this.log = log;
            Queue = queue ?? new BridgeQueue();
            SessionPid = sessionPid;
        }

        public BridgeQueue Queue { get; private set; }
        public int SessionPid { get; private set; }

        public string[] ToolNames
        {
            get { return toolNames.ToArray(); }
        }

        public void HandleLine(BridgeLine line, IBridgeReplySink sink)
        {
            if (line == null)
                return;
            switch (line.Kind)
            {
                case BridgeLineKind.Oversized:
                    Reject(sink, null, null, null, BridgeErrorCodes.BadRequest, string.Format(CultureInfo.InvariantCulture,
                        "The message is larger than {0} bytes ({1} bytes); put large data in a file.",
                        BridgeProtocol.MaxLineBytes, line.ByteCount));
                    return;
                case BridgeLineKind.InvalidText:
                    Reject(sink, null, null, null, BridgeErrorCodes.BadRequest, "The message is not valid UTF-8.");
                    return;
                default:
                    HandleText(line.Text, sink);
                    return;
            }
        }

        public void HandleText(string text, IBridgeReplySink sink)
        {
            BridgeEnvelope envelope;
            try
            {
                envelope = BridgeJson.FromJson<BridgeEnvelope>(text);
            }
            catch (FormatException ex)
            {
                Reject(sink, null, null, null, BridgeErrorCodes.BadRequest, ex.Message);
                return;
            }

            if (envelope.Type == BridgeMessageTypes.Hello)
            {
                SendHello(sink);
                return;
            }

            string id = BridgeProtocol.IsValidId(envelope.Id) ? envelope.Id : null;
            if (envelope.V == null)
            {
                Reject(sink, id, envelope.Tool, null, BridgeErrorCodes.BadRequest, "The message has no protocol version \"v\".");
                return;
            }

            switch (envelope.Type)
            {
                case BridgeMessageTypes.Request:
                    HandleRequest(text, envelope, sink);
                    return;
                case BridgeMessageTypes.Cancel:
                    HandleCancel(envelope, sink);
                    return;
                default:
                    Reject(sink, id, envelope.Tool, null, BridgeErrorCodes.BadRequest,
                        "Unknown message type " + Quote(envelope.Type) + " (hello, request or cancel).");
                    return;
            }
        }

        /// <summary>Ends the waiting requests whose queue timeout passed with error busy. Returns how many.</summary>
        public int ExpireWaiting()
        {
            List<BridgeWork> expired = Queue.TakeExpired();
            foreach (BridgeWork work in expired)
            {
                string message = string.Format(CultureInfo.InvariantCulture,
                    "CAD stayed busy for more than {0} s; the request was not run.", work.QueueTimeoutSeconds);
                EndWithoutRunning(work, BridgeErrorCodes.Busy, message);
            }

            return expired.Count;
        }

        /// <summary>For the CAD dispatcher (main thread): the next request to run, or null.</summary>
        public BridgeWork TakeNext()
        {
            return Queue.TakeNext();
        }

        /// <summary>Sends a progress line for a request that has not finished. False when it has, or was not delivered.</summary>
        public bool Progress(BridgeWork work, string stage, string message = null)
        {
            if (!BridgeStages.IsKnown(stage))
                throw new ArgumentException("Unknown progress stage " + Quote(stage) + ".", "stage");
            if (work == null || work.State == BridgeWorkState.Done)
                return false;
            return SafeSend(work.Sink, BridgeMessages.Progress(work.Id, stage, message));
        }

        public void Succeed<T>(BridgeWork work, T data, BridgeOutcome outcome = null)
        {
            Succeed(work, BridgeJson.ToJson(data), outcome);
        }

        /// <summary>Ends the running request with a result. A result over the line limit becomes error failed.</summary>
        public void Succeed(BridgeWork work, string dataJson, BridgeOutcome outcome = null)
        {
            string line = BridgeMessages.Result(work.Id, dataJson);
            string status = "ok";
            string message = null;
            if (Encoding.UTF8.GetByteCount(line) + 1 > BridgeProtocol.MaxLineBytes)
            {
                status = BridgeErrorCodes.Failed;
                message = "The result is larger than the protocol limit of " +
                    BridgeProtocol.MaxLineBytes.ToString(CultureInfo.InvariantCulture) + " bytes.";
                line = BridgeMessages.Error(work.Id, BridgeErrorCodes.Failed, message);
            }

            FinishRunning(work, line, status, message, outcome);
        }

        /// <summary>
        /// Ends the running request with its result AND records that it left a review window open (state review_open): the
        /// request is done and the queue is free, the end of the review comes later through <see cref="EndReview"/> and is read
        /// with cad_result. A result over the line limit becomes error failed and opens no review.
        /// </summary>
        public void SucceedReview(BridgeWork work, string dataJson, BridgeOutcome outcome = null)
        {
            string line = BridgeMessages.Result(work.Id, dataJson);
            string status = "ok";
            string message = null;
            bool review = true;
            if (Encoding.UTF8.GetByteCount(line) + 1 > BridgeProtocol.MaxLineBytes)
            {
                status = BridgeErrorCodes.Failed;
                message = "The result is larger than the protocol limit of " +
                    BridgeProtocol.MaxLineBytes.ToString(CultureInfo.InvariantCulture) + " bytes.";
                line = BridgeMessages.Error(work.Id, BridgeErrorCodes.Failed, message);
                review = false;
            }

            FinishRunning(work, line, status, message, outcome, review);
        }

        /// <summary>
        /// The late end of a review that request <paramref name="id"/> opened: committed, cancelled or abandoned, with a data
        /// object (what was written, or why it was abandoned). Recorded for cad_result and written to the request log as an
        /// event of that request. The first end wins: a review that already ended is not changed. Returns false then.
        /// </summary>
        public bool EndReview(string id, string tool, string state, string dataJson, BridgeOutcome outcome = null)
        {
            if (!BridgeReviewStates.IsEnd(state))
                throw new ArgumentException("A review ends as committed, cancelled or abandoned, not " + Quote(state) + ".", "state");
            lock (finishGate)
            {
                string current;
                string currentData;
                if (Queue.TryGetReview(id, out current, out currentData) && BridgeReviewStates.IsEnd(current))
                    return false;
                Queue.SetReview(id, state, dataJson);
            }

            if (outcome == null)
                outcome = new BridgeOutcome();
            if (outcome.Answer == null)
                outcome.Answer = state;
            WriteLog(id, tool, null, "ok", null, outcome, null, null, "review_end");
            return true;
        }

        /// <summary>Ends the running request with an error.</summary>
        public void Fail(BridgeWork work, string code, string message, BridgeOutcome outcome = null)
        {
            if (!BridgeErrorCodes.IsKnown(code))
                throw new ArgumentException("Unknown error code " + Quote(code) + ".", "code");
            FinishRunning(work, BridgeMessages.Error(work.Id, code, message), code, message, outcome);
        }

        public bool TryGetFinal(string id, out string finalLine)
        {
            return Queue.TryGetFinal(id, out finalLine);
        }

        private void HandleRequest(string text, BridgeEnvelope envelope, IBridgeReplySink sink)
        {
            if (!BridgeProtocol.IsValidId(envelope.Id))
            {
                Reject(sink, null, envelope.Tool, null, BridgeErrorCodes.BadRequest,
                    "A request needs an id of 1 to 64 characters A-Z, a-z, 0-9, '.', '_' or '-'.");
                return;
            }

            string id = envelope.Id;
            string rawArgs;
            BridgeJson.TryGetMemberRaw(text, "args", out rawArgs);
            if (!BridgeProtocol.IsSupported(envelope.V.Value))
            {
                Reject(sink, id, envelope.Tool, rawArgs, BridgeErrorCodes.Version, string.Format(CultureInfo.InvariantCulture,
                    "Protocol version {0} is not supported (this add-in speaks {1}). Restart CAD with the new add-in.",
                    envelope.V.Value, string.Join(", ", BridgeProtocol.SupportedVersions)));
                return;
            }

            if (string.IsNullOrEmpty(envelope.Tool))
            {
                Reject(sink, id, null, rawArgs, BridgeErrorCodes.BadRequest, "The request names no tool.");
                return;
            }

            BridgeToolSpec tool;
            if (!tools.TryGetValue(envelope.Tool, out tool))
            {
                Reject(sink, id, envelope.Tool, rawArgs, BridgeErrorCodes.UnknownTool,
                    "Unknown tool " + Quote(envelope.Tool) + ". Tools: " + string.Join(", ", toolNames) + ".");
                return;
            }

            string problem = CheckEnvelope(envelope);
            if (problem != null)
            {
                Reject(sink, id, tool.Name, rawArgs, BridgeErrorCodes.BadRequest, problem);
                return;
            }

            if (Queue.IsKnown(id))
            {
                Reject(sink, id, tool.Name, rawArgs, BridgeErrorCodes.BadRequest, "The request id " + id + " is already in use.");
                return;
            }

            object args;
            try
            {
                args = tool.ParseArgs(text);
            }
            catch (BridgeException ex)
            {
                Reject(sink, id, tool.Name, rawArgs, ex.Code, ex.Message);
                return;
            }

            if (tool.Kind == BridgeToolKind.Immediate)
            {
                AnswerImmediately(tool, id, args, rawArgs, sink);
                return;
            }

            BridgeWork work = new BridgeWork
            {
                Id = id,
                Tool = tool,
                Args = args,
                RawArgs = rawArgs,
                Privacy = envelope.Privacy,
                QueueTimeoutSeconds = envelope.QueueTimeoutSeconds ?? BridgeProtocol.DefaultQueueTimeoutSeconds,
                UserTimeoutSeconds = envelope.UserTimeoutSeconds ?? BridgeProtocol.DefaultUserTimeoutSeconds,
                ExpectDrawing = envelope.ExpectDrawing,
                ReceivedUtc = Queue.UtcNow(),
                Sink = sink
            };

            int position;
            try
            {
                position = Queue.Enqueue(work);
            }
            catch (BridgeException ex)
            {
                Reject(sink, id, tool.Name, rawArgs, ex.Code, ex.Message);
                return;
            }

            SafeSend(sink, BridgeMessages.Ack(id, position));
        }

        // An Immediate tool: ack (position 0) and its result on this thread. Its final line is not kept, so the 64 kept
        // results of real requests are not pushed out by cad_result calls.
        private void AnswerImmediately(BridgeToolSpec tool, string id, object args, string rawArgs, IBridgeReplySink sink)
        {
            DateTime received = Queue.UtcNow();
            SafeSend(sink, BridgeMessages.Ack(id, 0));
            string line;
            string status = "ok";
            string message = null;
            try
            {
                line = BridgeMessages.Result(id, tool.Answer(this, args));
                if (Encoding.UTF8.GetByteCount(line) + 1 > BridgeProtocol.MaxLineBytes)
                {
                    status = BridgeErrorCodes.Failed;
                    message = "The result is larger than the protocol limit of " +
                        BridgeProtocol.MaxLineBytes.ToString(CultureInfo.InvariantCulture) + " bytes.";
                    line = BridgeMessages.Error(id, status, message);
                }
            }
            catch (BridgeException ex)
            {
                status = BridgeErrorCodes.IsKnown(ex.Code) ? ex.Code : BridgeErrorCodes.Failed;
                message = ex.Message;
                line = BridgeMessages.Error(id, status, message);
            }
            catch (Exception ex)
            {
                status = BridgeErrorCodes.Failed;
                message = ex.GetType().Name + ": " + ex.Message;
                line = BridgeMessages.Error(id, status, message);
            }

            SafeSend(sink, line);
            WriteLog(id, tool.Name, rawArgs, status, message, null, received, received);
        }

        private static string CheckEnvelope(BridgeEnvelope envelope)
        {
            if (envelope.Privacy == null)
                return "The request has no privacy mode (normal, redact or numbers_only).";
            if (!BridgePrivacy.IsKnown(envelope.Privacy))
                return "Unknown privacy mode " + Quote(envelope.Privacy) + " (normal, redact or numbers_only).";
            if (envelope.QueueTimeoutSeconds.HasValue && !InRange(envelope.QueueTimeoutSeconds.Value, BridgeProtocol.MaxQueueTimeoutSeconds))
                return "queue_timeout_s must be more than 0 and at most " +
                    BridgeProtocol.MaxQueueTimeoutSeconds.ToString(CultureInfo.InvariantCulture) + ".";
            if (envelope.UserTimeoutSeconds.HasValue && !InRange(envelope.UserTimeoutSeconds.Value, BridgeProtocol.MaxUserTimeoutSeconds))
                return "user_timeout_s must be more than 0 and at most " +
                    BridgeProtocol.MaxUserTimeoutSeconds.ToString(CultureInfo.InvariantCulture) + ".";
            if (envelope.ExpectDrawing != null && envelope.ExpectDrawing.Length > 260)
                return "expect_drawing is too long.";
            return null;
        }

        private static bool InRange(double value, double max)
        {
            return !double.IsNaN(value) && value > 0 && value <= max;
        }

        private void HandleCancel(BridgeEnvelope envelope, IBridgeReplySink sink)
        {
            if (!BridgeProtocol.IsValidId(envelope.Id))
            {
                Reject(sink, null, null, null, BridgeErrorCodes.BadRequest, "A cancel needs the id of the request.");
                return;
            }

            bool isRunning;
            BridgeWork work = Queue.TryCancel(envelope.Id, out isRunning);
            if (work != null)
                EndWithoutRunning(work, BridgeErrorCodes.Cancelled, "The request was cancelled before it ran.");
        }

        private void SendHello(IBridgeReplySink sink)
        {
            BridgeHelloInfo info;
            try
            {
                info = helloProvider() ?? new BridgeHelloInfo();
            }
            catch (Exception ex)
            {
                SafeSend(sink, BridgeMessages.Error(null, BridgeErrorCodes.Failed, "The CAD session could not describe itself: " + ex.Message));
                return;
            }

            SafeSend(sink, BridgeJson.ToJson(new BridgeHelloReply
            {
                Cad = info.Cad ?? "",
                CadVersion = info.CadVersion ?? "",
                Pid = info.Pid,
                AddinVersion = info.AddinVersion ?? "",
                Protocols = BridgeProtocol.SupportedVersions,
                Tools = ToolNames,
                Drawing = info.Drawing ?? ""
            }));
        }

        private void EndWithoutRunning(BridgeWork work, string code, string message)
        {
            string line = BridgeMessages.Error(work.Id, code, message);
            Queue.KeepFinal(work.Id, line);
            SafeSend(work.Sink, line);
            WriteLog(work.Id, work.Tool.Name, work.RawArgs, code, message, null, work.ReceivedUtc, null);
        }

        private void FinishRunning(BridgeWork work, string line, string status, string message, BridgeOutcome outcome, bool reviewOpen = false)
        {
            if (work == null)
                throw new ArgumentNullException("work");
            lock (finishGate)
            {
                if (work.State != BridgeWorkState.Running)
                    throw new InvalidOperationException("Request " + work.Id + " is not running.");
                Queue.Finish(work, line);
                if (reviewOpen)
                    Queue.SetReview(work.Id, BridgeReviewStates.Open, "{}");
            }

            SafeSend(work.Sink, line);
            WriteLog(work.Id, work.Tool.Name, work.RawArgs, status, message, outcome, work.ReceivedUtc, work.StartedUtc);
        }

        private void Reject(IBridgeReplySink sink, string id, string tool, string rawArgs, string code, string message)
        {
            SafeSend(sink, BridgeMessages.Error(id, code, message));
            WriteLog(id, tool, rawArgs, code, message, null, null, null);
        }

        private void WriteLog(string id, string tool, string rawArgs, string status, string message, BridgeOutcome outcome,
            DateTime? receivedUtc, DateTime? startedUtc, string eventName = null)
        {
            if (log == null)
                return;
            DateTime now = Queue.UtcNow();
            BridgeLogEntry entry = new BridgeLogEntry
            {
                Session = SessionPid,
                Id = id,
                Event = eventName,
                Tool = tool,
                Status = status,
                Message = message,
                Answer = outcome == null ? null : outcome.Answer,
                Counts = outcome == null ? null : outcome.Counts,
                Snapshot = outcome == null ? null : outcome.Snapshot,
                DurationMs = receivedUtc.HasValue ? (long?)Math.Round((now - receivedUtc.Value).TotalMilliseconds) : null,
                QueueMs = receivedUtc.HasValue && startedUtc.HasValue
                    ? (long?)Math.Round((startedUtc.Value - receivedUtc.Value).TotalMilliseconds)
                    : null
            };
            log.Append(entry, rawArgs, now);
        }

        private static bool SafeSend(IBridgeReplySink sink, string line)
        {
            if (sink == null)
                return false;
            try
            {
                return sink.Send(line);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string Quote(string value)
        {
            return value == null ? "(none)" : "\"" + (value.Length > 40 ? value.Substring(0, 40) + "..." : value) + "\"";
        }
    }

    // ---- Request log ----------------------------------------------------------------------------------------

    [DataContract]
    public sealed class BridgeLogEntry
    {
        [DataMember(Name = "time", Order = 0)] public string Time;
        [DataMember(Name = "session", Order = 1)] public int Session;
        [DataMember(Name = "id", Order = 2, EmitDefaultValue = false)] public string Id;
        [DataMember(Name = "tool", Order = 3, EmitDefaultValue = false)] public string Tool;
        [DataMember(Name = "status", Order = 4)] public string Status;
        [DataMember(Name = "answer", Order = 5, EmitDefaultValue = false)] public string Answer;
        [DataMember(Name = "message", Order = 6, EmitDefaultValue = false)] public string Message;
        [DataMember(Name = "duration_ms", Order = 7, EmitDefaultValue = false)] public long? DurationMs;
        [DataMember(Name = "queue_ms", Order = 8, EmitDefaultValue = false)] public long? QueueMs;
        [DataMember(Name = "counts", Order = 9, EmitDefaultValue = false)] public Dictionary<string, double> Counts;
        [DataMember(Name = "snapshot", Order = 10, EmitDefaultValue = false)] public string Snapshot;
        [DataMember(Name = "args_omitted_bytes", Order = 11, EmitDefaultValue = false)] public int? ArgsOmittedBytes;

        /// <summary>"review_end" for the late end of a review (committed / cancelled / abandoned, in Answer); null for a request.</summary>
        [DataMember(Name = "event", Order = 12, EmitDefaultValue = false)] public string Event;
    }

    /// <summary>
    /// The request log: one JSON line per request in &lt;directory&gt;\&lt;local date&gt;.jsonl, with the args as the client
    /// sent them (map, layers, settings; tools take no geometry). Several CAD processes may append to the same file.
    /// A log that cannot be written never fails a request.
    /// </summary>
    public sealed class BridgeLog
    {
        public const int MaxArgsChars = 64 * 1024;
        private readonly object gate = new object();

        public BridgeLog(string directory)
        {
            if (string.IsNullOrEmpty(directory))
                throw new ArgumentException("The log needs a folder.", "directory");
            Directory = directory;
        }

        public string Directory { get; private set; }

        /// <summary>The last write error, or null.</summary>
        public string LastError { get; private set; }

        public string PathFor(DateTime utc)
        {
            return Path.Combine(Directory, utc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".jsonl");
        }

        public bool Append(BridgeLogEntry entry, string rawArgs, DateTime utc)
        {
            entry.Time = utc.ToLocalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);
            string args = null;
            if (rawArgs != null)
            {
                if (rawArgs.Length <= MaxArgsChars && BridgeJson.IsSingleValue(rawArgs))
                    args = rawArgs.Trim();
                else
                    entry.ArgsOmittedBytes = Encoding.UTF8.GetByteCount(rawArgs);
            }

            string json = BridgeJson.ToJson(entry);
            if (args != null)
                json = BridgeJson.AppendMember(json, "args", args);
            byte[] bytes = BridgeFrame.Encode(json);
            lock (gate)
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        System.IO.Directory.CreateDirectory(Directory);
                        using (FileStream stream = new FileStream(PathFor(utc), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                            stream.Write(bytes, 0, bytes.Length);
                        LastError = null;
                        return true;
                    }
                    catch (IOException ex)
                    {
                        LastError = ex.Message;
                        System.Threading.Thread.Sleep(20);
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        LastError = ex.Message;
                        return false;
                    }
                }
            }

            return false;
        }
    }

    // ---- Session file and paths -----------------------------------------------------------------------------

    [DataContract]
    public sealed class BridgeSessionInfo
    {
        [DataMember(Name = "cad", Order = 0)] public string Cad;
        [DataMember(Name = "version", Order = 1)] public string Version;
        [DataMember(Name = "pid", Order = 2)] public int Pid;
        [DataMember(Name = "pipe", Order = 3)] public string Pipe;
        [DataMember(Name = "started", Order = 4)] public string Started;
    }

    /// <summary>
    /// %LOCALAPPDATA%\HvacAiCad\bridge\sessions\&lt;pid&gt;.json, written by HVACAIBRIDGE Start and removed by Stop. The
    /// Python client lists these files and ignores those whose pid is dead or does not answer hello.
    /// </summary>
    public static class BridgeSessionFile
    {
        public static string PathFor(string directory, int pid)
        {
            return Path.Combine(directory, pid.ToString(CultureInfo.InvariantCulture) + ".json");
        }

        public static BridgeSessionInfo Describe(string cad, string cadVersion, int pid, string pipeName, DateTime startedUtc)
        {
            return new BridgeSessionInfo
            {
                Cad = cad,
                Version = cadVersion,
                Pid = pid,
                Pipe = BridgeProtocol.PipePath(pipeName),
                Started = startedUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
            };
        }

        /// <summary>Writes the file through a temporary file, so a reader never sees half of it. Returns its path.</summary>
        public static string Write(string directory, BridgeSessionInfo info)
        {
            Directory.CreateDirectory(directory);
            string path = PathFor(directory, info.Pid);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, BridgeJson.ToJson(info), new UTF8Encoding(false));
            try
            {
                if (File.Exists(path))
                    File.Replace(temp, path, null);
                else
                    File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }

            return path;
        }

        public static BridgeSessionInfo Read(string path)
        {
            return BridgeJson.FromJson<BridgeSessionInfo>(File.ReadAllText(path, Encoding.UTF8));
        }

        /// <summary>Removes the file of this pid. False when there was none.</summary>
        public static bool Delete(string directory, int pid)
        {
            string path = PathFor(directory, pid);
            if (!File.Exists(path))
                return false;
            File.Delete(path);
            return true;
        }
    }

    public static class BridgePaths
    {
        /// <summary>
        /// Replaces %LOCALAPPDATA%\HvacAiCad for the bridge's sessions, log and work files when set (tests use it, so
        /// they never write into the user's folders; the Python client honours the same variable).
        /// </summary>
        public const string HomeVariable = "HVACAI_BRIDGE_HOME";

        /// <summary>
        /// %LOCALAPPDATA%\HvacAiCad, or the folder in HVACAI_BRIDGE_HOME. In test mode (HVACAI_TEST=1) without
        /// HVACAI_BRIDGE_HOME it is &lt;HVACAI_TEST_WORK&gt;\bridge-home, so a test run (the scripted suites too) never writes
        /// into the user's folder.
        /// </summary>
        public static string Home
        {
            get
            {
                string over = Environment.GetEnvironmentVariable(HomeVariable);
                if (!string.IsNullOrWhiteSpace(over))
                    return Path.GetFullPath(over.Trim());
                string testWork = Environment.GetEnvironmentVariable("HVACAI_TEST_WORK");
                if (Environment.GetEnvironmentVariable("HVACAI_TEST") == "1" && !string.IsNullOrWhiteSpace(testWork))
                    return Path.Combine(Path.GetFullPath(testWork.Trim()), "bridge-home");
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HvacAiCad");
            }
        }

        /// <summary>work\bridge\&lt;id&gt;: the snapshot folder of one cad_selection(snapshot=true) request.</summary>
        public static string SnapshotFolder(string requestId)
        {
            if (!IsFolderId(requestId))
                throw new ArgumentException("Not a request id.", "requestId");
            return Path.Combine(WorkDirectory, requestId);
        }

        /// <summary>A request id that is safe as one folder name (no "." or ".." that would leave workridge).</summary>
        public static bool IsFolderId(string requestId)
        {
            return BridgeProtocol.IsValidId(requestId) && requestId.Trim('.').Length > 0 && !requestId.Contains("..");
        }

        /// <summary>%LOCALAPPDATA%\HvacAiCad\bridge (shared with the Python side).</summary>
        public static string Root
        {
            get { return Path.Combine(Home, "bridge"); }
        }

        /// <summary>%LOCALAPPDATA%\HvacAiCad\work\bridge: snapshots of cad_selection, one folder per request id.</summary>
        public static string WorkDirectory
        {
            get { return Path.Combine(Home, "work", "bridge"); }
        }

        public static string SessionsDirectory
        {
            get { return Path.Combine(Root, "sessions"); }
        }

        public static string LogDirectory
        {
            get { return Path.Combine(Root, "log"); }
        }
    }

    // ---- Settings (HVACAIBRIDGE.settings) -------------------------------------------------------------------

    /// <summary>
    /// The remembered HVACAIBRIDGE options (%APPDATA%\HvacAiCadAddin\HVACAIBRIDGE.settings): only autostart, off by
    /// default (decision 29/11: the bridge is started by hand). Unknown lines are ignored.
    /// </summary>
    public sealed class BridgeSettings
    {
        public const string FileName = "HVACAIBRIDGE.settings";

        public bool Autostart { get; set; }

        public static BridgeSettings CreateDefault()
        {
            return new BridgeSettings { Autostart = false };
        }

        public string Serialize()
        {
            return "autostart=" + (Autostart ? "1" : "0") + "\r\n";
        }

        public static BridgeSettings Deserialize(string text)
        {
            BridgeSettings settings = CreateDefault();
            foreach (string raw in (text ?? "").Split('\n'))
            {
                int equals = raw.IndexOf('=');
                if (equals <= 0)
                    continue;
                string key = raw.Substring(0, equals).Trim();
                string value = raw.Substring(equals + 1).Trim();
                if (!string.Equals(key, "autostart", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "on", StringComparison.OrdinalIgnoreCase))
                    settings.Autostart = true;
                else if (value == "0" || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "off", StringComparison.OrdinalIgnoreCase))
                    settings.Autostart = false;
            }

            return settings;
        }
    }

    // ---- JSON writer for result data ------------------------------------------------------------------------

    /// <summary>
    /// Compact JSON for result data whose shape follows the drawing (the read tools). The protocol messages stay
    /// DataContract types; this only builds the "data" value. Numbers are written invariantly ("R"), NaN and infinity
    /// become null, strings are escaped (quote, backslash, control characters, U+2028/U+2029), so the text is always
    /// one line. Misuse (a value without a name inside an object, an unclosed container) throws.
    /// </summary>
    public sealed class BridgeJsonWriter
    {
        private readonly StringBuilder text = new StringBuilder();
        private readonly Stack<Frame> frames = new Stack<Frame>();
        private bool afterName;

        public BridgeJsonWriter BeginObject()
        {
            BeforeValue();
            text.Append('{');
            frames.Push(new Frame { IsObject = true });
            return this;
        }

        public BridgeJsonWriter EndObject()
        {
            return End(true, '}');
        }

        public BridgeJsonWriter BeginArray()
        {
            BeforeValue();
            text.Append('[');
            frames.Push(new Frame { IsObject = false });
            return this;
        }

        public BridgeJsonWriter EndArray()
        {
            return End(false, ']');
        }

        public BridgeJsonWriter Name(string name)
        {
            if (frames.Count == 0 || !frames.Peek().IsObject || afterName)
                throw new InvalidOperationException("A name is only valid inside an object, before its value.");
            Frame frame = frames.Peek();
            if (frame.HasItem)
                text.Append(',');
            frame.HasItem = true;
            AppendString(name ?? "");
            text.Append(':');
            afterName = true;
            return this;
        }

        public BridgeJsonWriter String(string value)
        {
            BeforeValue();
            if (value == null)
                text.Append("null");
            else
                AppendString(value);
            return this;
        }

        public BridgeJsonWriter Number(double value)
        {
            BeforeValue();
            if (double.IsNaN(value) || double.IsInfinity(value))
                text.Append("null");
            else
                text.Append(value.ToString("R", CultureInfo.InvariantCulture));
            return this;
        }

        public BridgeJsonWriter Number(long value)
        {
            BeforeValue();
            text.Append(value.ToString(CultureInfo.InvariantCulture));
            return this;
        }

        public BridgeJsonWriter Bool(bool value)
        {
            BeforeValue();
            text.Append(value ? "true" : "false");
            return this;
        }

        public BridgeJsonWriter Null()
        {
            BeforeValue();
            text.Append("null");
            return this;
        }

        /// <summary>Writes a JSON value that is already text (for example a stored result line).</summary>
        public BridgeJsonWriter Raw(string json)
        {
            if (!BridgeJson.IsSingleValue(json) || json.IndexOf('\n') >= 0 || json.IndexOf('\r') >= 0)
                throw new ArgumentException("Not one JSON value on one line.", "json");
            BeforeValue();
            text.Append(json.Trim());
            return this;
        }

        public BridgeJsonWriter Prop(string name, string value)
        {
            return Name(name).String(value);
        }

        public BridgeJsonWriter Prop(string name, double value)
        {
            return Name(name).Number(value);
        }

        public BridgeJsonWriter Prop(string name, long value)
        {
            return Name(name).Number(value);
        }

        public BridgeJsonWriter Prop(string name, bool value)
        {
            return Name(name).Bool(value);
        }

        public BridgeJsonWriter PropRaw(string name, string json)
        {
            return Name(name).Raw(json);
        }

        /// <summary>An array of two or more numbers, e.g. a point.</summary>
        public BridgeJsonWriter Numbers(params double[] values)
        {
            BeginArray();
            foreach (double value in values)
                Number(value);
            return EndArray();
        }

        /// <summary>{"name": count, ...} in the dictionary's order.</summary>
        public BridgeJsonWriter Counts(IEnumerable<KeyValuePair<string, int>> counts)
        {
            BeginObject();
            foreach (KeyValuePair<string, int> pair in counts)
                Prop(pair.Key, (long)pair.Value);
            return EndObject();
        }

        /// <summary>The finished JSON. Throws when a container is still open.</summary>
        public override string ToString()
        {
            if (frames.Count != 0 || afterName || text.Length == 0)
                throw new InvalidOperationException("The JSON value is not complete.");
            return text.ToString();
        }

        private BridgeJsonWriter End(bool isObject, char close)
        {
            if (frames.Count == 0 || frames.Peek().IsObject != isObject || afterName)
                throw new InvalidOperationException("Unbalanced JSON container.");
            frames.Pop();
            text.Append(close);
            return this;
        }

        private void BeforeValue()
        {
            if (afterName)
            {
                afterName = false;
                return;
            }

            if (frames.Count == 0)
            {
                if (text.Length > 0)
                    throw new InvalidOperationException("The JSON value is already complete.");
                return;
            }

            Frame frame = frames.Peek();
            if (frame.IsObject)
                throw new InvalidOperationException("A value inside an object needs a name.");
            if (frame.HasItem)
                text.Append(',');
            frame.HasItem = true;
        }

        private void AppendString(string value)
        {
            text.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': text.Append("\\\""); break;
                    case '\\': text.Append("\\\\"); break;
                    case '\n': text.Append("\\n"); break;
                    case '\r': text.Append("\\r"); break;
                    case '\t': text.Append("\\t"); break;
                    case '\u2028': text.Append("\\u2028"); break;
                    case '\u2029': text.Append("\\u2029"); break;
                    default:
                        if (c < ' ')
                            text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            text.Append(c);
                        break;
                }
            }

            text.Append('"');
        }

        private sealed class Frame
        {
            public bool IsObject;
            public bool HasItem;
        }
    }

    // ---- Read tools: names, args, table ---------------------------------------------------------------------

    public static class BridgeToolNames
    {
        public const string DrawingInfo = "cad_drawing_info";
        public const string Selection = "cad_selection";
        public const string Tagged = "cad_tagged";
        public const string Result = "cad_result";

        /// <summary>
        /// HVACNORM on a snapshot of cad_selection(snapshot=true) that the MCP server already ran mep_normalize.py on
        /// (the Python tool propose_norm sends it); preview + Yes/No, one undo group.
        /// </summary>
        public const string ApplyNorm = "apply_norm";

        /// <summary>HVACDUCTLINE on the pickfirst set: the user picks the fan / AHU end, preview + Yes/No, one undo group.</summary>
        public const string ProposeDuctLine = "propose_ductline";

        /// <summary>HVACQTO on the pickfirst set: the CAD Save dialog every time; no change to the drawing.</summary>
        public const string ExportBoq = "export_boq";

        /// <summary>
        /// HVACROOMS on a snapshot of cad_selection(snapshot=true) that the MCP server already ran arch_rooms.py on (the
        /// Python tool propose_rooms sends it); preview + Yes/No, one undo group (step 6).
        /// </summary>
        public const string ApplyRooms = "apply_rooms";

        /// <summary>
        /// HVACLOAD on a snapshot whose room outlines the MCP server already ran heat_load.py on (the Python tool
        /// propose_loads sends it); summary table + Yes/No, one undo group, the CSV as HVACLOAD (step 6).
        /// </summary>
        public const string ApplyLoads = "apply_loads";

        /// <summary>HVACPLACEUNITS on the selected room outlines: preview + Yes/No, one undo group (step 6).</summary>
        public const string ProposeUnits = "propose_units";

        /// <summary>HVACROUTEDRAFT on the selected unit blocks: target picked / shaft / point, preview + Yes/No (step 6).</summary>
        public const string ProposeRoutes = "propose_routes";

        /// <summary>
        /// HVACLOADUNITS on the selected room outlines (phase D2 of docs/SIZING_REVIEW_PLAN.md): heat_load.py runs in the add-in, the
        /// loads and the indoor units are written as DRAFTS, the review window opens and the request answers review_open at once;
        /// the end (committed / cancelled / abandoned) is read with cad_result, as for propose_rooms.
        /// </summary>
        public const string ProposeLoadUnits = "propose_load_units";

        /// <summary>
        /// HVACWATERSIZE on the selected network lines (phase E of docs/SIZING_REVIEW_PLAN.md): the plant end is picked or given, the
        /// B2 table opens in CAD for the user, who edits the loads and sizes and Applies there (the AI never decides a size).
        /// </summary>
        public const string ProposeWaterSizes = "propose_water_sizes";

        /// <summary>
        /// Moves one selected placed unit (or a draft unit of an open review) with the parts of its assembly (unit-families plan U5): to a picked or
        /// given point, or against a side of its room; preview + Yes/No, one undo group.
        /// </summary>
        public const string MoveUnit = "move_unit";

        /// <summary>
        /// HVACMEPRISER (docs/MEP_RISER_PLAN.md, step R4): duct / water / drain risers through a shaft. The AI passes the kind, pair or single, the
        /// system settings and the name / height / demand of the floors; the user picks the floors and the shaft in CAD, edits and Applies the
        /// riser table there and answers the last Yes/No. The AI never decides a size.
        /// </summary>
        public const string ProposeRisers = "propose_risers";

        /// <summary>
        /// Reads the rows, flags and summary of the review window that a request opened and that is still open (propose_rooms or
        /// propose_load_units; plan P1 of docs/AI_EDIT_FLEX_PLAN.md). Changes nothing.
        /// </summary>
        public const string ReviewRead = "review_read";

        /// <summary>
        /// Edits an open review window with its own operations (the ops of the review scripts, without commit / cancel, which stay the user's
        /// buttons), in HVACAIRUN: one undo group per call; the window shows the change (plan P1).
        /// </summary>
        public const string ReviewEdit = "review_edit";

        /// <summary>Test mode only (HVACAI_TEST=1): a command tool that asks Yes/No in HVACAIRUN and changes nothing.</summary>
        public const string TestConfirm = "test_confirm";

        /// <summary>
        /// Test mode only: ends the open room review as the user would (action commit = the Commit button, cancel = Cancel) or
        /// erases every draft (action erase = E or U in the drawing, so the review ends as abandoned).
        /// </summary>
        public const string TestReview = "test_review";
    }

    [DataContract]
    public sealed class BridgeNoArgs
    {
    }

    [DataContract]
    public sealed class BridgeSelectionArgs
    {
        /// <summary>Also write a DXF snapshot of the selection with handles.json into work\bridge\&lt;id&gt;\.</summary>
        [DataMember(Name = "snapshot", EmitDefaultValue = false)] public bool Snapshot;
    }

    [DataContract]
    public sealed class BridgeTaggedArgs
    {
        [DataMember(Name = "kind", EmitDefaultValue = false)] public string Kind;

        /// <summary>Optional [x1, y1, x2, y2]: only objects whose extents centre lies inside.</summary>
        [DataMember(Name = "region", EmitDefaultValue = false)] public double[] Region;

        /// <summary>At most this many items (default 2000, at most 20000); the result says when it was cut.</summary>
        [DataMember(Name = "limit", EmitDefaultValue = false)] public int? Limit;

        public int EffectiveLimit
        {
            get { return Limit ?? BridgeTools.DefaultTaggedLimit; }
        }
    }

    [DataContract]
    public sealed class BridgeTestReviewArgs
    {
        [DataMember(Name = "action", EmitDefaultValue = false)] public string Action;

        /// <summary>Which review: rooms (default, HVACROOMS) or load_units (HVACLOADUNITS, phase D2).</summary>
        [DataMember(Name = "kind", EmitDefaultValue = false)] public string Kind;

        public bool IsLoadUnits
        {
            get { return Kind == "load_units"; }
        }
    }

    [DataContract]
    public sealed class BridgeResultArgs
    {
        [DataMember(Name = "id", EmitDefaultValue = false)] public string Id;
    }

    /// <summary>review_read (plan P1): the review id (the id of the request that opened the review).</summary>
    [DataContract]
    public sealed class BridgeReviewReadArgs
    {
        [DataMember(Name = "review_id", EmitDefaultValue = false)] public string ReviewId;
        [DataMember(Name = "kind", EmitDefaultValue = false)] public string Kind;
    }

    /// <summary>review_edit (plan P1): the review id and the operations, run in order (a refused one is reported, the others still run).</summary>
    [DataContract]
    public sealed class BridgeReviewEditArgs
    {
        public const int MaxOps = 50;

        [DataMember(Name = "review_id", EmitDefaultValue = false)] public string ReviewId;
        [DataMember(Name = "kind", EmitDefaultValue = false)] public string Kind;
        [DataMember(Name = "ops", EmitDefaultValue = false)] public BridgeReviewOpArgs[] Ops;
    }

    /// <summary>
    /// One operation of review_edit: the fields of the review scripts (ReviewOp of HVACREVIEW, LoadUnitsOp of HVACLOADUNITS) in one shape;
    /// each review reads the fields of its own operations.
    /// </summary>
    [DataContract]
    public sealed class BridgeReviewOpArgs
    {
        /// <summary>The operations of the room review (HVACREVIEW).</summary>
        public static readonly string[] RoomOps = { "rename", "shaft", "set_type", "delete", "move_vertex" };

        /// <summary>The operations of the loads and units review (HVACLOADUNITS).</summary>
        public static readonly string[] LoadUnitsOps =
        {
            "set_type", "set_wm2", "set_safety", "set_model", "auto_model", "skip", "reset_units", "move_unit", "set_family", "set_variant", "set_flex",
            "set_offset", "move_part", "reconnect_flex", "set_reach", "set_wall", "set_gap_along", "set_gap_across", "set_rows", "set_facing", "set_gap_back"
        };

        [DataMember(Name = "op", EmitDefaultValue = false)] public string Op;
        [DataMember(Name = "id", EmitDefaultValue = false)] public string Id;
        [DataMember(Name = "name", EmitDefaultValue = false)] public string Name;
        [DataMember(Name = "kind", EmitDefaultValue = false)] public string Kind;
        [DataMember(Name = "type", EmitDefaultValue = false)] public string Type;
        [DataMember(Name = "value", EmitDefaultValue = false)] public double? Value;
        [DataMember(Name = "index", EmitDefaultValue = false)] public int? Index;
        [DataMember(Name = "count", EmitDefaultValue = false)] public int? Count;
        [DataMember(Name = "model", EmitDefaultValue = false)] public double? Model;
        [DataMember(Name = "family", EmitDefaultValue = false)] public string Family;
        [DataMember(Name = "variant", EmitDefaultValue = false)] public string Variant;
        [DataMember(Name = "x", EmitDefaultValue = false)] public double? X;
        [DataMember(Name = "y", EmitDefaultValue = false)] public double? Y;

        /// <summary>move_part (plan P2): the part id of the assembly (p4).</summary>
        [DataMember(Name = "part", EmitDefaultValue = false)] public string Part;

        /// <summary>move_unit (plan P3): keep the supply diffusers where they are, the rigid duct takes the move.</summary>
        [DataMember(Name = "keep_diffusers", EmitDefaultValue = false)] public bool? KeepDiffusers;

        /// <summary>set_facing (plan F2 of docs/UNIT_FACING_PLAN.md): same | face | back; left out or empty clears (the project's / the room type's).</summary>
        [DataMember(Name = "facing", EmitDefaultValue = false)] public string Facing;
    }

    // ---- Proposal tools: args (docs/PHASE2_PLAN.md section 3, step 4) ---------------------------------------
    // Every field is optional: a field left out keeps the value the command's dialog remembers (its settings store),
    // and nothing the AI passes is ever saved as a dialog default (decision 29/11, question 5).

    [DataContract]
    public sealed class BridgeApplyNormArgs
    {
        public const string DefaultResultFile = "norm.json";

        /// <summary>The id of the cad_selection(snapshot=true) request whose folder work\bridge\&lt;id&gt; holds the snapshot.</summary>
        [DataMember(Name = "snapshot", EmitDefaultValue = false)] public string Snapshot;

        /// <summary>The mep_normalize.py result in that folder (a file name only, default norm.json).</summary>
        [DataMember(Name = "result", EmitDefaultValue = false)] public string Result;

        /// <summary>The project map the result was made with (for the log and the reply only).</summary>
        [DataMember(Name = "map_name", EmitDefaultValue = false)] public string MapName;

        [DataMember(Name = "min_confidence", EmitDefaultValue = false)] public string MinConfidence;
        [DataMember(Name = "fix_overrides", EmitDefaultValue = false)] public bool? FixOverrides;
        [DataMember(Name = "erase_duplicates", EmitDefaultValue = false)] public bool? EraseDuplicates;
        [DataMember(Name = "move_to_standard", EmitDefaultValue = false)] public bool? MoveToStandard;

        public string ResultFile
        {
            get { return string.IsNullOrEmpty(Result) ? DefaultResultFile : Result; }
        }
    }

    [DataContract]
    public sealed class BridgeDuctLineArgs
    {
        /// <summary>Size of lines without an HVACNORM tag: 600x300, D250.</summary>
        [DataMember(Name = "default_size", EmitDefaultValue = false)] public string DefaultSize;

        /// <summary>Layer of runs whose system is unknown (a duct layer of the drawing or the template).</summary>
        [DataMember(Name = "default_layer", EmitDefaultValue = false)] public string DefaultLayer;

        [DataMember(Name = "weld_tolerance", EmitDefaultValue = false)] public double? WeldTolerance;
        [DataMember(Name = "erase_lines", EmitDefaultValue = false)] public bool? EraseLines;

        /// <summary>
        /// Phase E: where the duct sizes come from. tags (default, unchanged: the HVACNORM tags, default_size for untagged lines),
        /// fixed (default_size for every line) or calculate (the A2 sizing table opens in CAD for the user, who edits the airflows and
        /// the sizes and Applies there; the AI never decides a size).
        /// </summary>
        [DataMember(Name = "size_mode", EmitDefaultValue = false)] public string SizeMode;

        /// <summary>calculate only: supply, return, emergency or process (else the preset of the lines' HVACNORM system, else the last one).</summary>
        [DataMember(Name = "preset", EmitDefaultValue = false)] public string Preset;

        /// <summary>calculate only: CMH for every terminal with no reading (the table lets the user change it).</summary>
        [DataMember(Name = "fill_cmh", EmitDefaultValue = false)] public double? FillCmh;

        /// <summary>calculate only: the airflow of some terminals, each named by its position (nearest terminal within 500 mm).</summary>
        [DataMember(Name = "terminals", EmitDefaultValue = false)] public BridgeTerminalArgs[] Terminals;

        /// <summary>L7: a straight flexible duct at every diffuser (leaf) end; absent = off.</summary>
        [DataMember(Name = "flex_to_terminals", EmitDefaultValue = false)] public bool? FlexToTerminals;

        /// <summary>Length of that flexible duct, 300-3000 mm (default 1500).</summary>
        [DataMember(Name = "flex_mm", EmitDefaultValue = false)] public double? FlexMm;

        /// <summary>Diameter of the flexible duct when it has no sized one, 50-1250 mm (default 250).</summary>
        [DataMember(Name = "flex_diameter", EmitDefaultValue = false)] public double? FlexDiameter;

        /// <summary>none, size ("500x400") or size_flow ("500x400 / 3600 CMH", calculate only); absent = none, in calculate the remembered choice.</summary>
        [DataMember(Name = "labels", EmitDefaultValue = false)] public string Labels;

        /// <summary>Join the network to an existing duct that ends near its start, on its centre line; absent = true.</summary>
        [DataMember(Name = "continue_existing", EmitDefaultValue = false)] public bool? ContinueExisting;
    }

    /// <summary>One terminal of a sizing proposal: its position (mm) and its airflow (CMH) or load (kW).</summary>
    [DataContract]
    public sealed class BridgeTerminalArgs
    {
        [DataMember(Name = "point", EmitDefaultValue = false)] public double[] Point;
        [DataMember(Name = "cmh", EmitDefaultValue = false)] public double? Cmh;
        [DataMember(Name = "kw", EmitDefaultValue = false)] public double? Kw;
    }

    /// <summary>propose_water_sizes (phase E): the settings of HVACWATERSIZE that the AI may pass; the user decides the sizes in the table.</summary>
    [DataContract]
    public sealed class BridgeWaterSizesArgs
    {
        public const string PlantEndPick = "pick";
        public const string PlantEndPoint = "point";

        /// <summary>CHWS, CHWR, CWS, CWR, HWS or HWR (the dialog's remembered type when left out).</summary>
        [DataMember(Name = "pipe_type", EmitDefaultValue = false)] public string PipeType;

        /// <summary>pick (default: the user picks the plant end in CAD) or point.</summary>
        [DataMember(Name = "plant_end", EmitDefaultValue = false)] public string PlantEnd;

        /// <summary>[x, y] in mm when plant_end is point.</summary>
        [DataMember(Name = "plant_point", EmitDefaultValue = false)] public double[] PlantPoint;

        /// <summary>The load of some terminals in kW, each named by its position (nearest terminal within 500 mm).</summary>
        [DataMember(Name = "terminals", EmitDefaultValue = false)] public BridgeTerminalArgs[] Terminals;

        /// <summary>kW for every terminal with no reading (the table lets the user change it).</summary>
        [DataMember(Name = "fill_kw", EmitDefaultValue = false)] public double? FillKw;

        [DataMember(Name = "delta_t", EmitDefaultValue = false)] public double? DeltaT;
        [DataMember(Name = "cop", EmitDefaultValue = false)] public double? Cop;
        [DataMember(Name = "diversity", EmitDefaultValue = false)] public double? Diversity;
        [DataMember(Name = "min_dn", EmitDefaultValue = false)] public int? MinDn;
    }

    /// <summary>One floor named by the AI (propose_risers): by order, the n-th floor the user picks in CAD.</summary>
    [DataContract]
    public sealed class BridgeRiserFloorArgs
    {
        [DataMember(Name = "name", EmitDefaultValue = false)] public string Name;

        /// <summary>Floor height in mm (the HVACRISER default, 3600, when left out).</summary>
        [DataMember(Name = "height_mm", EmitDefaultValue = false)] public double? HeightMm;

        /// <summary>The demand of the floor itself: CMH for a duct, kW (or LPM with demand_unit) for water, kW for a drain. Left out: read from the drawing or typed in the table.</summary>
        [DataMember(Name = "demand", EmitDefaultValue = false)] public double? Demand;

        /// <summary>kw (default) or lpm; water only.</summary>
        [DataMember(Name = "demand_unit", EmitDefaultValue = false)] public string DemandUnit;
    }

    /// <summary>propose_risers (R4): the settings of HVACMEPRISER that the AI may pass. The sizes are the user's, in the table.</summary>
    [DataContract]
    public sealed class BridgeRisersArgs
    {
        public const string KindDuct = "duct";
        public const string KindWater = "water";
        public const string KindDrain = "drain";

        /// <summary>duct, water or drain.</summary>
        [DataMember(Name = "kind", EmitDefaultValue = false)] public string Kind;

        /// <summary>Supply + return (default true) or one riser; a drain is one pipe.</summary>
        [DataMember(Name = "pair", EmitDefaultValue = false)] public bool? Pair;

        /// <summary>Duct, one riser: supply, return, emergency or process (the dialog's remembered preset when left out).</summary>
        [DataMember(Name = "preset", EmitDefaultValue = false)] public string Preset;

        /// <summary>Water: as propose_water_sizes (pipe_type CHWS / CHWR / CWS / CWR / HWS / HWR, delta_t, cop, diversity, min_dn).</summary>
        [DataMember(Name = "pipe_type", EmitDefaultValue = false)] public string PipeType;
        [DataMember(Name = "delta_t", EmitDefaultValue = false)] public double? DeltaT;
        [DataMember(Name = "cop", EmitDefaultValue = false)] public double? Cop;
        [DataMember(Name = "diversity", EmitDefaultValue = false)] public double? Diversity;
        [DataMember(Name = "min_dn", EmitDefaultValue = false)] public int? MinDn;

        /// <summary>The floors in the order the user picks them, the farthest from the source first.</summary>
        [DataMember(Name = "floors", EmitDefaultValue = false)] public BridgeRiserFloorArgs[] Floors;

        /// <summary>[x, y] of the top-left corner of the schedule (left out: the user picks it).</summary>
        [DataMember(Name = "schedule_point", EmitDefaultValue = false)] public double[] SchedulePoint;

        public BridgeWaterSizesArgs ToWaterArgs()
        {
            return new BridgeWaterSizesArgs { PipeType = PipeType, DeltaT = DeltaT, Cop = Cop, Diversity = Diversity, MinDn = MinDn };
        }
    }

    /// <summary>move_unit (unit-families plan U5): which unit of the selection, and where it goes.</summary>
    [DataContract]
    public sealed class BridgeMoveUnitArgs
    {
        public const string TargetPick = "pick";
        public const string TargetPoint = "point";
        public const string TargetWall = "wall";

        /// <summary>The room id and the unit number in it, when the selection holds more than one unit.</summary>
        [DataMember(Name = "room", EmitDefaultValue = false)] public string Room;
        [DataMember(Name = "unit", EmitDefaultValue = false)] public int? Unit;

        /// <summary>pick (default: the user picks the new insertion point in CAD), point or wall.</summary>
        [DataMember(Name = "target", EmitDefaultValue = false)] public string Target;

        /// <summary>[x, y] in mm when target is point: where the insertion point of the unit goes.</summary>
        [DataMember(Name = "point", EmitDefaultValue = false)] public double[] Point;

        /// <summary>north, south, east or west (a side of the bounding box of the room) when target is wall.</summary>
        [DataMember(Name = "wall", EmitDefaultValue = false)] public string Wall;

        /// <summary>wall: the distance from that side to the nearest edge of the unit with its parts (mm, default 0).</summary>
        [DataMember(Name = "offset_mm", EmitDefaultValue = false)] public double? OffsetMm;

        /// <summary>The block rotation the unit ends with, in degrees (left out: it keeps its rotation).</summary>
        [DataMember(Name = "rotation", EmitDefaultValue = false)] public double? Rotation;

        /// <summary>
        /// Plan P3: the supply diffusers (and the parts past the rigid duct) stay where they are; the straight REC_ duct between is lengthened or cut
        /// (200 mm at least) by the move along it, then the flexible ducts are drawn again and take the rest. Default false: the whole group moves.
        /// </summary>
        [DataMember(Name = "keep_diffusers", EmitDefaultValue = false)] public bool? KeepDiffusers;
    }

    [DataContract]
    public sealed class BridgeGaugeBandArgs
    {
        /// <summary>Largest side or diameter from (mm).</summary>
        [DataMember(Name = "from", EmitDefaultValue = false)] public double? From;

        /// <summary>Up to (mm); left out for the last band.</summary>
        [DataMember(Name = "to", EmitDefaultValue = false)] public double? To;

        /// <summary>Sheet thickness (mm).</summary>
        [DataMember(Name = "thickness", EmitDefaultValue = false)] public double? Thickness;
    }

    [DataContract]
    public sealed class BridgeShaftPipeArgs
    {
        /// <summary>duct, steel, condensate, ppr, hdpe, upvc (or the dialog's Vietnamese label).</summary>
        [DataMember(Name = "kind", EmitDefaultValue = false)] public string Kind;

        [DataMember(Name = "size", EmitDefaultValue = false)] public string Size;
        [DataMember(Name = "height_m", EmitDefaultValue = false)] public double? HeightM;
        [DataMember(Name = "count", EmitDefaultValue = false)] public int? Count;
    }

    [DataContract]
    public sealed class BridgeBoqArgs
    {
        [DataMember(Name = "contingency_factor", EmitDefaultValue = false)] public double? ContingencyFactor;

        /// <summary>The sheet thickness bands (replace the remembered ones when given).</summary>
        [DataMember(Name = "gauge_bands", EmitDefaultValue = false)] public BridgeGaugeBandArgs[] GaugeBands;

        /// <summary>Shaft risers (replace the remembered ones when given; [] = none).</summary>
        [DataMember(Name = "shaft_pipes", EmitDefaultValue = false)] public BridgeShaftPipeArgs[] ShaftPipes;

        /// <summary>The suggested file name in the Save dialog (no folder). The user chooses folder and name.</summary>
        [DataMember(Name = "file_name", EmitDefaultValue = false)] public string FileName;
    }

    // ---- Step 6 proposals: rooms -> loads -> units -> routes (docs/PHASE2_PLAN.md section 3) --------------------

    [DataContract]
    public sealed class BridgeApplyRoomsArgs
    {
        public const string DefaultResultFile = "rooms.json";

        /// <summary>The id of the cad_selection(snapshot=true) request whose folder holds the snapshot.</summary>
        [DataMember(Name = "snapshot", EmitDefaultValue = false)] public string Snapshot;

        /// <summary>The arch_rooms.py result in that folder (a file name only, default rooms.json).</summary>
        [DataMember(Name = "result", EmitDefaultValue = false)] public string Result;

        /// <summary>Height of the room labels (the HVACROOMS dialog's remembered value when left out).</summary>
        [DataMember(Name = "text_height", EmitDefaultValue = false)] public double? TextHeight;

        /// <summary>
        /// true = the review window (phase C2 of docs/SIZING_REVIEW_PLAN.md): the rooms are written as drafts, the window opens
        /// and the request returns review_open at once; the end (committed / cancelled / abandoned) is read with cad_result.
        /// false or left out = the preview with Yes/No in the command. The Python tool propose_rooms sends it only when true.
        /// </summary>
        [DataMember(Name = "review", EmitDefaultValue = false)] public bool? Review;

        public bool ReviewRequested
        {
            get { return Review == true; }
        }

        /// <summary>
        /// true = reopen the committed rooms (HVAC-ROOM) of the pickfirst set in the review window (plan V4 of
        /// docs/REVIEW_REOPEN_PLAN.md): no snapshot or result file, answer review_open. Always opens the window.
        /// </summary>
        [DataMember(Name = "reopen", EmitDefaultValue = false)] public bool? Reopen;

        public bool ReopenRequested
        {
            get { return Reopen == true; }
        }

        /// <summary>
        /// docs/ROOM_ORDER_PLAN.md: rooms whose boxes are closer than this (mm, 100 to 100000) are on one floor when no HVAC-FLOOR frame
        /// says otherwise; the HVACROOMS dialog's remembered value (default 4000) when left out. The review keeps it.
        /// </summary>
        [DataMember(Name = "floor_gap_mm", EmitDefaultValue = false)] public double? FloorGapMm;

        public string ResultFile
        {
            get { return string.IsNullOrEmpty(Result) ? DefaultResultFile : Result; }
        }
    }

    [DataContract]
    public sealed class BridgeApplyLoadsArgs
    {
        public const string DefaultResultFile = "loads.json";

        [DataMember(Name = "snapshot", EmitDefaultValue = false)] public string Snapshot;

        /// <summary>
        /// The heat_load.py result in that folder (a file name only, default loads.json), with "handles": the drawing
        /// handle of each room, in the order of its rooms.
        /// </summary>
        [DataMember(Name = "result", EmitDefaultValue = false)] public string Result;

        public string ResultFile
        {
            get { return string.IsNullOrEmpty(Result) ? DefaultResultFile : Result; }
        }
    }

    /// <summary>The "handles" of a loads.json (see <see cref="BridgeApplyLoadsArgs"/>).</summary>
    [DataContract]
    public sealed class BridgeLoadsHandles
    {
        [DataMember(Name = "handles", EmitDefaultValue = false)] public string[] Handles;
    }

    [DataContract]
    public sealed class BridgeUnitsArgs
    {
        /// <summary>The largest unit one room may use, in kW (the HVACPLACEUNITS "largest index"; 16 kW = index 140).</summary>
        [DataMember(Name = "max_kw", EmitDefaultValue = false)] public double? MaxKw;

        /// <summary>At most this many units per room (1-50).</summary>
        [DataMember(Name = "max_units", EmitDefaultValue = false)] public int? MaxUnits;

        /// <summary>Free space between a unit and the walls (mm, 0-5000).</summary>
        [DataMember(Name = "clearance", EmitDefaultValue = false)] public double? Clearance;

        /// <summary>Plan S6 (docs/UNIT_SPACING_PLAN.md): project wall distance (clearance = its old name, non-ducted only), gaps along / across and rows (0 = automatic).</summary>
        [DataMember(Name = "wall_mm", EmitDefaultValue = false)] public double? WallMm;
        [DataMember(Name = "gap_along_mm", EmitDefaultValue = false)] public double? GapAlongMm;
        [DataMember(Name = "gap_across_mm", EmitDefaultValue = false)] public double? GapAcrossMm;
        [DataMember(Name = "rows", EmitDefaultValue = false)] public int? Rows;

        /// <summary>Plan F2 (docs/UNIT_FACING_PLAN.md): project row facing same | face | back (ducted units and cassettes).</summary>
        [DataMember(Name = "row_facing", EmitDefaultValue = false)] public string RowFacing;

        /// <summary>B2 (docs/UNIT_BACKGAP_PLAN.md): project gap at the rear-to-rear pairs of rows (0 = not set, or 300-10000 mm).</summary>
        [DataMember(Name = "gap_back_mm", EmitDefaultValue = false)] public double? GapBackMm;

        /// <summary>A unit may be this many percent smaller than its share of the load (0-50).</summary>
        [DataMember(Name = "tolerance_pct", EmitDefaultValue = false)] public double? TolerancePct;

        /// <summary>U5: the project default unit family (a UnitCatalog name such as FCU-CAS, FCU-DUCT, IU-WALL); the dialog's remembered one when left out.</summary>
        [DataMember(Name = "family", EmitDefaultValue = false)] public string Family;

        /// <summary>U5: per-room family / assembly variant / flexible duct length, by room id (the user still decides in CAD).</summary>
        [DataMember(Name = "rooms", EmitDefaultValue = false)] public BridgeRoomUnitArgs[] Rooms;
    }

    /// <summary>One room's own choice (unit-families plan U5): a family, an assembly variant of a ducted / packaged unit and a flexible duct length.</summary>
    [DataContract]
    public sealed class BridgeRoomUnitArgs
    {
        public const double MinFlexMm = 300;
        public const double MaxFlexMm = 3000;

        /// <summary>The room id (the HVAC-ROOM label, as the earlier steps list it).</summary>
        [DataMember(Name = "room", EmitDefaultValue = false)] public string Room;
        [DataMember(Name = "family", EmitDefaultValue = false)] public string Family;
        [DataMember(Name = "variant", EmitDefaultValue = false)] public string Variant;
        [DataMember(Name = "flex_mm", EmitDefaultValue = false)] public double? FlexMm;

        /// <summary>Plan P1: the model as the unit kW of the room's family (7.1), the number of units and the unit to wall offset (ducted units).</summary>
        [DataMember(Name = "model", EmitDefaultValue = false)] public double? Model;
        [DataMember(Name = "units", EmitDefaultValue = false)] public int? Units;
        [DataMember(Name = "offset_mm", EmitDefaultValue = false)] public double? OffsetMm;

        /// <summary>Plan P3: the distance from the unit to its supply diffusers in mm (ducted units; rigid duct first, then the flexible ducts).</summary>
        [DataMember(Name = "reach_mm", EmitDefaultValue = false)] public double? ReachMm;

        /// <summary>Plan S4 (docs/UNIT_SPACING_PLAN.md): this room's wall distance, gaps along / across (mm) and number of rows (0 = automatic).</summary>
        [DataMember(Name = "wall_mm", EmitDefaultValue = false)] public double? WallMm;
        [DataMember(Name = "gap_along_mm", EmitDefaultValue = false)] public double? GapAlongMm;
        [DataMember(Name = "gap_across_mm", EmitDefaultValue = false)] public double? GapAcrossMm;
        [DataMember(Name = "rows", EmitDefaultValue = false)] public int? Rows;

        /// <summary>Plan F2 (docs/UNIT_FACING_PLAN.md): this room's row facing same | face | back.</summary>
        [DataMember(Name = "row_facing", EmitDefaultValue = false)] public string RowFacing;

        /// <summary>B2 (docs/UNIT_BACKGAP_PLAN.md): this room's gap at the rear-to-rear pairs of rows (0 or 300-10000 mm).</summary>
        [DataMember(Name = "gap_back_mm", EmitDefaultValue = false)] public double? GapBackMm;

        /// <summary>Plan P1, propose_load_units only: the room type (a key of the W/m2 table) and the W/m2 of this room.</summary>
        [DataMember(Name = "type", EmitDefaultValue = false)] public string Type;
        [DataMember(Name = "w_per_m2", EmitDefaultValue = false)] public double? WPerM2;
    }

    /// <summary>
    /// propose_load_units (phase D2): the review of loads and indoor units. Every field is optional and keeps the value the
    /// HVACLOAD / HVACPLACEUNITS dialogs remember when left out; nothing is saved. There is no "review" field in the add-in: this
    /// tool always opens the window (the Python tool refuses review=false and points to propose_loads + propose_units).
    /// </summary>
    [DataContract]
    public sealed class BridgeLoadUnitsArgs
    {
        /// <summary>Safety factor of the loads (0.5-3; the HVACLOAD dialog's remembered value when left out).</summary>
        [DataMember(Name = "safety_factor", EmitDefaultValue = false)] public double? SafetyFactor;

        /// <summary>As the HVACPLACEUNITS fields of <see cref="BridgeUnitsArgs"/>.</summary>
        [DataMember(Name = "max_kw", EmitDefaultValue = false)] public double? MaxKw;
        [DataMember(Name = "max_units", EmitDefaultValue = false)] public int? MaxUnits;
        [DataMember(Name = "clearance", EmitDefaultValue = false)] public double? Clearance;

        /// <summary>Plan S6 (docs/UNIT_SPACING_PLAN.md): project wall distance (clearance = its old name, non-ducted only), gaps along / across and rows (0 = automatic).</summary>
        [DataMember(Name = "wall_mm", EmitDefaultValue = false)] public double? WallMm;
        [DataMember(Name = "gap_along_mm", EmitDefaultValue = false)] public double? GapAlongMm;
        [DataMember(Name = "gap_across_mm", EmitDefaultValue = false)] public double? GapAcrossMm;
        [DataMember(Name = "rows", EmitDefaultValue = false)] public int? Rows;
        [DataMember(Name = "row_facing", EmitDefaultValue = false)] public string RowFacing;
        [DataMember(Name = "gap_back_mm", EmitDefaultValue = false)] public double? GapBackMm;
        [DataMember(Name = "tolerance_pct", EmitDefaultValue = false)] public double? TolerancePct;

        /// <summary>U5: as <see cref="BridgeUnitsArgs.Family"/> and <see cref="BridgeUnitsArgs.Rooms"/>.</summary>
        [DataMember(Name = "family", EmitDefaultValue = false)] public string Family;
        [DataMember(Name = "rooms", EmitDefaultValue = false)] public BridgeRoomUnitArgs[] Rooms;

        public BridgeUnitsArgs ToUnitsArgs()
        {
            return new BridgeUnitsArgs
            {
                MaxKw = MaxKw, MaxUnits = MaxUnits, Clearance = Clearance, WallMm = WallMm, GapAlongMm = GapAlongMm,
                GapAcrossMm = GapAcrossMm, Rows = Rows, RowFacing = RowFacing, GapBackMm = GapBackMm, TolerancePct = TolerancePct, Family = Family, Rooms = Rooms
            };
        }
    }

    [DataContract]
    public sealed class BridgeRoutesArgs
    {
        public const string TargetPick = "pick";
        public const string TargetShaft = "shaft";
        public const string TargetPoint = "point";

        /// <summary>refrig, drain, power (the HVACROUTEDRAFT dialog's ticked drafts when left out).</summary>
        [DataMember(Name = "kinds", EmitDefaultValue = false)] public string[] Kinds;

        /// <summary>pick (the user picks it in CAD, default), shaft (the nearest HVACROOMS shaft) or point.</summary>
        [DataMember(Name = "target", EmitDefaultValue = false)] public string Target;

        /// <summary>[x, y] in mm when target is point.</summary>
        [DataMember(Name = "point", EmitDefaultValue = false)] public double[] Point;

        /// <summary>A separate target for the drain draft (pick / shaft / point; default: the target).</summary>
        [DataMember(Name = "drain_target", EmitDefaultValue = false)] public string DrainTarget;
        [DataMember(Name = "drain_point", EmitDefaultValue = false)] public double[] DrainPoint;

        /// <summary>A separate target for the power wire draft (default: the target).</summary>
        [DataMember(Name = "power_target", EmitDefaultValue = false)] public string PowerTarget;
        [DataMember(Name = "power_point", EmitDefaultValue = false)] public double[] PowerPoint;

        /// <summary>corridor, best, trunk, mst or line (the user picks or draws the trunk in CAD: every target is pick).</summary>
        [DataMember(Name = "mode", EmitDefaultValue = false)] public string Mode;

        /// <summary>port (end at the unit's connection port) or insertion (at the block insertion point).</summary>
        [DataMember(Name = "port_mode", EmitDefaultValue = false)] public string PortMode;

        /// <summary>The shortest stub the target gets (mm).</summary>
        [DataMember(Name = "min_stub", EmitDefaultValue = false)] public double? MinStub;

        /// <summary>Power wire: facing units this close along the trunk (mm, 0..1000) meet at one cross; left out = the remembered value (default 300).</summary>
        [DataMember(Name = "cross_tolerance_mm", EmitDefaultValue = false)] public double? CrossToleranceMm;

        public const string PickPortsNone = "none";
        public const string PickPortsMissing = "missing";
        public const string PickPortsAll = "all";

        /// <summary>
        /// none (default), missing (the user picks the ports of each selected model without a port rule) or all (of every
        /// selected model), on one highlighted unit of the model; only with port_mode port.
        /// </summary>
        [DataMember(Name = "pick_ports", EmitDefaultValue = false)] public string PickPorts;
    }

    /// <summary>
    /// Checks of proposal args that need the add-in's own cores (duct sizes, takeoff options). The add-in passes them to
    /// <see cref="BridgeTools.CreateTable(bool, BridgeArgChecks)"/>, so bad args are refused before the request is queued.
    /// Each returns null when the args are acceptable, otherwise the bad_args message.
    /// </summary>
    public sealed class BridgeArgChecks
    {
        public Func<BridgeDuctLineArgs, string> DuctLine { get; set; }
        public Func<BridgeBoqArgs, string> Boq { get; set; }
        public Func<BridgeUnitsArgs, string> Units { get; set; }
        public Func<BridgeRoutesArgs, string> Routes { get; set; }
    }

    /// <summary>The shape checks of the proposal args (no CAD, no add-in core).</summary>
    public static class BridgeProposalArgs
    {
        public const int MaxFileNameLength = 120;
        public const string WorkbookExtension = ".xml";

        public static string CheckApplyNorm(BridgeApplyNormArgs args)
        {
            if (!BridgePaths.IsFolderId(args.Snapshot))
                return "apply_norm needs snapshot: the id of a cad_selection(snapshot=true) request.";
            if (args.Result != null && !IsPlainFileName(args.Result, ".json"))
                return "result must be the file name of a .json file in the snapshot folder (no folder).";
            if (args.MinConfidence != null && args.MinConfidence != "high" && args.MinConfidence != "medium" && args.MinConfidence != "low")
                return "min_confidence must be high, medium or low.";
            if (args.MapName != null && args.MapName.Length > 60)
                return "map_name is too long.";
            return null;
        }

        public static string CheckDuctLine(BridgeDuctLineArgs args)
        {
            if (args.DefaultSize != null && (args.DefaultSize.Trim().Length == 0 || args.DefaultSize.Length > 40))
                return "default_size must look like 600x300 or D250.";
            if (args.DefaultLayer != null && (args.DefaultLayer.Trim().Length == 0 || args.DefaultLayer.Length > 255))
                return "default_layer must be the name of a duct layer.";
            if (args.WeldTolerance.HasValue && !(args.WeldTolerance.Value >= 1 && args.WeldTolerance.Value <= 1000))
                return "weld_tolerance must be between 1 and 1000 mm.";
            if (args.SizeMode != null && Array.IndexOf(DuctSizeModes, args.SizeMode) < 0)
                return "size_mode must be tags, fixed or calculate.";
            if (args.Preset != null && Array.IndexOf(DuctPresets, args.Preset) < 0)
                return "preset must be supply, return, emergency or process.";
            bool calculate = args.SizeMode == "calculate";
            if (!calculate && (args.Preset != null || args.FillCmh.HasValue || args.Terminals != null))
                return "preset, fill_cmh and terminals are only for size_mode = calculate.";
            if (args.FillCmh.HasValue && !(Finite(args.FillCmh.Value) && args.FillCmh.Value >= 0 && args.FillCmh.Value <= 1e7))
                return "fill_cmh must be between 0 and 10000000 CMH.";
            if (args.FlexMm.HasValue && !(Finite(args.FlexMm.Value) && args.FlexMm.Value >= 300 && args.FlexMm.Value <= 3000))
                return "flex_mm must be between 300 and 3000 mm.";
            if (args.FlexDiameter.HasValue && !(Finite(args.FlexDiameter.Value) && args.FlexDiameter.Value >= 50
                && args.FlexDiameter.Value <= 1250))
                return "flex_diameter must be between 50 and 1250 mm.";
            if (args.Labels != null && Array.IndexOf(DuctLabels, args.Labels) < 0)
                return "labels must be none, size or size_flow.";
            if (args.Labels == "size_flow" && !calculate)
                return "labels = size_flow is only for size_mode = calculate (the other modes have no airflow).";
            return CheckTerminals(args.Terminals, "cmh");
        }

        public static readonly string[] DuctSizeModes = { "tags", "fixed", "calculate" };
        public static readonly string[] DuctLabels = { "none", "size", "size_flow" };
        public static readonly string[] DuctPresets = { "supply", "return", "emergency", "process" };
        public static readonly string[] WaterPipeTypes = { "CHWS", "CHWR", "CWS", "CWR", "HWS", "HWR" };

        /// <summary>The terminals of a sizing proposal: a point [x, y] and the one value the tool takes (cmh or kw), not negative.</summary>
        private static string CheckTerminals(BridgeTerminalArgs[] terminals, string value)
        {
            if (terminals == null)
                return null;
            if (terminals.Length > 500)
                return "terminals holds at most 500 entries.";
            for (int i = 0; i < terminals.Length; i++)
            {
                BridgeTerminalArgs terminal = terminals[i];
                string at = "terminals[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                if (terminal == null || terminal.Point == null || terminal.Point.Length != 2 || !Finite(terminal.Point[0]) || !Finite(terminal.Point[1]))
                    return at + " needs point = [x, y] (two finite numbers, mm).";
                double? number = value == "cmh" ? terminal.Cmh : terminal.Kw;
                if (!number.HasValue || !Finite(number.Value) || number.Value < 0 || number.Value > 1e7)
                    return at + " needs " + value + " (a number, not negative).";
                if (value == "cmh" ? terminal.Kw.HasValue : terminal.Cmh.HasValue)
                    return at + " takes " + value + " only.";
            }

            return null;
        }

        public static string CheckWaterSizes(BridgeWaterSizesArgs args)
        {
            if (args.PipeType != null && Array.IndexOf(WaterPipeTypes, args.PipeType.Trim().ToUpperInvariant()) < 0)
                return "pipe_type must be one of " + string.Join(", ", WaterPipeTypes) + ".";
            if (args.PlantEnd != null && args.PlantEnd != BridgeWaterSizesArgs.PlantEndPick && args.PlantEnd != BridgeWaterSizesArgs.PlantEndPoint)
                return "plant_end must be pick or point.";
            if (args.PlantEnd == BridgeWaterSizesArgs.PlantEndPoint)
            {
                if (args.PlantPoint == null || args.PlantPoint.Length != 2 || !Finite(args.PlantPoint[0]) || !Finite(args.PlantPoint[1]))
                    return "plant_end = point needs plant_point = [x, y] (two finite numbers, mm).";
            }
            else if (args.PlantPoint != null)
                return "plant_point is only for plant_end = point.";
            if (args.FillKw.HasValue && !(Finite(args.FillKw.Value) && args.FillKw.Value >= 0 && args.FillKw.Value <= 1e6))
                return "fill_kw must be between 0 and 1000000 kW.";
            if (args.DeltaT.HasValue && !(Finite(args.DeltaT.Value) && args.DeltaT.Value >= 1 && args.DeltaT.Value <= 20))
                return "delta_t must be between 1 and 20 K.";
            if (args.Cop.HasValue && !(Finite(args.Cop.Value) && args.Cop.Value >= 1 && args.Cop.Value <= 15))
                return "cop must be between 1 and 15.";
            if (args.Diversity.HasValue && !(Finite(args.Diversity.Value) && args.Diversity.Value > 0 && args.Diversity.Value <= 1))
                return "diversity must be above 0 and at most 1.";
            if (args.MinDn.HasValue && (args.MinDn.Value < 15 || args.MinDn.Value > 600))
                return "min_dn must be a pipe size between DN15 and DN600.";
            return CheckTerminals(args.Terminals, "kw");
        }

        public static string CheckBoq(BridgeBoqArgs args)
        {
            if (args.ContingencyFactor.HasValue)
            {
                double factor = args.ContingencyFactor.Value;
                if (double.IsNaN(factor) || double.IsInfinity(factor) || factor <= 0 || factor > 100)
                    return "contingency_factor must be more than 0 and at most 100.";
            }

            if (args.GaugeBands != null)
            {
                for (int i = 0; i < args.GaugeBands.Length; i++)
                {
                    BridgeGaugeBandArgs band = args.GaugeBands[i];
                    string at = "gauge_bands[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                    if (band == null || !band.From.HasValue || !band.Thickness.HasValue)
                        return at + " needs from and thickness (mm).";
                    if (!Finite(band.From.Value) || !Finite(band.Thickness.Value) || (band.To.HasValue && !Finite(band.To.Value)))
                        return at + " must hold finite numbers.";
                }
            }

            if (args.ShaftPipes != null)
            {
                for (int i = 0; i < args.ShaftPipes.Length; i++)
                {
                    BridgeShaftPipeArgs shaft = args.ShaftPipes[i];
                    string at = "shaft_pipes[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                    if (shaft == null || string.IsNullOrWhiteSpace(shaft.Kind) || string.IsNullOrWhiteSpace(shaft.Size) || !shaft.HeightM.HasValue)
                        return at + " needs kind, size and height_m.";
                    if (!Finite(shaft.HeightM.Value) || shaft.HeightM.Value <= 0)
                        return at + ": height_m must be more than 0.";
                    if (shaft.Count.HasValue && shaft.Count.Value < 1)
                        return at + ": count must be 1 or more.";
                }
            }

            if (args.FileName != null && WorkbookFileName(args.FileName) == null)
                return "file_name must be a plain file name (no folder, no \\ / : * ? \" < > |), at most " +
                    MaxFileNameLength.ToString(CultureInfo.InvariantCulture) + " characters.";
            return null;
        }

        public static string CheckApplyRooms(BridgeApplyRoomsArgs args)
        {
            if (args.FloorGapMm.HasValue && !(Finite(args.FloorGapMm.Value) && args.FloorGapMm.Value >= 100 && args.FloorGapMm.Value <= 100000))
                return "floor_gap_mm must be between 100 and 100000.";
            if (args.ReopenRequested)
            {
                if (args.Review == false)
                    return "reopen always opens the review window: it cannot be combined with review=false.";
                if (args.TextHeight.HasValue && !(Finite(args.TextHeight.Value) && args.TextHeight.Value >= 1 && args.TextHeight.Value <= 100000))
                    return "text_height must be between 1 and 100000.";
                return null;
            }

            if (!BridgePaths.IsFolderId(args.Snapshot))
                return "apply_rooms needs snapshot: the id of a cad_selection(snapshot=true) request.";
            if (args.Result != null && !IsPlainFileName(args.Result, ".json"))
                return "result must be the file name of a .json file in the snapshot folder (no folder).";
            if (args.TextHeight.HasValue && !(Finite(args.TextHeight.Value) && args.TextHeight.Value >= 1 && args.TextHeight.Value <= 100000))
                return "text_height must be between 1 and 100000.";
            return null;
        }

        public static string CheckApplyLoads(BridgeApplyLoadsArgs args)
        {
            if (!BridgePaths.IsFolderId(args.Snapshot))
                return "apply_loads needs snapshot: the id of a cad_selection(snapshot=true) request.";
            if (args.Result != null && !IsPlainFileName(args.Result, ".json"))
                return "result must be the file name of a .json file in the snapshot folder (no folder).";
            return null;
        }

        public static string CheckUnits(BridgeUnitsArgs args)
        {
            if (args.MaxKw.HasValue && !(Finite(args.MaxKw.Value) && args.MaxKw.Value > 0 && args.MaxKw.Value <= 100))
                return "max_kw must be more than 0 and at most 100 kW.";
            if (args.MaxUnits.HasValue && (args.MaxUnits.Value < 1 || args.MaxUnits.Value > 50))
                return "max_units must be 1 to 50.";
            if (args.Clearance.HasValue && !(Finite(args.Clearance.Value) && args.Clearance.Value >= 0 && args.Clearance.Value <= 5000))
                return "clearance must be between 0 and 5000 mm.";
            if (args.WallMm.HasValue && !(Finite(args.WallMm.Value) && args.WallMm.Value >= 0 && args.WallMm.Value <= MaxRoomWallMm))
                return "wall_mm must be between 0 and 5000 mm.";
            if (args.Clearance.HasValue && args.WallMm.HasValue && args.Clearance.Value != args.WallMm.Value)
                return "clearance is the old name of wall_mm: give one of them, or the same value.";
            if (args.GapAlongMm.HasValue && !ValidRoomGap(args.GapAlongMm.Value))
                return "gap_along_mm must be 0 or between 300 and 10000 mm.";
            if (args.GapAcrossMm.HasValue && !ValidRoomGap(args.GapAcrossMm.Value))
                return "gap_across_mm must be 0 or between 300 and 10000 mm.";
            if (args.Rows.HasValue && (args.Rows.Value < 0 || args.Rows.Value > MaxRoomRows))
                return "rows must be 0 (automatic) to 10.";
            if (args.RowFacing != null && !ValidRowFacing(args.RowFacing))
                return "row_facing must be one of " + string.Join(", ", RowFacings) + ".";
            if (args.GapBackMm.HasValue && !ValidRoomGap(args.GapBackMm.Value))
                return "gap_back_mm must be 0 or between 300 and 10000 mm.";
            if (args.TolerancePct.HasValue && !(Finite(args.TolerancePct.Value) && args.TolerancePct.Value >= 0 && args.TolerancePct.Value <= 50))
                return "tolerance_pct must be between 0 and 50.";
            if (args.Family != null && args.Family.Trim().Length == 0)
                return "family must be a unit family name such as FCU-CAS or FCU-DUCT.";
            return CheckRoomUnits(args.Rooms);
        }

        public const double MaxRoomWPerM2 = 2000;
        public const double MaxRoomOffsetMm = 5000;
        public const double MaxRoomWallMm = 5000;
        public const double MinRoomGapMm = 300;
        public const double MaxRoomGapMm = 10000;
        public const int MaxRoomRows = 10;
        public const double MinRoomReachMm = 300;
        public const double MaxRoomReachMm = 30000;

        /// <summary>Plan F2 (docs/UNIT_FACING_PLAN.md): the row facings (ducted units and cassettes).</summary>
        public static readonly string[] RowFacings = { "same", "face", "back" };

        /// <summary>True for same / face / back (any case, trimmed).</summary>
        public static bool ValidRowFacing(string facing)
        {
            return facing != null && Array.IndexOf(RowFacings, facing.Trim().ToLowerInvariant()) >= 0;
        }

        // a gap of 0 (automatic) or 300 to 10000; a value in (0, 300) is accepted by the review ops with a warning, but a room item must be clean
        private static bool ValidRoomGap(double gap)
        {
            return Finite(gap) && (gap == 0 || (gap >= MinRoomGapMm && gap <= MaxRoomGapMm));
        }

        /// <summary>The per-room choices of U5: a room id each, at most one entry per room, a flexible duct length of 300 to 3000 mm. The family names are checked by the add-in (UnitCatalog).</summary>
        public static string CheckRoomUnits(BridgeRoomUnitArgs[] rooms, bool loads = false)
        {
            if (rooms == null)
                return null;
            if (rooms.Length > 500)
                return "rooms holds at most 500 entries.";
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rooms.Length; i++)
            {
                BridgeRoomUnitArgs item = rooms[i];
                string at = "rooms[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                if (item == null || string.IsNullOrWhiteSpace(item.Room) || item.Room.Length > 80)
                    return at + " needs room: the room id.";
                if (!seen.Add(item.Room.Trim()))
                    return at + ": the room " + item.Room.Trim() + " is named twice.";
                if (!loads && (item.Type != null || item.WPerM2.HasValue))
                    return at + ": type and w_per_m2 are not taken by propose_units: the rooms already carry their load (HVACAI_LOAD). Set them " +
                        "with propose_loads (rooms) first, or use propose_load_units.";
                if (item.Family == null && item.Variant == null && !item.FlexMm.HasValue && !item.Model.HasValue && !item.Units.HasValue
                    && !item.OffsetMm.HasValue && !item.ReachMm.HasValue && !item.WallMm.HasValue && !item.GapAlongMm.HasValue
                    && !item.GapAcrossMm.HasValue && !item.Rows.HasValue && item.RowFacing == null && !item.GapBackMm.HasValue && item.Type == null && !item.WPerM2.HasValue)
                    return at + (loads ? " needs type, w_per_m2, family, model, units, variant, flex_mm, offset_mm, reach_mm, wall_mm, gap_along_mm, gap_across_mm, rows, row_facing or gap_back_mm."
                        : " needs family, model, units, variant, flex_mm, offset_mm, reach_mm, wall_mm, gap_along_mm, gap_across_mm, rows, row_facing or gap_back_mm.");
                if (item.Model.HasValue && !(Finite(item.Model.Value) && item.Model.Value > 0 && item.Model.Value <= 100))
                    return at + ": model must be the unit capacity in kW (more than 0, at most 100).";
                if (item.Units.HasValue && (item.Units.Value < 1 || item.Units.Value > 50))
                    return at + ": units must be 1 to 50.";
                if (item.OffsetMm.HasValue && !(Finite(item.OffsetMm.Value) && item.OffsetMm.Value >= 0 && item.OffsetMm.Value <= MaxRoomOffsetMm))
                    return at + ": offset_mm must be between 0 and 5000 mm.";
                if (item.WallMm.HasValue && !(Finite(item.WallMm.Value) && item.WallMm.Value >= 0 && item.WallMm.Value <= MaxRoomWallMm))
                    return at + ": wall_mm must be between 0 and 5000 mm.";
                if (item.GapAlongMm.HasValue && !ValidRoomGap(item.GapAlongMm.Value))
                    return at + ": gap_along_mm must be 0 or between 300 and 10000 mm.";
                if (item.GapAcrossMm.HasValue && !ValidRoomGap(item.GapAcrossMm.Value))
                    return at + ": gap_across_mm must be 0 or between 300 and 10000 mm.";
                if (item.Rows.HasValue && (item.Rows.Value < 0 || item.Rows.Value > MaxRoomRows))
                    return at + ": rows must be 0 (automatic) to 10.";
                if (item.RowFacing != null && !ValidRowFacing(item.RowFacing))
                    return at + ": row_facing must be one of " + string.Join(", ", RowFacings) + ".";
                if (item.GapBackMm.HasValue && !ValidRoomGap(item.GapBackMm.Value))
                    return at + ": gap_back_mm must be 0 or between 300 and 10000 mm.";
                if (item.ReachMm.HasValue && !(Finite(item.ReachMm.Value) && item.ReachMm.Value >= MinRoomReachMm && item.ReachMm.Value <= MaxRoomReachMm))
                    return at + ": reach_mm must be between 300 and 30000 mm.";
                if (item.Type != null && (item.Type.Trim().Length == 0 || item.Type.Length > 40))
                    return at + ": type must be a room type of the W/m2 table.";
                if (item.WPerM2.HasValue && !(Finite(item.WPerM2.Value) && item.WPerM2.Value >= 0 && item.WPerM2.Value <= MaxRoomWPerM2))
                    return at + ": w_per_m2 must be between 0 and 2000.";
                if (item.Family != null && item.Family.Trim().Length == 0)
                    return at + ": family must be a unit family name.";
                if (item.Variant != null && (item.Variant.Trim().Length == 0 || item.Variant.Length > 8))
                    return at + ": variant must be the id of an assembly such as 1, 2 or 1b.";
                if (item.FlexMm.HasValue && !(Finite(item.FlexMm.Value) && item.FlexMm.Value >= BridgeRoomUnitArgs.MinFlexMm
                    && item.FlexMm.Value <= BridgeRoomUnitArgs.MaxFlexMm))
                    return at + ": flex_mm must be between 300 and 3000 mm.";
            }

            return null;
        }

        public static string CheckLoadUnits(BridgeLoadUnitsArgs args)
        {
            if (args.SafetyFactor.HasValue && !(Finite(args.SafetyFactor.Value) && args.SafetyFactor.Value >= 0.5 && args.SafetyFactor.Value <= 3))
                return "safety_factor must be between 0.5 and 3.";
            BridgeUnitsArgs units = args.ToUnitsArgs();
            units.Rooms = null;
            return CheckUnits(units) ?? CheckRoomUnits(args.Rooms, true);
        }

        /// <summary>review_read: the id of the request that opened the review.</summary>
        public static string CheckReviewRead(BridgeReviewReadArgs args)
        {
            return CheckReviewTarget("review_read", args.ReviewId, args.Kind);
        }

        /// <summary>
        /// The review a review_read / review_edit names (plan P4): review_id of an AI-opened review, or review_id omitted / "open" with an
        /// optional kind (rooms | load_units) for a window the user opened by hand in the active drawing.
        /// </summary>
        public static string CheckReviewTarget(string tool, string reviewId, string kind)
        {
            if (!string.IsNullOrEmpty(kind) && kind != "rooms" && kind != "load_units")
                return tool + ": kind must be rooms or load_units.";
            if (!string.IsNullOrEmpty(reviewId) && !BridgeProtocol.IsValidId(reviewId))
                return tool + ": review_id is not valid. Use the id of the propose_rooms / propose_load_units request, or leave it out (kind rooms | load_units) for a review window the user opened by hand.";
            return null;
        }

        /// <summary>True when review_id names no review: omitted or the alias "open" (the window the user opened by hand).</summary>
        public static bool IsOpenAlias(string reviewId)
        {
            return string.IsNullOrEmpty(reviewId) || string.Equals(reviewId, "open", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>review_edit: the review id and 1 to 50 operations of the review windows; commit and cancel are refused (the user's buttons).</summary>
        public static string CheckReviewEdit(BridgeReviewEditArgs args)
        {
            string target = CheckReviewTarget("review_edit", args.ReviewId, args.Kind);
            if (target != null)
                return target;
            if (args.Ops == null || args.Ops.Length == 0 || args.Ops.Length > BridgeReviewEditArgs.MaxOps)
                return "review_edit needs ops: 1 to 50 operations.";
            for (int i = 0; i < args.Ops.Length; i++)
            {
                BridgeReviewOpArgs op = args.Ops[i];
                string at = "ops[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                string name = op == null || op.Op == null ? "" : op.Op.Trim().ToLowerInvariant();
                if (name == "commit" || name == "cancel")
                    return at + ": commit and cancel are the user's buttons in the review window; the AI only edits.";
                if (Array.IndexOf(BridgeReviewOpArgs.RoomOps, name) < 0 && Array.IndexOf(BridgeReviewOpArgs.LoadUnitsOps, name) < 0)
                    return at + ": op must be one of " + string.Join(", ", BridgeReviewOpArgs.RoomOps) + " (rooms) or " +
                        string.Join(", ", BridgeReviewOpArgs.LoadUnitsOps) + " (loads and units).";
                if (name != "set_safety" && string.IsNullOrWhiteSpace(op.Id))
                    return at + ": " + name + " needs id: the room id of the row.";
                foreach (double? number in new[] { op.Value, op.Model, op.X, op.Y })
                {
                    if (number.HasValue && !Finite(number.Value))
                        return at + ": numbers must be finite.";
                }

                if (name == "set_facing" && !string.IsNullOrWhiteSpace(op.Facing) && !ValidRowFacing(op.Facing))
                    return at + ": facing must be one of " + string.Join(", ", RowFacings) + " (empty clears).";
            }

            return null;
        }

        public static readonly string[] RiserKinds = { BridgeRisersArgs.KindDuct, BridgeRisersArgs.KindWater, BridgeRisersArgs.KindDrain };

        public static string CheckRisers(BridgeRisersArgs args)
        {
            if (args.Kind == null || Array.IndexOf(RiserKinds, args.Kind) < 0)
                return "propose_risers needs kind: duct, water or drain.";
            bool water = args.Kind == BridgeRisersArgs.KindWater;
            if (args.Kind == BridgeRisersArgs.KindDrain && args.Pair == true)
                return "a drain riser is one pipe: pair does not apply.";
            if (args.Preset != null)
            {
                if (args.Kind != BridgeRisersArgs.KindDuct)
                    return "preset is only for kind = duct.";
                if (Array.IndexOf(DuctPresets, args.Preset) < 0)
                    return "preset must be supply, return, emergency or process.";
                if (args.Pair != false)
                    return "preset is only for a single duct riser (pair = false); a pair is supply + return.";
            }

            if (!water && (args.PipeType != null || args.DeltaT.HasValue || args.Cop.HasValue || args.Diversity.HasValue || args.MinDn.HasValue))
                return "pipe_type, delta_t, cop, diversity and min_dn are only for kind = water.";
            string error = water ? CheckWaterSizes(args.ToWaterArgs()) : null;
            if (error != null)
                return error;
            if (args.SchedulePoint != null && (args.SchedulePoint.Length != 2 || !Finite(args.SchedulePoint[0]) || !Finite(args.SchedulePoint[1])))
                return "schedule_point must be [x, y] (two finite numbers, mm).";
            if (args.Floors != null)
            {
                if (args.Floors.Length == 0 || args.Floors.Length > 60)
                    return "floors must hold 1 to 60 floors.";
                for (int i = 0; i < args.Floors.Length; i++)
                {
                    BridgeRiserFloorArgs floor = args.Floors[i];
                    string at = "floors[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                    if (floor == null)
                        return at + " must be {name, height_mm, demand}.";
                    if (floor.Name != null && (floor.Name.Trim().Length == 0 || floor.Name.Length > 60))
                        return at + ": name must be 1 to 60 characters.";
                    if (floor.HeightMm.HasValue && !(Finite(floor.HeightMm.Value) && floor.HeightMm.Value >= 1000 && floor.HeightMm.Value <= 20000))
                        return at + ": height_mm must be between 1000 and 20000 mm.";
                    if (floor.Demand.HasValue && !(Finite(floor.Demand.Value) && floor.Demand.Value >= 0 && floor.Demand.Value <= 1e7))
                        return at + ": demand must be a number from 0 to 10000000.";
                    if (floor.DemandUnit != null)
                    {
                        if (!water)
                            return at + ": demand_unit is only for kind = water.";
                        if (floor.DemandUnit != "kw" && floor.DemandUnit != "lpm")
                            return at + ": demand_unit must be kw or lpm.";
                        if (!floor.Demand.HasValue)
                            return at + ": demand_unit needs demand.";
                    }
                }
            }

            return null;
        }

        public static readonly string[] MoveWalls = { "north", "south", "east", "west" };

        public static string CheckMoveUnit(BridgeMoveUnitArgs args)
        {
            if (args.Room != null && (args.Room.Trim().Length == 0 || args.Room.Length > 80))
                return "room must be the room id.";
            if (args.Unit.HasValue && (args.Unit.Value < 1 || args.Unit.Value > 50))
                return "unit must be the unit number in its room (1 to 50).";
            string target = args.Target ?? BridgeMoveUnitArgs.TargetPick;
            if (target != BridgeMoveUnitArgs.TargetPick && target != BridgeMoveUnitArgs.TargetPoint && target != BridgeMoveUnitArgs.TargetWall)
                return "target must be pick, point or wall.";
            if (target == BridgeMoveUnitArgs.TargetPoint)
            {
                if (args.Point == null || args.Point.Length != 2 || !Finite(args.Point[0]) || !Finite(args.Point[1]))
                    return "target = point needs point = [x, y] (two finite numbers, mm).";
            }
            else if (args.Point != null)
                return "point is only for target = point.";
            if (target == BridgeMoveUnitArgs.TargetWall)
            {
                if (args.Wall == null || Array.IndexOf(MoveWalls, args.Wall) < 0)
                    return "target = wall needs wall = north, south, east or west.";
            }
            else if (args.Wall != null || args.OffsetMm.HasValue)
                return "wall and offset_mm are only for target = wall.";
            if (args.OffsetMm.HasValue && !(Finite(args.OffsetMm.Value) && args.OffsetMm.Value >= 0 && args.OffsetMm.Value <= 20000))
                return "offset_mm must be between 0 and 20000 mm.";
            if (args.Rotation.HasValue && !(Finite(args.Rotation.Value) && args.Rotation.Value >= -360 && args.Rotation.Value <= 360))
                return "rotation must be between -360 and 360 degrees.";
            if (args.KeepDiffusers == true && args.Rotation.HasValue)
                return "keep_diffusers moves the unit without turning it: leave rotation out (or move the whole group).";
            return null;
        }

        public const string RouteModeLine = "line";
        public static readonly string[] RouteKinds = { "refrig", "drain", "power" };
        public static readonly string[] RouteModes = { "corridor", "best", "trunk", "mst", RouteModeLine };
        public static readonly string[] PortModes = { "port", "insertion" };
        public static readonly string[] PickPortsValues =
            { BridgeRoutesArgs.PickPortsNone, BridgeRoutesArgs.PickPortsMissing, BridgeRoutesArgs.PickPortsAll };

        public static string CheckRoutes(BridgeRoutesArgs args)
        {
            if (args.Kinds != null)
            {
                if (args.Kinds.Length == 0)
                    return "kinds must name at least one of refrig, drain, power.";
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string kind in args.Kinds)
                {
                    if (kind == null || Array.IndexOf(RouteKinds, kind) < 0)
                        return "kinds may only hold refrig, drain and power.";
                    if (!seen.Add(kind))
                        return "kinds names " + kind + " twice.";
                }
            }

            string error = CheckTarget("target", args.Target, args.Point, "point")
                ?? CheckTarget("drain_target", args.DrainTarget, args.DrainPoint, "drain_point")
                ?? CheckTarget("power_target", args.PowerTarget, args.PowerPoint, "power_point");
            if (error != null)
                return error;
            if (args.Mode != null && Array.IndexOf(RouteModes, args.Mode) < 0)
                return "mode must be corridor, best, trunk, mst or line.";
            if (args.Mode == RouteModeLine && GivesTarget(args))
                return "mode line has no shaft or point target: the user picks or draws the trunk line in CAD (target = pick).";
            if (args.PortMode != null && Array.IndexOf(PortModes, args.PortMode) < 0)
                return "port_mode must be port or insertion.";
            if (args.MinStub.HasValue && !(Finite(args.MinStub.Value) && args.MinStub.Value >= 0 && args.MinStub.Value <= 20000))
                return "min_stub must be between 0 and 20000 mm.";
            if (args.CrossToleranceMm.HasValue && !(Finite(args.CrossToleranceMm.Value) && args.CrossToleranceMm.Value >= 0 && args.CrossToleranceMm.Value <= 1000))
                return "cross_tolerance_mm must be between 0 and 1000 mm.";
            if (args.PickPorts != null && Array.IndexOf(PickPortsValues, args.PickPorts) < 0)
                return "pick_ports must be none, missing or all.";
            return null;
        }

        /// <summary>True when a target is a shaft or a point, so the user has nothing to pick for it.</summary>
        public static bool GivesTarget(BridgeRoutesArgs args)
        {
            foreach (string target in new[] { args.Target, args.DrainTarget, args.PowerTarget })
            {
                if (target != null && target != BridgeRoutesArgs.TargetPick)
                    return true;
            }

            return false;
        }

        private static string CheckTarget(string name, string target, double[] point, string pointName)
        {
            if (target == null)
                return point != null ? pointName + " needs " + name + " = point." : null;
            if (target != BridgeRoutesArgs.TargetPick && target != BridgeRoutesArgs.TargetShaft && target != BridgeRoutesArgs.TargetPoint)
                return name + " must be pick, shaft or point.";
            if (target == BridgeRoutesArgs.TargetPoint)
            {
                if (point == null || point.Length != 2 || !Finite(point[0]) || !Finite(point[1]))
                    return name + " = point needs " + pointName + " = [x, y] (two finite numbers, mm).";
            }
            else if (point != null)
                return pointName + " is only for " + name + " = point.";
            return null;
        }

        /// <summary>
        /// The suggested workbook name: the given name with ".xml" added when it has another or no extension, or
        /// null when it is not a plain file name. Null input gives the default HVAC_Quantity_Takeoff.xml.
        /// </summary>
        public static string WorkbookFileName(string name)
        {
            if (name == null)
                return "HVAC_Quantity_Takeoff.xml";
            string trimmed = name.Trim();
            if (trimmed.Length == 0 || trimmed.Length > MaxFileNameLength || trimmed.StartsWith(".", StringComparison.Ordinal)
                || trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || trimmed.IndexOf('/') >= 0 || trimmed.IndexOf('\\') >= 0)
                return null;
            if (!trimmed.EndsWith(WorkbookExtension, StringComparison.OrdinalIgnoreCase))
                trimmed += WorkbookExtension;
            return trimmed;
        }

        /// <summary>A file name of letters, digits, '.', '_' and '-' (no folder, no "..") with the given extension.</summary>
        public static bool IsPlainFileName(string name, string extension)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 64 || name.Contains("..") || name.StartsWith(".", StringComparison.Ordinal))
                return false;
            foreach (char c in name)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-';
                if (!ok)
                    return false;
            }

            return extension == null || name.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
        }

        private static bool Finite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }

    /// <summary>The fixed tool table of the add-in (docs/PHASE2_PLAN.md, section 3) as far as it is built.</summary>
    public static class BridgeTools
    {
        public const int DefaultTaggedLimit = 2000;
        public const int MaxTaggedLimit = 20000;

        /// <summary>
        /// The read tools (cad_drawing_info, cad_selection, cad_tagged; cad_result is answered by the hub), the MVP
        /// command tools (apply_norm, propose_ductline, export_boq; step 4), plus test_confirm when
        /// <paramref name="includeTestTools"/> (test mode). cad_sessions is a Python-side tool (it reads the session
        /// files), and propose_norm is the Python tool that snapshots the selection, runs mep_normalize.py and then
        /// sends apply_norm, so neither is here. <paramref name="checks"/> adds the add-in's own arg checks.
        /// apply_norm works on its snapshot (taken from the selection), so it does not need the pickfirst set again.
        /// Step 6 adds apply_rooms and apply_loads (snapshot tools, sent by the Python tools propose_rooms and
        /// propose_loads after arch_rooms.py / heat_load.py ran in the MCP server) and propose_units / propose_routes
        /// (on the pickfirst set). Phase D2 adds propose_load_units (the loads and units review, on the pickfirst set).
        /// </summary>
        public static BridgeToolSpec[] CreateTable(bool includeTestTools, BridgeArgChecks checks = null)
        {
            Func<BridgeDuctLineArgs, string> ductLine = checks == null ? null : checks.DuctLine;
            Func<BridgeBoqArgs, string> boq = checks == null ? null : checks.Boq;
            Func<BridgeUnitsArgs, string> units = checks == null ? null : checks.Units;
            Func<BridgeRoutesArgs, string> routes = checks == null ? null : checks.Routes;
            List<BridgeToolSpec> table = new List<BridgeToolSpec>
            {
                BridgeToolSpec.Create<BridgeNoArgs>(BridgeToolNames.DrawingInfo, BridgeToolKind.Read, false),
                BridgeToolSpec.Create<BridgeSelectionArgs>(BridgeToolNames.Selection, BridgeToolKind.Read, true),
                BridgeToolSpec.Create<BridgeTaggedArgs>(BridgeToolNames.Tagged, BridgeToolKind.Read, false, CheckTagged),
                BridgeToolSpec.CreateImmediate<BridgeResultArgs>(BridgeToolNames.Result, (hub, args) => ResultData(hub, args.Id), CheckResult),
                BridgeToolSpec.Create<BridgeApplyNormArgs>(BridgeToolNames.ApplyNorm, BridgeToolKind.Command, false,
                    BridgeProposalArgs.CheckApplyNorm),
                BridgeToolSpec.Create<BridgeDuctLineArgs>(BridgeToolNames.ProposeDuctLine, BridgeToolKind.Command, true,
                    args => BridgeProposalArgs.CheckDuctLine(args) ?? (ductLine == null ? null : ductLine(args))),
                BridgeToolSpec.Create<BridgeBoqArgs>(BridgeToolNames.ExportBoq, BridgeToolKind.Command, true,
                    args => BridgeProposalArgs.CheckBoq(args) ?? (boq == null ? null : boq(args))),
                BridgeToolSpec.Create<BridgeApplyRoomsArgs>(BridgeToolNames.ApplyRooms, BridgeToolKind.Command, false,
                    BridgeProposalArgs.CheckApplyRooms),
                BridgeToolSpec.Create<BridgeApplyLoadsArgs>(BridgeToolNames.ApplyLoads, BridgeToolKind.Command, false,
                    BridgeProposalArgs.CheckApplyLoads),
                BridgeToolSpec.Create<BridgeUnitsArgs>(BridgeToolNames.ProposeUnits, BridgeToolKind.Command, true,
                    args => BridgeProposalArgs.CheckUnits(args) ?? (units == null ? null : units(args))),
                BridgeToolSpec.Create<BridgeRoutesArgs>(BridgeToolNames.ProposeRoutes, BridgeToolKind.Command, true,
                    args => BridgeProposalArgs.CheckRoutes(args) ?? (routes == null ? null : routes(args))),
                BridgeToolSpec.Create<BridgeLoadUnitsArgs>(BridgeToolNames.ProposeLoadUnits, BridgeToolKind.Command, true,
                    args => BridgeProposalArgs.CheckLoadUnits(args) ?? (units == null ? null : units(args.ToUnitsArgs()))),
                BridgeToolSpec.Create<BridgeWaterSizesArgs>(BridgeToolNames.ProposeWaterSizes, BridgeToolKind.Command, true,
                    BridgeProposalArgs.CheckWaterSizes),
                BridgeToolSpec.Create<BridgeMoveUnitArgs>(BridgeToolNames.MoveUnit, BridgeToolKind.Command, true,
                    BridgeProposalArgs.CheckMoveUnit),
                BridgeToolSpec.Create<BridgeRisersArgs>(BridgeToolNames.ProposeRisers, BridgeToolKind.Command, false,
                    BridgeProposalArgs.CheckRisers),
                BridgeToolSpec.Create<BridgeReviewReadArgs>(BridgeToolNames.ReviewRead, BridgeToolKind.Read, false,
                    BridgeProposalArgs.CheckReviewRead),
                BridgeToolSpec.Create<BridgeReviewEditArgs>(BridgeToolNames.ReviewEdit, BridgeToolKind.Command, false,
                    BridgeProposalArgs.CheckReviewEdit)
            };
            if (includeTestTools)
            {
                table.Add(BridgeToolSpec.Create<BridgeTestReviewArgs>(BridgeToolNames.TestReview, BridgeToolKind.Command, false,
                    args => (args.Action == "commit" || args.Action == "cancel" || args.Action == "erase")
                        ? (args.Kind == null || args.Kind == "rooms" || args.Kind == "load_units" ? null : "test_review kind must be rooms or load_units.")
                        : "test_review needs action: commit, cancel or erase."));
                table.Add(BridgeToolSpec.Create<BridgeNoArgs>(BridgeToolNames.TestConfirm, BridgeToolKind.Command, true));
            }
            return table.ToArray();
        }

        public static string CheckTagged(BridgeTaggedArgs args)
        {
            if (string.IsNullOrEmpty(args.Kind))
                return "cad_tagged needs a kind: " + string.Join(", ", BridgeTaggedKinds.All) + ".";
            if (BridgeTaggedKinds.AppsOf(args.Kind) == null)
                return "Unknown kind \"" + (args.Kind.Length > 40 ? args.Kind.Substring(0, 40) : args.Kind) + "\" (" +
                    string.Join(", ", BridgeTaggedKinds.All) + ").";
            if (args.Region != null)
            {
                if (args.Region.Length != 4)
                    return "region must be [x1, y1, x2, y2].";
                foreach (double value in args.Region)
                {
                    if (double.IsNaN(value) || double.IsInfinity(value))
                        return "region must hold four finite numbers.";
                }
            }

            if (args.Limit.HasValue && (args.Limit.Value < 1 || args.Limit.Value > MaxTaggedLimit))
                return "limit must be 1 to " + MaxTaggedLimit.ToString(CultureInfo.InvariantCulture) + ".";
            return null;
        }

        public static string CheckResult(BridgeResultArgs args)
        {
            return BridgeProtocol.IsValidId(args.Id) ? null : "cad_result needs the id of an earlier request.";
        }

        /// <summary>
        /// cad_result: {"id", "state": queued|running|done|unknown (or, for a request that left a review window open,
        /// review_open|committed|cancelled|abandoned), "position" and "tool" while queued, "tool" while
        /// running, "final": the request's final result or error line when done, "review": the review's data}. "unknown" also covers a request
        /// whose final line was pushed out (only the last 64 are kept) or that this CAD session never received.
        /// </summary>
        public static string ResultData(BridgeHub hub, string id)
        {
            BridgeLookup lookup = hub.Queue.Lookup(id);
            // A request that left a review window open (phase C2) is done, but its state is the review's: review_open while
            // the user works in CAD, then committed / cancelled / abandoned; "final" is still the result it returned
            // (review_open) and "review" the data of the review state.
            string state = lookup.State == BridgeLookup.Done && lookup.ReviewState != null ? lookup.ReviewState : lookup.State;
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject().Prop("id", id).Prop("state", state);
            if (lookup.State == BridgeLookup.Queued)
                json.Prop("position", (long)lookup.Position).Prop("tool", lookup.Tool);
            else if (lookup.State == BridgeLookup.Running)
                json.Prop("tool", lookup.Tool);
            else if (lookup.State == BridgeLookup.Done)
            {
                if (lookup.FinalLine != null)
                    json.PropRaw("final", lookup.FinalLine);
                if (lookup.ReviewState != null)
                    json.PropRaw("review", lookup.ReviewJson ?? "{}");
            }

            return json.EndObject().ToString();
        }
    }

    // ---- Checks before a request runs -----------------------------------------------------------------------

    /// <summary>Why a request is refused before it runs.</summary>
    public sealed class BridgeRefusal
    {
        public BridgeRefusal(string code, string message)
        {
            Code = code;
            Message = message;
        }

        public string Code { get; private set; }
        public string Message { get; private set; }
    }

    /// <summary>
    /// The checks the CAD dispatcher makes on the main thread before it runs or hands over a request, in this order:
    /// no_document, document_changed (expect_drawing is not the active drawing; file names, case-insensitive),
    /// nothing_selected (a tool that needs the pickfirst set while it is empty). They run before anything is queued
    /// to HVACAIRUN, so a refused request never shows a prompt and never makes an undo step.
    /// </summary>
    public static class BridgeChecks
    {
        public static BridgeRefusal BeforeRun(BridgeToolSpec tool, string expectDrawing, string cad, bool hasDocument,
            string drawing, Func<int> selectionCount)
        {
            string cadName = string.IsNullOrEmpty(cad) ? "CAD" : cad;
            if (!hasDocument)
                return new BridgeRefusal(BridgeErrorCodes.NoDocument, "No drawing is open in " + cadName + ".");
            if (!string.IsNullOrEmpty(expectDrawing) && !SameDrawing(expectDrawing, drawing))
                return new BridgeRefusal(BridgeErrorCodes.DocumentChanged, string.Format(CultureInfo.InvariantCulture,
                    "The active drawing in {0} is {1}, not {2}. Ask the user which drawing to work on.",
                    cadName, string.IsNullOrEmpty(drawing) ? "(unnamed)" : drawing, FileNameOf(expectDrawing)));
            if (tool != null && tool.NeedsSelection && (selectionCount == null || selectionCount() <= 0))
                return new BridgeRefusal(BridgeErrorCodes.NothingSelected, string.Format(CultureInfo.InvariantCulture,
                    "Nothing is selected in {0}. Ask the user to select the objects to work on in {0} (window or crossing), " +
                    "then call the tool again.", cadName));
            return null;
        }

        /// <summary>True when both name the same file (only the file names are compared, ignoring case).</summary>
        public static bool SameDrawing(string expected, string actual)
        {
            return string.Equals(FileNameOf(expected), FileNameOf(actual), StringComparison.OrdinalIgnoreCase);
        }

        public static string FileNameOf(string path)
        {
            if (string.IsNullOrEmpty(path))
                return "";
            string trimmed = path.Trim();
            int slash = Math.Max(trimmed.LastIndexOf('\\'), trimmed.LastIndexOf('/'));
            return slash >= 0 ? trimmed.Substring(slash + 1) : trimmed;
        }
    }

    // ---- Running a request to its end -----------------------------------------------------------------------

    public static class BridgeExecution
    {
        /// <summary>
        /// Runs <paramref name="handler"/> for a running request and makes sure the request ends exactly once: a
        /// BridgeException becomes its error code, any other exception error failed, and a handler that returned
        /// without Succeed or Fail ends the request with error failed.
        /// </summary>
        public static void Run(BridgeHub hub, BridgeWork work, Action<BridgeWork> handler)
        {
            try
            {
                handler(work);
            }
            catch (BridgeException ex)
            {
                if (work.State == BridgeWorkState.Running)
                    hub.Fail(work, BridgeErrorCodes.IsKnown(ex.Code) ? ex.Code : BridgeErrorCodes.Failed, ex.Message);
            }
            catch (Exception ex)
            {
                if (work.State == BridgeWorkState.Running)
                    hub.Fail(work, BridgeErrorCodes.Failed, ex.GetType().Name + ": " + ex.Message);
            }

            if (work.State == BridgeWorkState.Running)
                hub.Fail(work, BridgeErrorCodes.Failed, "The tool " + work.Tool.Name + " ended without a result.");
        }
    }

    /// <summary>Collects reply lines in memory (the replay sink).</summary>
    public sealed class BridgeListSink : IBridgeReplySink
    {
        private readonly List<string> lines = new List<string>();

        public bool Send(string line)
        {
            lock (lines)
                lines.Add(line);
            return true;
        }

        public List<string> Lines
        {
            get { lock (lines) return new List<string>(lines); }
        }
    }

    /// <summary>
    /// HVACAIBRIDGE _Replay (docs/PHASE2_PLAN.md, section 6): every line of a requests file goes through the same
    /// hub (hello, ack, validation, log) and each queued request is run to its end before the next line is read,
    /// by the same dispatcher code as the live bridge, here inside one command. Blank lines and lines starting with
    /// '#' are skipped. Returns every reply line in order.
    /// </summary>
    public static class BridgeReplay
    {
        public static List<string> Run(BridgeHub hub, IEnumerable<string> requestLines, Action<BridgeWork> execute)
        {
            BridgeListSink sink = new BridgeListSink();
            foreach (string raw in requestLines ?? Enumerable.Empty<string>())
            {
                if (raw == null)
                    continue;
                string line = raw.Trim().TrimStart('\uFEFF').Trim();
                if (line.Length == 0 || line[0] == '#')
                    continue;
                int bytes = Encoding.UTF8.GetByteCount(line);
                if (bytes > BridgeProtocol.MaxLineBytes)
                    hub.HandleLine(new BridgeLine(BridgeLineKind.Oversized, null, bytes), sink);
                else
                    hub.HandleText(line, sink);

                BridgeWork work;
                while ((work = hub.TakeNext()) != null)
                    BridgeExecution.Run(hub, work, execute);
            }

            return sink.Lines;
        }
    }

    // ---- Read tools: what the CAD side collects, and its JSON -----------------------------------------------

    public sealed class BridgeLayerInfo
    {
        public string Name { get; set; }
        public int Objects { get; set; }
        public bool Locked { get; set; }
        public bool Off { get; set; }
        public bool Frozen { get; set; }
    }

    /// <summary>cad_drawing_info as collected on the main thread.</summary>
    public sealed class BridgeDrawingModel
    {
        public BridgeDrawingModel()
        {
            Layers = new List<BridgeLayerInfo>();
            AppCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        }

        public string Cad { get; set; }
        public string CadVersion { get; set; }
        public string Drawing { get; set; }
        public int InsUnits { get; set; }

        /// <summary>[xmin, ymin, xmax, ymax] of EXTMIN/EXTMAX, or null when the drawing has no valid extents.</summary>
        public double[] Extents { get; set; }

        public int ModelSpaceObjects { get; set; }
        public string CurrentLayer { get; set; }
        public List<BridgeLayerInfo> Layers { get; set; }

        /// <summary>HVACAI_* xdata app -> number of model-space objects that carry it.</summary>
        public SortedDictionary<string, int> AppCounts { get; set; }

        /// <summary>Kinds of review window open in this drawing (rooms, load_units), however they were opened.</summary>
        public List<string> ReviewWindows { get; set; }
    }

    /// <summary>
    /// snapshot.json beside selection.dxf and handles.json: which CAD session and drawing the snapshot was taken from.
    /// apply_norm refuses a snapshot of another drawing or session (document_changed), so handles never hit the wrong
    /// drawing (docs/PHASE2_PLAN.md section 5).
    /// </summary>
    [DataContract]
    public sealed class BridgeSnapshotMeta
    {
        public const string FileName = "snapshot.json";

        [DataMember(Name = "version", Order = 0)] public int Version = 1;
        [DataMember(Name = "drawing", Order = 1)] public string Drawing;
        [DataMember(Name = "pid", Order = 2)] public int Pid;
        [DataMember(Name = "created", Order = 3)] public string Created;
        [DataMember(Name = "objects", Order = 4)] public int Objects;

        /// <summary>The bbox [x1, y1, x2, y2] of the selected objects (apply_rooms replaces earlier rooms inside it).</summary>
        [DataMember(Name = "box", Order = 5, EmitDefaultValue = false)] public double[] Box;

        /// <summary>
        /// Null when the snapshot belongs to this session and drawing, otherwise the document_changed message, which tells
        /// the AI to call <paramref name="again"/> (the Python tool that takes the snapshot) again.
        /// </summary>
        public string Mismatch(int pid, string drawing, string again = "propose_norm")
        {
            if (Pid != pid)
                return string.Format(CultureInfo.InvariantCulture,
                    "The snapshot was taken in another CAD session (pid {0}, this is {1}). Call {2} again.", Pid, pid, again);
            if (!BridgeChecks.SameDrawing(Drawing ?? "", drawing ?? ""))
                return string.Format(CultureInfo.InvariantCulture,
                    "The snapshot was taken from {0}, but the active drawing is {1}. Ask the user which drawing to work on.",
                    string.IsNullOrEmpty(Drawing) ? "(unnamed)" : Drawing, string.IsNullOrEmpty(drawing) ? "(unnamed)" : drawing);
            return null;
        }
    }

    public sealed class BridgeSnapshotInfo
    {
        public string Folder { get; set; }
        public string Dxf { get; set; }
        public string Handles { get; set; }
        public int Objects { get; set; }
    }

    /// <summary>cad_selection as collected on the main thread.</summary>
    public sealed class BridgeSelectionModel
    {
        public BridgeSelectionModel()
        {
            ByType = new SortedDictionary<string, int>(StringComparer.Ordinal);
            ByLayer = new SortedDictionary<string, int>(StringComparer.Ordinal);
        }

        /// <summary>"pickfirst" (SelectImplied) or "implied_cache" (the copy kept from ImpliedSelectionChanged).</summary>
        public string Source { get; set; }

        public int Count { get; set; }
        public SortedDictionary<string, int> ByType { get; set; }
        public SortedDictionary<string, int> ByLayer { get; set; }

        /// <summary>[xmin, ymin, xmax, ymax] of the selected objects' extents, or null.</summary>
        public double[] Box { get; set; }

        public BridgeSnapshotInfo Snapshot { get; set; }
    }

    /// <summary>One extended-data value: the group code and a string, double, integer or double[] (points).</summary>
    public sealed class BridgeXValue
    {
        public BridgeXValue(int code, object value)
        {
            Code = code;
            Value = value;
        }

        public int Code { get; private set; }
        public object Value { get; private set; }
    }

    /// <summary>One model-space object that carries HVACAI_* xdata (cad_tagged).</summary>
    public sealed class BridgeTaggedItem
    {
        public BridgeTaggedItem()
        {
            Apps = new List<KeyValuePair<string, List<BridgeXValue>>>();
        }

        public string Handle { get; set; }
        public string Type { get; set; }
        public string Layer { get; set; }

        /// <summary>The effective block name of an INSERT, otherwise null.</summary>
        public string Block { get; set; }

        /// <summary>[x, y] of the extents centre, or null.</summary>
        public double[] Center { get; set; }

        /// <summary>Its HVACAI_* apps in drawing order, each with the values after the 1001 app name.</summary>
        public List<KeyValuePair<string, List<BridgeXValue>>> Apps { get; set; }

        public List<BridgeXValue> ValuesOf(string app)
        {
            foreach (KeyValuePair<string, List<BridgeXValue>> pair in Apps)
            {
                if (string.Equals(pair.Key, app, StringComparison.OrdinalIgnoreCase))
                    return pair.Value;
            }

            return null;
        }
    }

    public static class BridgeXData
    {
        public const int AppNameCode = 1001;
        public const string AppPrefix = "HVACAI_";

        /// <summary>Splits a whole xdata list at its 1001 app names; only HVACAI_* apps are kept.</summary>
        public static List<KeyValuePair<string, List<BridgeXValue>>> SplitHvacApps(IEnumerable<BridgeXValue> values)
        {
            List<KeyValuePair<string, List<BridgeXValue>>> apps = new List<KeyValuePair<string, List<BridgeXValue>>>();
            List<BridgeXValue> current = null;
            foreach (BridgeXValue value in values ?? Enumerable.Empty<BridgeXValue>())
            {
                if (value.Code == AppNameCode)
                {
                    string name = value.Value as string;
                    current = null;
                    if (name != null && name.StartsWith(AppPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        current = new List<BridgeXValue>();
                        apps.Add(new KeyValuePair<string, List<BridgeXValue>>(name.ToUpperInvariant(), current));
                    }

                    continue;
                }

                if (current != null)
                    current.Add(value);
            }

            return apps;
        }
    }

    /// <summary>The kinds of cad_tagged and the xdata apps that mark them.</summary>
    public static class BridgeTaggedKinds
    {
        public static readonly string[] All = { "rooms", "loads", "units", "odu", "risers", "drafts", "norm_tags" };

        /// <summary>The apps of a kind (exact, lower-case kind names), or null for an unknown kind.</summary>
        public static string[] AppsOf(string kind)
        {
            switch (kind)
            {
                case "rooms": return new[] { "HVACAI_ROOM" };
                case "loads": return new[] { "HVACAI_LOAD" };
                case "units": return new[] { "HVACAI_PLACED" };
                case "odu": return new[] { "HVACAI_ODU" };
                case "risers": return new[] { "HVACAI_RISER" };
                case "drafts": return new[] { "HVACAI_DRAFT" };
                case "norm_tags": return new[] { "HVACAI_PIPE", "HVACAI_DUCT" };
                default: return null;
            }
        }

        /// <summary>True when the object belongs to the kind (rooms leaves out the room labels, HVACAI_ROOM [id, "label"]).</summary>
        public static bool Matches(string kind, BridgeTaggedItem item)
        {
            string[] apps = AppsOf(kind);
            if (apps == null)
                return false;
            foreach (string app in apps)
            {
                List<BridgeXValue> values = item.ValuesOf(app);
                if (values == null)
                    continue;
                if (kind == "rooms" && string.Equals(BridgeReadJson.TextAt(values, 1), "label", StringComparison.Ordinal))
                    continue;
                return true;
            }

            return false;
        }
    }

    public static class BridgeRegion
    {
        /// <summary>True when there is no region, or (x, y) lies inside [x1, y1, x2, y2] (corners in any order).</summary>
        public static bool Contains(double[] region, double x, double y)
        {
            if (region == null)
                return true;
            double minX = Math.Min(region[0], region[2]);
            double maxX = Math.Max(region[0], region[2]);
            double minY = Math.Min(region[1], region[3]);
            double maxY = Math.Max(region[1], region[3]);
            return x >= minX && x <= maxX && y >= minY && y <= maxY;
        }
    }

    /// <summary>
    /// The JSON of the read tools. Privacy on the add-in side (the second layer, docs/PHASE2_PLAN.md section 5): in
    /// numbers_only no free text is sent (drawing name, block names, room names, floor and riser names, xdata strings);
    /// layer names stay, as in the Phase 1 tools. redact and normal send the text; the Python side masks it for redact.
    /// Coordinates are rounded to 0.001 drawing units.
    /// </summary>
    public static class BridgeReadJson
    {
        public static bool KeepsText(string privacy)
        {
            return privacy != BridgePrivacy.NumbersOnly;
        }

        /// <summary>The INSUNITS name of the usual codes, otherwise "code &lt;n&gt;".</summary>
        public static string UnitsName(int insunits)
        {
            switch (insunits)
            {
                case 0: return "unitless";
                case 1: return "in";
                case 2: return "ft";
                case 4: return "mm";
                case 5: return "cm";
                case 6: return "m";
                case 14: return "dm";
                default: return "code " + insunits.ToString(CultureInfo.InvariantCulture);
            }
        }

        public static string DrawingInfo(BridgeDrawingModel model, string privacy)
        {
            bool text = KeepsText(privacy);
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject()
                .Prop("cad", model.Cad ?? "")
                .Prop("cad_version", model.CadVersion ?? "");
            if (text)
                json.Prop("drawing", model.Drawing ?? "");
            json.Prop("insunits", (long)model.InsUnits).Prop("units", UnitsName(model.InsUnits));
            json.Name("extents");
            WriteBox(json, model.Extents);
            json.Prop("model_space_objects", (long)model.ModelSpaceObjects)
                .Prop("current_layer", model.CurrentLayer ?? "")
                .Prop("layers_total", (long)model.Layers.Count)
                .Name("layers").BeginArray();
            foreach (BridgeLayerInfo layer in model.Layers.OrderBy(l => l.Name ?? "", StringComparer.OrdinalIgnoreCase))
            {
                json.BeginObject().Prop("name", layer.Name ?? "").Prop("objects", (long)layer.Objects);
                if (layer.Locked)
                    json.Prop("locked", true);
                if (layer.Off)
                    json.Prop("off", true);
                if (layer.Frozen)
                    json.Prop("frozen", true);
                json.EndObject();
            }

            json.EndArray().Name("hvacai").Counts(model.AppCounts);
            json.Name("review_windows").BeginArray();
            foreach (string kind in model.ReviewWindows ?? new List<string>())
                json.String(kind);
            json.EndArray();
            return json.EndObject().ToString();
        }

        public static string Selection(BridgeSelectionModel model, string privacy)
        {
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject()
                .Prop("count", (long)model.Count)
                .Prop("source", model.Source ?? "")
                .Name("by_type").Counts(model.ByType)
                .Name("by_layer").Counts(model.ByLayer)
                .Name("bbox");
            WriteBox(json, model.Box);
            if (model.Snapshot != null)
            {
                json.Name("snapshot").BeginObject()
                    .Prop("folder", model.Snapshot.Folder ?? "")
                    .Prop("dxf", model.Snapshot.Dxf ?? "")
                    .Prop("handles", model.Snapshot.Handles ?? "")
                    .Prop("objects", (long)model.Snapshot.Objects)
                    .EndObject();
            }

            return json.EndObject().ToString();
        }

        /// <summary>
        /// cad_tagged: {"kind", "apps", "count" (items written), "total" (matches), "truncated", "items": [{"handle",
        /// "type", "layer", "block"?, "center"?, then one object per known app: "room", "load", "unit", "odu", "riser",
        /// "draft"; other HVACAI_* apps (HVACAI_PIPE / HVACAI_DUCT ...) as raw value lists under "xdata"}]}.
        /// </summary>
        public static string Tagged(string kind, IList<BridgeTaggedItem> items, int total, string privacy)
        {
            bool text = KeepsText(privacy);
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject().Prop("kind", kind).Name("apps").BeginArray();
            foreach (string app in BridgeTaggedKinds.AppsOf(kind) ?? new string[0])
                json.String(app);
            json.EndArray()
                .Prop("count", (long)items.Count)
                .Prop("total", (long)total)
                .Prop("truncated", total > items.Count)
                .Name("items").BeginArray();
            foreach (BridgeTaggedItem item in items)
                WriteItem(json, item, text);
            return json.EndArray().EndObject().ToString();
        }

        internal static void WriteItem(BridgeJsonWriter json, BridgeTaggedItem item, bool text)
        {
            json.BeginObject().Prop("handle", item.Handle ?? "").Prop("type", item.Type ?? "").Prop("layer", item.Layer ?? "");
            if (text && item.Block != null)
                json.Prop("block", item.Block);
            if (item.Center != null && item.Center.Length >= 2)
                json.Name("center").Numbers(Round(item.Center[0]), Round(item.Center[1]));

            List<KeyValuePair<string, List<BridgeXValue>>> raw = new List<KeyValuePair<string, List<BridgeXValue>>>();
            foreach (KeyValuePair<string, List<BridgeXValue>> app in item.Apps)
            {
                List<BridgeXValue> v = app.Value;
                switch (app.Key)
                {
                    case "HVACAI_ROOM":
                        json.Name("room").BeginObject();
                        OptText(json, "id", TextAt(v, 0), true);
                        OptText(json, "kind", TextAt(v, 1), true);
                        OptText(json, "name", TextAt(v, 2), text);
                        OptNumber(json, "area_m2", NumberAt(v, 3));
                        json.EndObject();
                        break;
                    case "HVACAI_LOAD":
                        json.Name("load").BeginObject();
                        OptText(json, "room_type", TextAt(v, 0), true);
                        OptNumber(json, "w_per_m2", NumberAt(v, 1));
                        OptNumber(json, "kw", NumberAt(v, 2));
                        OptNumber(json, "safety", NumberAt(v, 3));
                        json.EndObject();
                        break;
                    case "HVACAI_PLACED":
                        json.Name("unit").BeginObject();
                        OptText(json, "room_id", TextAt(v, 0), true);
                        OptNumber(json, "index", NumberAt(v, 1));
                        OptNumber(json, "kw", NumberAt(v, 2));
                        OptNumber(json, "number", NumberAt(v, 3));
                        OptNumber(json, "of", NumberAt(v, 4));
                        json.EndObject();
                        break;
                    case "HVACAI_ODU":
                        json.Name("odu").BeginObject();
                        OptNumber(json, "hp", NumberAt(v, 0));
                        OptNumber(json, "odu_index", NumberAt(v, 1));
                        OptNumber(json, "indoor_index", NumberAt(v, 2));
                        OptNumber(json, "ratio_pct", NumberAt(v, 3));
                        OptNumber(json, "units", NumberAt(v, 4));
                        // VRV modules only; a local unit has the handle of its indoor unit (a string) as the sixth value
                        if (NumberAt(v, 5).HasValue)
                        {
                            OptNumber(json, "module_hp", NumberAt(v, 5));
                            OptNumber(json, "module", NumberAt(v, 6));
                            OptNumber(json, "modules", NumberAt(v, 7));
                            OptText(json, "system", TextAt(v, 8), true); // a handle, not text
                        }

                        json.EndObject();
                        break;
                    case "HVACAI_RISER":
                        json.Name("riser").BeginObject();
                        OptText(json, "name", TextAt(v, 0), text);
                        OptText(json, "floor", TextAt(v, 1), text);
                        OptNumber(json, "order", NumberAt(v, 2));
                        OptNumber(json, "floor_index", NumberAt(v, 3));
                        OptNumber(json, "cumulative_index", NumberAt(v, 4));
                        OptText(json, "pipe", TextAt(v, 5), true);
                        json.EndObject();
                        break;
                    case "HVACAI_DRAFT":
                        json.Name("draft").BeginObject();
                        OptText(json, "kind", TextAt(v, 0), true);
                        json.EndObject();
                        break;
                    default:
                        raw.Add(app);
                        break;
                }
            }

            if (raw.Count > 0)
            {
                json.Name("xdata").BeginObject();
                foreach (KeyValuePair<string, List<BridgeXValue>> app in raw)
                {
                    json.Name(app.Key).BeginArray();
                    foreach (BridgeXValue value in app.Value)
                        WriteValue(json, value, text);
                    json.EndArray();
                }

                json.EndObject();
            }

            json.EndObject();
        }

        /// <summary>The string at a position of an app's values, or null.</summary>
        public static string TextAt(IList<BridgeXValue> values, int index)
        {
            if (values == null || index < 0 || index >= values.Count)
                return null;
            return values[index].Value as string;
        }

        /// <summary>The number at a position of an app's values (double or any integer), or null.</summary>
        public static double? NumberAt(IList<BridgeXValue> values, int index)
        {
            if (values == null || index < 0 || index >= values.Count)
                return null;
            object value = values[index].Value;
            if (value is double)
                return (double)value;
            if (value is int)
                return (int)value;
            if (value is short)
                return (short)value;
            if (value is long)
                return (long)value;
            return null;
        }

        private static void WriteValue(BridgeJsonWriter json, BridgeXValue value, bool text)
        {
            object v = value.Value;
            if (v is string)
            {
                // Handles (1005) are numbers in hex, not text.
                if (text || value.Code == 1005)
                    json.String((string)v);
                else
                    json.Null();
                return;
            }

            double[] point = v as double[];
            if (point != null)
            {
                json.BeginArray();
                foreach (double c in point)
                    json.Number(Round(c));
                json.EndArray();
                return;
            }

            double? number = NumberAt(new[] { value }, 0);
            if (number.HasValue)
                json.Number(number.Value);
            else
                json.Null();
        }

        private static void OptText(BridgeJsonWriter json, string name, string value, bool keep)
        {
            if (keep && value != null)
                json.Prop(name, value);
        }

        private static void OptNumber(BridgeJsonWriter json, string name, double? value)
        {
            if (value.HasValue)
                json.Prop(name, value.Value);
        }

        private static void WriteBox(BridgeJsonWriter json, double[] box)
        {
            if (box == null || box.Length != 4)
            {
                json.Null();
                return;
            }

            json.BeginObject()
                .Name("min").Numbers(Round(box[0]), Round(box[1]))
                .Name("max").Numbers(Round(box[2]), Round(box[3]))
                .EndObject();
        }

        private static double Round(double value)
        {
            return Math.Round(value, 3, MidpointRounding.AwayFromZero);
        }
    }
}
