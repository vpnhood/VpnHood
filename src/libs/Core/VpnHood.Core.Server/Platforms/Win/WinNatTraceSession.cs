using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Exceptions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.Core.Server.Platforms.Win;

// An ETW real-time session that hears WinNAT make its sessions, an event each, so nothing reads WinNAT's table. It needs
// administrator rights. ETW keeps a session after the process that made it ends, and holds 64 at most, so a session of
// the same name is taken for such a leftover and replaced. Events come on the thread that runs Process, and the session
// is disposed there once Process returns.
[SupportedOSPlatform("windows")]
[SuppressMessage("ReSharper", "IdentifierTypo")]
[SuppressMessage("ReSharper", "InconsistentNaming")]
internal sealed class WinNatTraceSession : IDisposable
{
    private static readonly Guid WinNatProviderId = new("66c07ecd-6667-43fc-93f8-05cf07f446ec"); // Microsoft-Windows-WinNat
    private static readonly Guid LostEventProviderId = new("6a399ae0-4bc6-4de9-870b-3657f8947e7e"); // RT_LostEvent
    private const ushort SessionCreatedEventId = 1001;
    private const byte InformationLevel = 4; // a session's events; its lifetime updates, which come with its packets, are Verbose
    private const ulong SessionKeyword = 0x1;
    private const uint WnodeFlagTracedGuid = 0x00020000; // WNODE_FLAG_TRACED_GUID
    private const uint QueryPerformanceCounterClock = 1;
    private const uint EventTraceRealTimeMode = 0x100; // EVENT_TRACE_REAL_TIME_MODE
    private const uint EventTraceControlQuery = 0; // EVENT_TRACE_CONTROL_QUERY
    private const uint EventTraceControlStop = 1; // EVENT_TRACE_CONTROL_STOP
    private const uint EventControlCodeEnableProvider = 1; // EVENT_CONTROL_CODE_ENABLE_PROVIDER
    private const uint ProcessTraceModeRealTime = 0x100; // PROCESS_TRACE_MODE_REAL_TIME
    private const uint ProcessTraceModeEventRecord = 0x10000000; // PROCESS_TRACE_MODE_EVENT_RECORD
    private const int ErrorAlreadyExists = 183;
    private const int MaxNameLength = 1024;

    // ETW calls it through a pointer, which this field keeps valid
    private static readonly EventRecordCallback Callback = OnEventRecord;

    private readonly string _sessionName;
    private readonly ulong _sessionHandle;
    private readonly IWinNatTraceHandler _handler;
    private readonly CancellationToken _cancellationToken;
    private readonly GCHandle _selfHandle;
    private readonly IntPtr _loggerName;
    private readonly IntPtr _logfile;
    private readonly ulong _traceHandle;
    private readonly CancellationTokenRegistration _cancellationRegistration;
    private Exception? _failure;
    private int _traceClosed;
    private int _disposed;

    private WinNatTraceSession(string sessionName, ulong sessionHandle, IWinNatTraceHandler handler,
        CancellationToken cancellationToken)
    {
        _sessionName = sessionName;
        _sessionHandle = sessionHandle;
        _handler = handler;
        _cancellationToken = cancellationToken;
        _selfHandle = GCHandle.Alloc(this);
        _loggerName = Marshal.StringToHGlobalUni(sessionName);
        _logfile = Marshal.AllocHGlobal(Marshal.SizeOf<EventTraceLogfile>());
        Marshal.StructureToPtr(new EventTraceLogfile {
            LoggerName = _loggerName,
            ProcessTraceMode = ProcessTraceModeRealTime | ProcessTraceModeEventRecord,
            EventRecordCallback = Marshal.GetFunctionPointerForDelegate(Callback),
            Context = GCHandle.ToIntPtr(_selfHandle)
        }, _logfile, fDeleteOld: false);

        _traceHandle = OpenTraceW(_logfile);
        if (!IsValidTraceHandle(_traceHandle)) {
            var errorCode = Marshal.GetLastPInvokeError();
            FreeMemory();
            throw new PInvokeException("Could not open the trace session of WinNAT's events.", errorCode);
        }

        _cancellationRegistration = cancellationToken.Register(StopProcessing);
    }

    /// <summary>Starts a trace session of WinNAT's events of new sessions.</summary>
    /// <param name="sessionName">The trace session's name.</param>
    /// <param name="handler">What the events are told to.</param>
    /// <param name="cancellationToken">The token that ends <see cref="Process"/>.</param>
    /// <exception cref="PInvokeException">The session could not be started, as without administrator rights.</exception>
    public static WinNatTraceSession Start(string sessionName, IWinNatTraceHandler handler,
        CancellationToken cancellationToken)
    {
        var sessionHandle = StartSession(sessionName);
        try {
            var providerId = WinNatProviderId;
            var result = EnableTraceEx2(sessionHandle, ref providerId, EventControlCodeEnableProvider, InformationLevel,
                SessionKeyword, 0, 0, IntPtr.Zero);
            if (result != 0)
                throw new PInvokeException("Could not ask WinNAT for its events of new sessions.", result);

            return new WinNatTraceSession(sessionName, sessionHandle, handler, cancellationToken);
        }
        catch {
            StopSession(sessionName, sessionHandle);
            throw;
        }
    }

