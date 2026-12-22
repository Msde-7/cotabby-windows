using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cotabby.Core.Correction;

/// <summary>
/// P/Invoke host for <c>cotabby_retype.dll</c> (vendored pure-offline Rust engine from
/// <c>uriva/retype</c> v0.3.4). Loads models asynchronously on a background thread so startup
/// never blocks the UI, and fails safely to <see cref="RetypeDecision.None"/> if native binaries
/// or model assets are absent.
/// </summary>
public sealed class NativeRetypeEngine : IRetypeEngine
{
    private const string LibraryName = "cotabby_retype";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// English shorthand the engine would otherwise rewrite: "tbh" and "sdk" are Hebrew words on
    /// the other keyboard layout, and "otp" is one swap away from "top".
    /// </summary>
    private static readonly string[] Shorthand = ["tbh", "sdk", "otp"];

    private static readonly Lock LibraryLock = new();
    private static IntPtr _libraryHandle;
    private static CreateDelegate? _create;
    private static DestroyDelegate? _destroy;
    private static FreeStringDelegate? _freeString;
    private static EvaluateJsonDelegate? _evaluateJson;
    private static VersionDelegate? _version;
    private static string? _libraryLoadError;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr VersionDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr CreateDelegate(IntPtr modelsDirUtf8, IntPtr ignoreWordsJsonUtf8, out IntPtr errorOut);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void DestroyDelegate(IntPtr engine);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void FreeStringDelegate(IntPtr ptr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr EvaluateJsonDelegate(IntPtr engine, IntPtr requestJsonUtf8);

    private readonly string _modelsDir;
    private readonly IReadOnlyList<string> _ignoreWords;
    private readonly ILogger _logger;
    private readonly ReaderWriterLockSlim _handleLock = new();
    private IntPtr _engineHandle;
    private bool _disposed;
    private Task? _loadTask;

    public NativeRetypeEngine(
        string? modelsDir = null,
        IReadOnlyList<string>? ignoreWords = null,
        ILogger? logger = null)
    {
        _modelsDir = modelsDir ?? DefaultModelsDirectory();
        _ignoreWords = ignoreWords ?? Shorthand;
        _logger = logger ?? NullLogger.Instance;
    }

    public static string DefaultModelsDirectory() =>
        Path.Combine(AppContext.BaseDirectory, "Resources", "RetypeModels");

    public bool IsReady
    {
        get
        {
            _handleLock.EnterReadLock();
            try
            {
                return !_disposed && _engineHandle != IntPtr.Zero;
            }
            finally
            {
                _handleLock.ExitReadLock();
            }
        }
    }

    public string? LoadError { get; private set; }

    /// <summary>Starts loading the native Rust retype models in the background.</summary>
    public Task StartAsync()
    {
        lock (this)
        {
            return _loadTask ??= Task.Run(LoadNative);
        }
    }

    private void LoadNative()
    {
        if (!EnsureLibraryLoaded(out string? libError))
        {
            LoadError = libError;
            _logger.LogWarning("Native Rust retype library unavailable: {Error}", libError);
            return;
        }
        if (!Directory.Exists(_modelsDir))
        {
            LoadError = $"Retype models directory not found: {_modelsDir}";
            _logger.LogWarning("Retype models directory not found at {Path}.", _modelsDir);
            return;
        }

        IntPtr dirPtr = AllocUtf8(_modelsDir);
        IntPtr ignorePtr = _ignoreWords.Count > 0
            ? AllocUtf8(JsonSerializer.Serialize(_ignoreWords, JsonOptions))
            : IntPtr.Zero;
        IntPtr errPtr = IntPtr.Zero;
        try
        {
            IntPtr handle = _create!(dirPtr, ignorePtr, out errPtr);
            if (handle == IntPtr.Zero)
            {
                LoadError = ReadAndFreeUtf8(errPtr) ?? "Unknown native initialization error.";
                errPtr = IntPtr.Zero;
                _logger.LogWarning("Native Rust retype engine failed to initialize: {Error}", LoadError);
                return;
            }

            bool discard = false;
            _handleLock.EnterWriteLock();
            try
            {
                if (_disposed)
                {
                    discard = true;
                }
                else
                {
                    _engineHandle = handle;
                }
            }
            finally
            {
                _handleLock.ExitWriteLock();
            }

            if (discard)
            {
                _destroy!(handle);
                return;
            }

            string version = ReadAndFreeUtf8(_version!()) ?? "unknown";
            _logger.LogInformation("Native Rust retype v{Version} engine loaded.", version);
        }
        finally
        {
            if (errPtr != IntPtr.Zero) _freeString!(errPtr);
            if (ignorePtr != IntPtr.Zero) Marshal.FreeHGlobal(ignorePtr);
            Marshal.FreeHGlobal(dirPtr);
        }
    }

    public RetypeDecision Evaluate(RetypeEvaluationRequest request)
    {
        if (string.IsNullOrEmpty(request.Word)) return RetypeDecision.None;

        _handleLock.EnterReadLock();
        try
        {
            if (_disposed || _engineHandle == IntPtr.Zero) return RetypeDecision.None;

            string json = JsonSerializer.Serialize(new WireRequest
            {
                Mode = request.Mode,
                Word = request.Word,
                PrevWord = request.PrevWord,
                PrevContext = request.PrevContext,
                Layout = request.Layout,
                EnabledLayouts = request.EnabledLayouts,
                AllowTypoCorrection = request.AllowTypoCorrection,
                AllowContextAndSpaceFixes = request.AllowContextAndSpaceFixes,
                AllowLayoutSwitch = request.AllowLayoutSwitch,
                PrevAmbigWords = request.PrevAmbigWords
                    .Select(w => new WireAmbigWord(w.Text, w.Layout))
                    .ToList(),
            }, JsonOptions);

            IntPtr reqPtr = AllocUtf8(json);
            IntPtr resPtr = IntPtr.Zero;
            try
            {
                resPtr = _evaluateJson!(_engineHandle, reqPtr);
                string? resJson = ReadAndFreeUtf8(resPtr);
                resPtr = IntPtr.Zero;
                if (string.IsNullOrEmpty(resJson)) return RetypeDecision.None;

                var wire = JsonSerializer.Deserialize<WireResponse>(resJson, JsonOptions);
                if (wire is null) return RetypeDecision.None;

                var action = wire.Action switch
                {
                    "typo" => RetypeAction.Typo,
                    "switch" => RetypeAction.Switch,
                    _ => RetypeAction.None,
                };
                if (action == RetypeAction.None) return RetypeDecision.None;

                return new RetypeDecision
                {
                    Action = action,
                    Kind = wire.Kind ?? "",
                    FromText = wire.FromText ?? "",
                    ToText = wire.ToText ?? "",
                    ReplacesPrevWord = wire.ReplacesPrevWord,
                    BackCorrectWords = wire.BackCorrectWords ?? [],
                    FromLayout = wire.FromLayout ?? "us",
                    ToLayout = wire.ToLayout ?? "us",
                    Reason = wire.Reason ?? "",
                };
            }
            finally
            {
                if (resPtr != IntPtr.Zero) _freeString!(resPtr);
                Marshal.FreeHGlobal(reqPtr);
            }
        }
        finally
        {
            _handleLock.ExitReadLock();
        }
    }

    public void Dispose()
    {
        IntPtr toDestroy = IntPtr.Zero;
        _handleLock.EnterWriteLock();
        try
        {
            if (_disposed) return;
            _disposed = true;
            toDestroy = _engineHandle;
            _engineHandle = IntPtr.Zero;
        }
        finally
        {
            _handleLock.ExitWriteLock();
        }

        if (toDestroy != IntPtr.Zero && _destroy is not null)
        {
            _destroy(toDestroy);
        }
        _handleLock.Dispose();
    }

    private static bool EnsureLibraryLoaded(out string? error)
    {
        lock (LibraryLock)
        {
            if (_libraryHandle != IntPtr.Zero)
            {
                error = null;
                return true;
            }
            if (_libraryLoadError is not null)
            {
                error = _libraryLoadError;
                return false;
            }

            string baseDir = AppContext.BaseDirectory;
            string[] candidates =
            [
                Path.Combine(baseDir, "runtimes", "win-x64", "native", "cotabby_retype.dll"),
                Path.Combine(baseDir, "cotabby_retype.dll"),
                LibraryName,
            ];

            IntPtr loaded = IntPtr.Zero;
            foreach (string candidate in candidates)
            {
                if (candidate != LibraryName && !File.Exists(candidate)) continue;
                if (NativeLibrary.TryLoad(candidate, out loaded)) break;
            }

            if (loaded == IntPtr.Zero)
            {
                _libraryLoadError = $"Could not load {LibraryName}.dll from {baseDir}";
                error = _libraryLoadError;
                return false;
            }

            try
            {
                _version = Marshal.GetDelegateForFunctionPointer<VersionDelegate>(
                    NativeLibrary.GetExport(loaded, "cotabby_retype_version"));
                _create = Marshal.GetDelegateForFunctionPointer<CreateDelegate>(
                    NativeLibrary.GetExport(loaded, "cotabby_retype_create"));
                _destroy = Marshal.GetDelegateForFunctionPointer<DestroyDelegate>(
                    NativeLibrary.GetExport(loaded, "cotabby_retype_destroy"));
                _freeString = Marshal.GetDelegateForFunctionPointer<FreeStringDelegate>(
                    NativeLibrary.GetExport(loaded, "cotabby_retype_free_string"));
                _evaluateJson = Marshal.GetDelegateForFunctionPointer<EvaluateJsonDelegate>(
                    NativeLibrary.GetExport(loaded, "cotabby_retype_evaluate_json"));
                _libraryHandle = loaded;
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                NativeLibrary.Free(loaded);
                _libraryLoadError = ex.Message;
                error = _libraryLoadError;
                return false;
            }
        }
    }

    private static IntPtr AllocUtf8(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        IntPtr ptr = Marshal.AllocHGlobal(bytes.Length + 1);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        Marshal.WriteByte(ptr, bytes.Length, 0);
        return ptr;
    }

    private static string? ReadAndFreeUtf8(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return null;
        try
        {
            return Marshal.PtrToStringUTF8(ptr);
        }
        finally
        {
            _freeString!(ptr);
        }
    }

    private sealed record WireAmbigWord(string Text, string Layout);

    private sealed class WireRequest
    {
        public string Mode { get; init; } = "committed";
        public string Word { get; init; } = "";
        public string? PrevWord { get; init; }
        public IReadOnlyList<string> PrevContext { get; init; } = [];
        public string? Layout { get; init; }
        public IReadOnlyList<string> EnabledLayouts { get; init; } = [];
        public bool AllowTypoCorrection { get; init; }
        public bool AllowContextAndSpaceFixes { get; init; }
        public bool AllowLayoutSwitch { get; init; }
        public IReadOnlyList<WireAmbigWord> PrevAmbigWords { get; init; } = [];
    }

    private sealed class WireResponse
    {
        public string? Action { get; init; }
        public string? Kind { get; init; }
        public string? FromText { get; init; }
        public string? ToText { get; init; }
        public bool ReplacesPrevWord { get; init; }
        public int BackCorrectCount { get; init; }
        public List<string>? BackCorrectWords { get; init; }
        public string? FromLayout { get; init; }
        public string? ToLayout { get; init; }
        public string? Reason { get; init; }
    }
}
