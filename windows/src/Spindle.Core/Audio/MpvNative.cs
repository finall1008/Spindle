using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Spindle.Core.Audio;

public enum MpvError
{
    Success = 0,
    EventQueueFull = -1,
    NoMem = -2,
    Uninitialized = -3,
    InvalidParameter = -4,
    OptionNotFound = -5,
    OptionFormat = -6,
    OptionError = -7,
    PropertyNotFound = -8,
    PropertyFormat = -9,
    PropertyUnavailable = -10,
    PropertyError = -11,
    Command = -12,
    LoadingFailed = -13,
    AoInitFailed = -14,
    VoInitFailed = -15,
    NothingToPlay = -16,
    UnknownFormat = -17,
    Unsupported = -18,
    NotImplemented = -19,
    Generic = -20
}

public enum MpvFormat
{
    None = 0,
    String = 1,
    OsdString = 2,
    Flag = 3,
    Int64 = 4,
    Double = 5,
    Node = 6,
    NodeArray = 7,
    NodeMap = 8,
    ByteArray = 9
}

public enum MpvEventId
{
    None = 0,
    Shutdown = 1,
    LogMessage = 2,
    GetPropertyReply = 3,
    SetPropertyReply = 4,
    CommandReply = 5,
    StartFile = 6,
    EndFile = 7,
    FileLoaded = 8,
    Idle = 11,
    Tick = 14,
    ClientMessage = 16,
    VideoReconfig = 17,
    AudioReconfig = 18,
    Seek = 20,
    PlaybackRestart = 21,
    PropertyChange = 22,
    QueueOverflow = 24,
    Hook = 25
}

public enum MpvEndFileReason
{
    Eof = 0,
    Stop = 2,
    Quit = 3,
    Error = 4,
    Redirect = 5
}

/// <summary>
/// Matches <c>struct mpv_event</c> in libmpv ABI v2 (<c>mpv/client.h</c>):
/// offset 0: int event_id, offset 4: int error, offset 8: uint64 reply_userdata, offset 16: void* data (24 bytes on 64-bit).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct MpvEventNative
{
    public MpvEventId EventId;
    public int Error;
    public ulong ReplyUserData;
    public nint Data;
}

/// <summary>
/// Matches <c>struct mpv_event_property</c> in libmpv ABI v2 (<c>mpv/client.h</c>):
/// offset 0: const char* name, offset 8: int format (+4 pad on 64-bit), offset 16: void* data (24 bytes on 64-bit).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct MpvEventProperty
{
    public nint Name;
    public MpvFormat Format;
    public nint Data;
}

/// <summary>
/// Matches <c>struct mpv_event_start_file</c> in libmpv ABI v2 (<c>mpv/client.h</c>):
/// offset 0: int64 playlist_entry_id (8 bytes).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct MpvEventStartFile
{
    public long PlaylistEntryId;
}

/// <summary>
/// Matches <c>struct mpv_event_end_file</c> in libmpv ABI v2 (<c>mpv/client.h</c>):
/// offset 0: int reason, offset 4: int error, offset 8: int64 playlist_entry_id,
/// offset 16: int64 playlist_insert_id, offset 24: int playlist_insert_num_entries (+4 tail pad = 32 bytes on 64-bit).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct MpvEventEndFile
{
    public MpvEndFileReason Reason;
    public int Error;
    public long PlaylistEntryId;
    public long PlaylistInsertId;
    public int PlaylistInsertNumEntries;
}

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
public delegate void MpvWakeupCallback(nint userdata);

/// <summary>
/// Native P/Invoke bindings and DLL search resolver for <c>libmpv-2.dll</c> (libmpv client API v2).
/// </summary>
public static class MpvNative
{
    public const string LibraryName = "libmpv-2";

    private static readonly object LibraryLock = new();
    private static nint _loadedLibraryHandle;

    static MpvNative()
    {
        NativeLibrary.SetDllImportResolver(typeof(MpvNative).Assembly, ResolveLibrary);
    }