    /// <summary>Tells whether a trace session of the name runs on the host.</summary>
    public static bool IsRunning(string sessionName)
    {
        var properties = CreateControlProperties();
        try {
            return ControlTraceW(0, sessionName, properties, EventTraceControlQuery) == 0;
        }
        finally {
            Marshal.FreeHGlobal(properties);
        }
    }

    /// <summary>Tells the events to the handler until the token is canceled.</summary>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    /// <exception cref="InvalidDataException">An event of a new session was not as WinNAT's.</exception>
    /// <exception cref="PInvokeException">The trace session ended by itself.</exception>
    public void Process()
    {
        var result = ProcessTrace([_traceHandle], 1, IntPtr.Zero, IntPtr.Zero);
        if (_failure != null)
            ExceptionDispatchInfo.Throw(_failure);

        _cancellationToken.ThrowIfCancellationRequested();
        throw new PInvokeException("The trace session of WinNAT's events ended.", result);
    }

    private static ulong StartSession(string sessionName)
    {
        var result = StartTrace(sessionName, out var sessionHandle);
        if (result == ErrorAlreadyExists) {
            StopSession(sessionName, sessionHandle: 0);
            result = StartTrace(sessionName, out sessionHandle);
        }

        return result == 0
            ? sessionHandle
            : throw new PInvokeException($"Could not start the trace session {sessionName} of WinNAT's events.", result);
    }

    private static int StartTrace(string sessionName, out ulong sessionHandle)
    {
        var properties = CreateSessionProperties();
        try {
            return StartTraceW(out sessionHandle, sessionName, properties);
        }
        finally {
            Marshal.FreeHGlobal(properties);
        }
    }

    // by its handle, or by its name where the handle is 0
    private static void StopSession(string sessionName, ulong sessionHandle)
    {
        var properties = CreateControlProperties();
        try {
            var result = ControlTraceW(sessionHandle, sessionHandle == 0 ? sessionName : null, properties,
                EventTraceControlStop);
            if (result != 0)
                VhLogger.Instance.LogDebug("Could not stop the trace session {SessionName}. ErrorCode: {ErrorCode}",
                    sessionName, result);
        }
        finally {
            Marshal.FreeHGlobal(properties);
        }
    }

    // ETW writes the session's name after the structure, which a real-time session gives no log file
    private static IntPtr CreateSessionProperties()
    {
        return CreateProperties(hasLogFileName: false);
    }

    // a query or a stop writes both names back
    private static IntPtr CreateControlProperties()
    {
        return CreateProperties(hasLogFileName: true);
    }

    private static IntPtr CreateProperties(bool hasLogFileName)
    {
        var size = Marshal.SizeOf<EventTraceProperties>();
        var bufferSize = size + 2 * MaxNameLength * sizeof(char);
        var buffer = Marshal.AllocHGlobal(bufferSize);
        Marshal.Copy(new byte[bufferSize], 0, buffer, bufferSize);
        Marshal.StructureToPtr(new EventTraceProperties {
            Wnode = new WnodeHeader {
                BufferSize = (uint)bufferSize,
                Flags = WnodeFlagTracedGuid,
                ClientContext = QueryPerformanceCounterClock
            },
            BufferSize = 64, // KB
            MinimumBuffers = 2,
            MaximumBuffers = 32,
            LogFileMode = EventTraceRealTimeMode,
            FlushTimer = 1, // seconds: an event comes within a second
            LoggerNameOffset = (uint)size,
            LogFileNameOffset = hasLogFileName ? (uint)(size + MaxNameLength * sizeof(char)) : 0
        }, buffer, fDeleteOld: false);

        return buffer;
    }

    // the pre-Windows 8 value too, as INVALID_PROCESSTRACE_HANDLE's documentation asks
    private static bool IsValidTraceHandle(ulong traceHandle)
    {
        return traceHandle != ulong.MaxValue && traceHandle != uint.MaxValue;
    }

    // ETW's own thread may not take an exception, which would end the process: the processing ends, and Process throws it
    private static void OnEventRecord(IntPtr eventRecord)
    {
        var record = Marshal.PtrToStructure<EventRecord>(eventRecord);
        if (record.UserContext == IntPtr.Zero)
            return;

        var session = (WinNatTraceSession?)GCHandle.FromIntPtr(record.UserContext).Target;
        session?.OnEvent(record);
    }

    private void OnEvent(EventRecord record)
    {
        if (_failure != null)
            return;

        try {
            if (record.ProviderId == LostEventProviderId) {
                _handler.OnEventsLost();
                return;
            }

            if (record.ProviderId != WinNatProviderId || record.Id != SessionCreatedEventId)
                return;

            var data = new byte[record.UserDataLength];
            if (data.Length > 0)
                Marshal.Copy(record.UserData, data, 0, data.Length);

            // ProcessTrace gives the time as a FILETIME
            var mapping = WinNatEventParser.Parse(data, DateTime.FromFileTimeUtc(record.TimeStamp));
            if (mapping != null)
                _handler.OnSessionCreated(mapping.Value, _cancellationToken);
        }
        catch (Exception ex) {
            _failure = ex;
            StopProcessing();
        }
    }

