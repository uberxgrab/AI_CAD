using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace HvacAiCadAddin.Bridge
{
    // The AI bridge's named pipe (docs/PHASE2_PLAN.md, section 2.1): \\.\pipe\HvacAiCad-<pid>, at most two connections
    // (two VS Code windows), current user only. AutoCAD-free like BridgeCore.cs: background threads read lines, hand
    // them to BridgeHub, and write replies; they never touch a CAD Database. Each connection has its own writer
    // thread, so the CAD main thread never blocks on a client that does not read (a client that lets more than
    // MaxPendingReplies lines pile up is disconnected). A housekeeping timer ends requests that waited longer than
    // their queue_timeout_s with error busy; it must not depend on Application.Idle, which does not fire while CAD
    // runs a command.
    //
    // ACL: PipeOptions.CurrentUserOnly does not exist in .NET Framework 4.8, so the pipe gets an explicit, protected
    // DACL: full control for the current user's SID, everything denied to NETWORK (S-1-5-2). No other entry, so
    // Everyone, Anonymous and other users cannot open it. The name is per process; a second server on the same name
    // fails in Start (all instances in use) instead of sharing it.
    public sealed class BridgePipeServer : IDisposable
    {
        public const int DefaultMaxConnections = 2;
        public const int DefaultHousekeepingMs = 1000;
        public const int DefaultMaxPendingReplies = 256;
        private const int BufferSize = 64 * 1024;

        private readonly BridgeHub hub;
        private readonly int maxConnections;
        private readonly int housekeepingMs;
        private readonly int maxPendingReplies;
        private readonly Action<string> diagnostics;
        private readonly ManualResetEvent stopEvent = new ManualResetEvent(false);
        private readonly object gate = new object();
        private readonly List<Thread> threads = new List<Thread>();
        private readonly HashSet<NamedPipeServerStream> streams = new HashSet<NamedPipeServerStream>();
        private Timer housekeeping;
        private volatile bool stopping;
        private int connectionCount;
        private bool started;

        public BridgePipeServer(string pipeName, BridgeHub hub, int maxConnections = DefaultMaxConnections,
            int housekeepingMs = DefaultHousekeepingMs, int maxPendingReplies = DefaultMaxPendingReplies,
            Action<string> diagnostics = null)
        {
            if (string.IsNullOrEmpty(pipeName) || pipeName.IndexOf('\\') >= 0)
                throw new ArgumentException("A pipe name without \\\\.\\pipe\\ is expected.", "pipeName");
            if (hub == null)
                throw new ArgumentNullException("hub");
            if (maxConnections < 1 || maxConnections > 16)
                throw new ArgumentOutOfRangeException("maxConnections");
            if (housekeepingMs < 10)
                throw new ArgumentOutOfRangeException("housekeepingMs");
            if (maxPendingReplies < 1)
                throw new ArgumentOutOfRangeException("maxPendingReplies");
            PipeName = pipeName;
            this.hub = hub;
            this.maxConnections = maxConnections;
            this.housekeepingMs = housekeepingMs;
            this.maxPendingReplies = maxPendingReplies;
            this.diagnostics = diagnostics;
        }

        public string PipeName { get; private set; }

        public string PipePath
        {
            get { return BridgeProtocol.PipePath(PipeName); }
        }

        public bool IsRunning
        {
            get { return started && !stopping; }
        }

        public int ConnectionCount
        {
            get { return Volatile.Read(ref connectionCount); }
        }

        /// <summary>Full control for the current user, everything denied to NETWORK, nothing inherited.</summary>
        public static PipeSecurity CreateSecurity()
        {
            SecurityIdentifier user;
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                user = identity.User;
            PipeSecurity security = new PipeSecurity();
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                PipeAccessRights.FullControl, AccessControlType.Deny));
            return security;
        }

        /// <summary>
        /// Creates every pipe instance now (so a name already in use throws here, as IOException or
        /// UnauthorizedAccessException) and starts the listener threads and the housekeeping timer.
        /// </summary>
        public void Start()
        {
            lock (gate)
            {
                if (started)
                    throw new InvalidOperationException("The bridge server was already started.");
                List<NamedPipeServerStream> first = new List<NamedPipeServerStream>();
                try
                {
                    for (int i = 0; i < maxConnections; i++)
                        first.Add(CreateInstance());
                }
                catch
                {
                    foreach (NamedPipeServerStream stream in first)
                        stream.Dispose();
                    throw;
                }

                started = true;
                foreach (NamedPipeServerStream stream in first)
                {
                    streams.Add(stream);
                    Thread thread = new Thread(ListenLoop) { IsBackground = true, Name = "HvacAiBridge listener" };
                    threads.Add(thread);
                    thread.Start(stream);
                }

                housekeeping = new Timer(Housekeep, null, housekeepingMs, housekeepingMs);
            }
        }

        /// <summary>Closes every instance and connection and waits for the threads. Safe to call more than once.</summary>
        public void Stop(int joinMs = 3000)
        {
            List<Thread> toJoin;
            lock (gate)
            {
                if (!started || stopping)
                    return;
                stopping = true;
                stopEvent.Set();
                if (housekeeping != null)
                    housekeeping.Dispose();
                foreach (NamedPipeServerStream stream in streams)
                    SafeDispose(stream);
                streams.Clear();
                toJoin = new List<Thread>(threads);
            }

            DateTime deadline = DateTime.UtcNow.AddMilliseconds(joinMs);
            foreach (Thread thread in toJoin)
            {
                int left = (int)Math.Max(0, (deadline - DateTime.UtcNow).TotalMilliseconds);
                if (!thread.Join(left))
                    Diagnose("a bridge thread did not stop in time");
            }
        }

        public void Dispose()
        {
            Stop();
        }

        private NamedPipeServerStream CreateInstance()
        {
            return new NamedPipeServerStream(PipeName, PipeDirection.InOut, maxConnections, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, BufferSize, BufferSize, CreateSecurity());
        }

        private void ListenLoop(object state)
        {
            NamedPipeServerStream stream = (NamedPipeServerStream)state;
            while (!stopping)
            {
                try
                {
                    if (stream == null)
                    {
                        stream = CreateInstance();
                        if (!Track(stream))
                            break;
                    }

                    IAsyncResult pending = stream.BeginWaitForConnection(null, null);
                    if (WaitHandle.WaitAny(new[] { pending.AsyncWaitHandle, stopEvent }) != 0 || stopping)
                        break;
                    stream.EndWaitForConnection(pending);
                    Serve(stream);
                }
                catch (Exception ex)
                {
                    if (stopping)
                        break;
                    Diagnose("listener: " + ex.GetType().Name + ": " + ex.Message);
                    stopEvent.WaitOne(200);
                }
                finally
                {
                    if (stream != null)
                    {
                        Untrack(stream);
                        SafeDispose(stream);
                        stream = null;
                    }
                }
            }

            if (stream != null)
            {
                Untrack(stream);
                SafeDispose(stream);
            }
        }

        private void Serve(NamedPipeServerStream stream)
        {
            Interlocked.Increment(ref connectionCount);
            PipeConnection connection = new PipeConnection(stream, maxPendingReplies, Diagnose);
            try
            {
                BridgeLineReader reader = new BridgeLineReader(stream);
                while (!stopping && !connection.IsClosed)
                {
                    BridgeLine line = reader.ReadLine();
                    if (line == null)
                        break;
                    hub.HandleLine(line, connection);
                }
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
            finally
            {
                connection.Close(stopping ? 0 : 1000);
                Interlocked.Decrement(ref connectionCount);
            }
        }

        private void Housekeep(object state)
        {
            if (stopping)
                return;
            try
            {
                hub.ExpireWaiting();
            }
            catch (Exception ex)
            {
                Diagnose("housekeeping: " + ex.Message);
            }
        }

        private bool Track(NamedPipeServerStream stream)
        {
            lock (gate)
            {
                if (stopping)
                    return false;
                streams.Add(stream);
                return true;
            }
        }

        private void Untrack(NamedPipeServerStream stream)
        {
            lock (gate)
                streams.Remove(stream);
        }

        private void Diagnose(string message)
        {
            Action<string> sink = diagnostics;
            if (sink == null)
                return;
            try
            {
                sink(message);
            }
            catch (Exception)
            {
            }
        }

        private static void SafeDispose(IDisposable value)
        {
            try
            {
                value.Dispose();
            }
            catch (Exception)
            {
            }
        }

        /// <summary>One connected client: replies are queued and written by its own thread.</summary>
        private sealed class PipeConnection : IBridgeReplySink
        {
            private readonly Stream stream;
            private readonly int maxPending;
            private readonly Action<string> diagnose;
            private readonly BlockingCollection<byte[]> outgoing = new BlockingCollection<byte[]>();
            private readonly Thread writer;
            private volatile bool closed;

            public PipeConnection(Stream stream, int maxPending, Action<string> diagnose)
            {
                this.stream = stream;
                this.maxPending = maxPending;
                this.diagnose = diagnose;
                writer = new Thread(WriteLoop) { IsBackground = true, Name = "HvacAiBridge writer" };
                writer.Start();
            }

            public bool IsClosed
            {
                get { return closed; }
            }

            public bool Send(string line)
            {
                if (closed)
                    return false;
                byte[] bytes;
                try
                {
                    bytes = BridgeFrame.Encode(line);
                }
                catch (ArgumentException)
                {
                    return false;
                }

                if (outgoing.Count >= maxPending)
                {
                    diagnose("a client stopped reading; it was disconnected");
                    Abort();
                    return false;
                }

                try
                {
                    outgoing.Add(bytes);
                    return true;
                }
                catch (InvalidOperationException)
                {
                    return false;
                }
            }

            /// <summary>Lets the writer send what is queued (up to drainMs), then ends the connection.</summary>
            public void Close(int drainMs)
            {
                closed = true;
                try
                {
                    outgoing.CompleteAdding();
                }
                catch (ObjectDisposedException)
                {
                }

                if (!writer.Join(drainMs))
                {
                    try
                    {
                        stream.Dispose();
                    }
                    catch (Exception)
                    {
                    }

                    writer.Join(500);
                }
            }

            private void Abort()
            {
                closed = true;
                try
                {
                    outgoing.CompleteAdding();
                }
                catch (ObjectDisposedException)
                {
                }

                try
                {
                    stream.Dispose();
                }
                catch (Exception)
                {
                }
            }

            private void WriteLoop()
            {
                try
                {
                    foreach (byte[] bytes in outgoing.GetConsumingEnumerable())
                    {
                        stream.Write(bytes, 0, bytes.Length);
                        stream.Flush();
                    }
                }
                catch (Exception)
                {
                    closed = true;
                    try
                    {
                        outgoing.CompleteAdding();
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }
            }
        }
    }
}