    private static nint ResolveLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, LibraryName, StringComparison.OrdinalIgnoreCase))
        {
            return nint.Zero;
        }

        return LoadMpvLibrary(assembly, searchPath);
    }

    internal static nint EnsureLibraryLoaded() => LoadMpvLibrary(typeof(MpvNative).Assembly, null);

    private static nint LoadMpvLibrary(Assembly assembly, DllImportSearchPath? searchPath)
    {
        var cached = Volatile.Read(ref _loadedLibraryHandle);
        if (cached != nint.Zero) return cached;

        lock (LibraryLock)
        {
            if (_loadedLibraryHandle != nint.Zero) return _loadedLibraryHandle;

            var rid = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.Arm64 => "win-arm64",
                Architecture.X86 => "win-x86",
                _ => "win-x64"
            };

            const string dllFileName = "libmpv-2.dll";
            var candidates = new List<string>(16);

            var baseDir = AppContext.BaseDirectory;
            if (!string.IsNullOrEmpty(baseDir))
            {
                candidates.Add(Path.Combine(baseDir, dllFileName));
                candidates.Add(Path.Combine(baseDir, "native", rid, dllFileName));
                candidates.Add(Path.Combine(baseDir, "runtimes", rid, "native", dllFileName));

                // Walk up parent directories (e.g. from bin/Debug/net10.0 to repo root native/win-x64/)
                var dir = new DirectoryInfo(baseDir);
                for (int depth = 0; depth < 6 && dir.Parent is not null; depth++)
                {
                    dir = dir.Parent;
                    candidates.Add(Path.Combine(dir.FullName, "native", rid, dllFileName));
                }
            }

            var cwd = Environment.CurrentDirectory;
            if (!string.IsNullOrEmpty(cwd))
            {
                candidates.Add(Path.Combine(cwd, dllFileName));
                candidates.Add(Path.Combine(cwd, "native", rid, dllFileName));
            }

            foreach (var path in candidates)
            {
                if (File.Exists(path) && NativeLibrary.TryLoad(path, out var handle))
                {
                    Volatile.Write(ref _loadedLibraryHandle, handle);
                    return handle;
                }
            }

            if (NativeLibrary.TryLoad(dllFileName, assembly, searchPath, out var defaultHandle))
            {
                Volatile.Write(ref _loadedLibraryHandle, defaultHandle);
                return defaultHandle;
            }

            if (NativeLibrary.TryLoad("mpv-2.dll", assembly, searchPath, out var altHandle))
            {
                Volatile.Write(ref _loadedLibraryHandle, altHandle);
                return altHandle;
            }

            return nint.Zero;
        }
    }

    /// <summary>
    /// Safely probes <c>avfilter_get_by_name</c> on the loaded <c>libmpv-2.dll</c> handle.
    /// Returns <see langword="false"/> without throwing if the symbol is not exported or the library is unavailable.
    /// </summary>
    public static unsafe bool HasLavfiFilter(string filterName)
    {
        if (string.IsNullOrEmpty(filterName)) return false;
        try
        {
            var mpvHandle = EnsureLibraryLoaded();
            if (mpvHandle == nint.Zero) return false;
            if (!NativeLibrary.TryGetExport(mpvHandle, "avfilter_get_by_name", out var proc) || proc == nint.Zero)
            {
                return false;
            }

            var fn = (delegate* unmanaged[Cdecl]<byte*, nint>)proc;
            var utf8 = Encoding.UTF8.GetBytes(filterName + '\0');
            fixed (byte* ptr = utf8)
            {
                return fn(ptr) != nint.Zero;
            }
        }
        catch
        {
            return false;
        }
    }

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern ulong mpv_client_api_version();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern nint mpv_error_string(int error);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern nint mpv_create();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int mpv_initialize(nint ctx);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void mpv_terminate_destroy(nint ctx);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int mpv_set_option_string(
        nint ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int mpv_set_property_string(
        nint ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int mpv_set_property(
        nint ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        MpvFormat format,
        nint data);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int mpv_set_property(
        nint ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        MpvFormat format,
        ref int data);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int mpv_set_property(
        nint ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        MpvFormat format,
        ref long data);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int mpv_set_property(
        nint ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        MpvFormat format,
        ref double data);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int mpv_get_property(
        nint ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        MpvFormat format,
        nint data);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int mpv_get_property(
        nint ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        MpvFormat format,
        out int data);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int mpv_get_property(
        nint ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        MpvFormat format,
        out long data);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int mpv_get_property(
        nint ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        MpvFormat format,
        out double data);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern nint mpv_get_property_string(
        nint ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void mpv_free(nint data);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int mpv_observe_property(
        nint mpv,
        ulong replyUserData,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        MpvFormat format);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void mpv_set_wakeup_callback(
        nint ctx,
        MpvWakeupCallback? cb,
        nint d);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern nint mpv_wait_event(nint ctx, double timeout);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int mpv_command(nint ctx, nint args);

    public static unsafe int RunCommand(nint ctx, params string[] args)
    {
        var ptrs = new nint[args.Length + 1];
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            }
            ptrs[args.Length] = nint.Zero;

            fixed (nint* pArgs = ptrs)
            {
                return mpv_command(ctx, (nint)pArgs);
            }
        }
        finally
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (ptrs[i] != nint.Zero)
                {
                    Marshal.FreeCoTaskMem(ptrs[i]);
                }
            }
        }
    }

    public static string? GetErrorString(int error)
    {
        var ptr = mpv_error_string(error);
        return ptr != nint.Zero ? Marshal.PtrToStringUTF8(ptr) : null;
    }
}