    // ProcessTrace returns once its current buffer is done
    private void StopProcessing()
    {
        if (Interlocked.Exchange(ref _traceClosed, 1) == 0)
            CloseTrace(_traceHandle);
    }

    private void FreeMemory()
    {
        _selfHandle.Free();
        Marshal.FreeHGlobal(_loggerName);
        Marshal.FreeHGlobal(_logfile);
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int StartTraceW(out ulong sessionHandle, string sessionName, IntPtr properties);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int ControlTraceW(ulong sessionHandle, string? sessionName, IntPtr properties,
        uint controlCode);

    [DllImport("advapi32.dll")]
    private static extern int EnableTraceEx2(ulong sessionHandle, ref Guid providerId, uint controlCode, byte level,
        ulong matchAnyKeyword, ulong matchAllKeyword, uint timeout, IntPtr enableParameters);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern ulong OpenTraceW(IntPtr logfile);

    [DllImport("advapi32.dll")]
    private static extern int ProcessTrace(ulong[] handleArray, uint handleCount, IntPtr startTime, IntPtr endTime);

    [DllImport("advapi32.dll")]
    private static extern int CloseTrace(ulong traceHandle);

    // after Process has returned, on its thread, so no event comes during or after it
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _cancellationRegistration.Dispose();
        StopProcessing();
        StopSession(_sessionName, _sessionHandle);
        FreeMemory();
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void EventRecordCallback(IntPtr eventRecord);

    [StructLayout(LayoutKind.Sequential)]
    private struct WnodeHeader
    {
        public uint BufferSize;
        public uint ProviderId;
        public ulong HistoricalContext;
        public long TimeStamp;
        public Guid Guid;
        public uint ClientContext;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTraceProperties
    {
        public WnodeHeader Wnode;
        public uint BufferSize;
        public uint MinimumBuffers;
        public uint MaximumBuffers;
        public uint MaximumFileSize;
        public uint LogFileMode;
        public uint FlushTimer;
        public uint EnableFlags;
        public int AgeLimit;
        public uint NumberOfBuffers;
        public uint FreeBuffers;
        public uint EventsLost;
        public uint BuffersWritten;
        public uint LogBuffersLost;
        public uint RealTimeBuffersLost;
        public IntPtr LoggerThreadId;
        public uint LogFileNameOffset;
        public uint LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTraceHeader
    {
        public ushort Size;
        public ushort FieldTypeFlags;
        public uint Version;
        public uint ThreadId;
        public uint ProcessId;
        public long TimeStamp;
        public Guid Guid;
        public ulong ProcessorTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTrace
    {
        public EventTraceHeader Header;
        public uint InstanceId;
        public uint ParentInstanceId;
        public Guid ParentGuid;
        public IntPtr MofData;
        public uint MofLength;
        public uint ClientContext;
    }

    // TIME_ZONE_INFORMATION, which nothing here reads
    [StructLayout(LayoutKind.Sequential, Size = 172)]
    private struct TimeZoneInformation
    {
        public int Bias;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TraceLogfileHeader
    {
        public uint BufferSize;
        public uint Version;
        public uint ProviderVersion;
        public uint NumberOfProcessors;
        public long EndTime;
        public uint TimerResolution;
        public uint MaximumFileSize;
        public uint LogFileMode;
        public uint BuffersWritten;
        public Guid LogInstanceGuid;
        public IntPtr LoggerName;
        public IntPtr LogFileName;
        public TimeZoneInformation TimeZone;
        public long BootTime;
        public long PerfFreq;
        public long StartTime;
        public uint ReservedFlags;
        public uint BuffersLost;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTraceLogfile
    {
        public IntPtr LogFileName;
        public IntPtr LoggerName;
        public long CurrentTime;
        public uint BuffersRead;
        public uint ProcessTraceMode;
        public EventTrace CurrentEvent;
        public TraceLogfileHeader LogfileHeader;
        public IntPtr BufferCallback;
        public uint BufferSize;
        public uint Filled;
        public uint EventsLost;
        public IntPtr EventRecordCallback;
        public uint IsKernelTrace;
        public IntPtr Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventRecord
    {
        public ushort Size;
        public ushort HeaderType;
        public ushort Flags;
        public ushort EventProperty;
        public uint ThreadId;
        public uint ProcessId;
        public long TimeStamp;
        public Guid ProviderId;
        public ushort Id;
        public byte Version;
        public byte Channel;
        public byte Level;
        public byte Opcode;
        public ushort Task;
        public ulong Keyword;
        public ulong ProcessorTime;
        public Guid ActivityId;
        public ushort ProcessorIndex;
        public ushort LoggerId;
        public ushort ExtendedDataCount;
        public ushort UserDataLength;
        public IntPtr ExtendedData;
        public IntPtr UserData;
        public IntPtr UserContext;
    }
}
