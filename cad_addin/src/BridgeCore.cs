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

        private static readonly string[] All = { WaitingCadIdle, WaitingUserPick, WaitingYesNo, WaitingSaveDialog, RunningPython };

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
        Command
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
                return Find(id) != null || (running != null && running.Id == id) || finals.ContainsKey(id);
        }

        /// <summary>Queues the work and returns its 1-based position among the waiting requests.</summary>
        public int Enqueue(BridgeWork work)
        {
            lock (gate)
            {
                if (Find(work.Id) != null || (running != null && running.Id == work.Id) || finals.ContainsKey(work.Id))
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

        public DateTime UtcNow()
        {
            return utcNow();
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

        private void FinishRunning(BridgeWork work, string line, string status, string message, BridgeOutcome outcome)
        {
            if (work == null)
                throw new ArgumentNullException("work");
            lock (finishGate)
            {
                if (work.State != BridgeWorkState.Running)
                    throw new InvalidOperationException("Request " + work.Id + " is not running.");
                Queue.Finish(work, line);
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
            DateTime? receivedUtc, DateTime? startedUtc)
        {
            if (log == null)
                return;
            DateTime now = Queue.UtcNow();
            BridgeLogEntry entry = new BridgeLogEntry
            {
                Session = SessionPid,
                Id = id,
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
        /// <summary>%LOCALAPPDATA%\HvacAiCad\bridge (shared with the Python side).</summary>
        public static string Root
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HvacAiCad", "bridge");
            }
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
}
