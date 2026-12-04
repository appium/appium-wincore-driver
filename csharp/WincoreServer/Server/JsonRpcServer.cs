using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using WincoreServer.Diagnostics;
using WincoreServer.Logging;
using WincoreServer.Protocol;
using WincoreServer.State;
using WincoreServer.Uia3;

namespace WincoreServer.Server;

public class JsonRpcServer
{
    private readonly CommandDispatcher _dispatcher;
    private readonly SessionState _state;
    private readonly SessionRecorder? _recorder;
    private readonly JsonSerializerOptions _jsonOptions;

    public JsonRpcServer(Plugins.PluginHost plugins, string? recordingPath = null)
    {
        _dispatcher = new CommandDispatcher(plugins);
        _state = new SessionState();
        plugins.CreateProviders(_state);
        _recorder = recordingPath != null ? new SessionRecorder(recordingPath) : null;

        _jsonOptions = new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            // Off-screen / virtualized elements can return +/-Infinity for BoundingRectangle
            // coordinates. Without this, getProperty throws on ArgumentException rather than
            // returning a usable value.
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        };
    }

    public void Run()
    {
        // UIAutomation COM requires STA. Keep the entire request loop synchronous
        // so no await ever marshals a continuation onto an MTA thread-pool thread.
        Console.InputEncoding = System.Text.Encoding.UTF8;
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        // Startup banner with assembly version + build timestamp so the driver
        // log shows exactly which server binary is running — useful when debugging
        // across rebuilds and drivers bumped between sessions.
        var asm = System.Reflection.Assembly.GetExecutingAssembly();
        var version = asm.GetName().Version?.ToString() ?? "unknown";
        var informationalVersion = asm.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion ?? version;
        var buildTime = File.GetLastWriteTime(Environment.ProcessPath ?? asm.Location).ToString("yyyy-MM-dd HH:mm:ss");
        LogToStderr($"WincoreServer v{informationalVersion} (built {buildTime}) started. Waiting for commands...");

        using var reader = new StreamReader(Console.OpenStandardInput(), System.Text.Encoding.UTF8);

        while (true)
        {
            var line = reader.ReadLine();

            if (line == null)
            {
                LogToStderr("stdin closed. Shutting down.");
                break;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            ProcessLine(line);
        }

        _state.Dispose();
        _recorder?.Dispose();
    }

    private void ProcessLine(string line)
    {
        Request? request = null;
        var sw = Stopwatch.StartNew();

        try
        {
            request = JsonSerializer.Deserialize<Request>(line, _jsonOptions);

            if (request == null)
            {
                WriteResponse(new Response
                {
                    Id = 0,
                    Error = new ErrorInfo { Code = ErrorCodes.InvalidArgument, Message = "Failed to parse request." },
                    DurationMs = sw.ElapsedMilliseconds,
                });
                return;
            }

            _recorder?.RecordRequest(request);
            LogToStderr($"[{request.Id}] -> {request.Method}");

            if (request.Method == "dispose")
            {
                _state.Dispose();
                var response = new Response
                {
                    Id = request.Id,
                    Result = null,
                    DurationMs = sw.ElapsedMilliseconds,
                };
                _recorder?.RecordResponse(response);
                WriteResponse(response);
                Environment.Exit(0);
                return;
            }

            if (!_dispatcher.HasHandler(request.Method))
            {
                var errorResponse = new Response
                {
                    Id = request.Id,
                    Error = new ErrorInfo { Code = ErrorCodes.UnknownMethod, Message = $"Unknown method: '{request.Method}'" },
                    DurationMs = sw.ElapsedMilliseconds,
                };
                _recorder?.RecordResponse(errorResponse);
                WriteResponse(errorResponse);
                return;
            }

            var result = _dispatcher.Execute(request.Method, _state, request.Params);
            sw.Stop();

            var successResponse = new Response
            {
                Id = request.Id,
                Result = result,
                Warning = _state.TakeIntegrityWarning(),
                DurationMs = sw.ElapsedMilliseconds,
            };

            _recorder?.RecordResponse(successResponse);

            if (sw.ElapsedMilliseconds > 500)
            {
                LogToStderr($"[{request.Id}] <- {request.Method} SLOW ({sw.ElapsedMilliseconds}ms)");
            }
            else
            {
                LogToStderr($"[{request.Id}] <- {request.Method} ({sw.ElapsedMilliseconds}ms)");
            }

            WriteResponse(successResponse);
        }
        catch (Exception ex)
        {
            sw.Stop();
            var errorCode = ToErrorCode(ex, IsRootWindowGone);

            var errorResponse = new Response
            {
                Id = request?.Id ?? 0,
                Error = new ErrorInfo { Code = errorCode, Message = ErrorMessage(ex, request, _state, _dispatcher) },
                Warning = _state.TakeIntegrityWarning(),
                DurationMs = sw.ElapsedMilliseconds,
            };

            _recorder?.RecordResponse(errorResponse);
            var fullChain = GetExceptionChain(ex);
            LogToStderr($"[{request?.Id}] ERROR {request?.Method}: {fullChain}");
            WriteResponse(errorResponse);
        }
    }

    internal static bool IsAccessDenied(Exception ex) =>
        ex.HResult == unchecked((int)0x80070005) || ex is Win32Exception { NativeErrorCode: 5 } ||
        (ex is AggregateException aggregate
            ? aggregate.InnerExceptions.Any(IsAccessDenied)
            : ex.InnerException != null && IsAccessDenied(ex.InnerException));

    internal static string ErrorMessage(Exception ex, Request? request, SessionState state, CommandDispatcher dispatcher)
    {
        if (request == null || !IsAccessDenied(ex)) return ex.Message;
        try
        {
            var isSearch = request.Method.Equals("findElement", StringComparison.OrdinalIgnoreCase) ||
                request.Method.Equals("findElements", StringComparison.OrdinalIgnoreCase) ||
                request.Method.Equals("evaluateXPath", StringComparison.OrdinalIgnoreCase);
            if (!isSearch && !dispatcher.ElementRoutes.ContainsKey(request.Method)) return ex.Message;

            var key = isSearch ? "contextElementId" : "elementId";
            string? warning = null;
            if (request.Params is { ValueKind: JsonValueKind.Object } p &&
                p.TryGetProperty(key, out var id) && id.ValueKind == JsonValueKind.String)
            {
                // An element can belong to a different process from the session root.
                // A provider's opaque ID has no native UIA process to diagnose.
                if (id.GetString() is { } elementId && !state.Providers.TryResolve(elementId, out _) &&
                    state.ElementTable.TryGetValue(elementId, out var element))
                    warning = ProcessIntegrity.WarningForProcess(element.CurrentProcessId);
            }
            else if (isSearch)
            {
                warning = state.RootIntegrityWarning;
            }
            if (warning == null) return ex.Message;
            return isSearch ? $"{ex.Message} Search context: {warning}" : $"{ex.Message} {warning}";
        }
        catch (Exception)
        {
            // A stale element or inaccessible provider must not replace the original error.
            return ex.Message;
        }
    }

    /// <summary>
    /// Maps a command handler's exception to a protocol error code. UIA reports an element
    /// that no longer exists as UIA_E_ELEMENTNOTAVAILABLE; when the session's root window is
    /// the thing that is gone (e.g. a dialog the session switched to was closed) that is
    /// <see cref="ErrorCodes.NoSuchWindow"/>, otherwise the element itself is stale.
    /// </summary>
    internal static string ToErrorCode(Exception ex, Func<bool> isRootWindowGone) => ex switch
    {
        NoSuchWindowException => ErrorCodes.NoSuchWindow,
        InvalidSelectorException => ErrorCodes.InvalidSelector,
        InvalidElementStateException => ErrorCodes.InvalidElementState,
        ElementNotInteractableException => ErrorCodes.ElementNotInteractable,
        KeyNotFoundException => ErrorCodes.ElementNotFound,
        ArgumentException => ErrorCodes.InvalidArgument,
        NotSupportedException => ErrorCodes.PatternNotSupported,
        InvalidOperationException when ex.Message.Contains("Pattern") => ErrorCodes.PatternNotSupported,
        InvalidOperationException => ErrorCodes.InternalError,
        COMException { HResult: UiaErrors.ElementNotAvailable } =>
            isRootWindowGone() ? ErrorCodes.NoSuchWindow : ErrorCodes.ElementNotAvailable,
        _ => ErrorCodes.InternalError,
    };

    /// <summary>
    /// True when <paramref name="ex"/> reports the element or its window as gone (stale
    /// element, unknown element id, closed window). Best-effort steps swallow other failures
    /// but must let these through, so the caller sees the usual stale / no-such-window error.
    /// </summary>
    internal static bool IsGone(Exception ex) => ToErrorCode(ex, () => false) is
        ErrorCodes.ElementNotFound or ErrorCodes.ElementNotAvailable or ErrorCodes.NoSuchWindow;

    /// <summary>
    /// True when the session's root window no longer exists. <see cref="SessionState.GetLiveRoot"/>
    /// re-resolves the root from its HWND and only falls back to the cached element when that
    /// lookup fails, so a WPF window that rebuilt its automation peers is not reported as gone.
    /// </summary>
    private bool IsRootWindowGone()
    {
        try
        {
            return _state.GetLiveRoot() is { } root && UiaErrors.IsGone(root);
        }
        catch
        {
            // Only used to pick an error code for a failure that is already being reported;
            // never let this probe replace the original error.
            return false;
        }
    }

    private void WriteResponse(Response response)
    {
        var json = JsonSerializer.Serialize(response, _jsonOptions);
        Console.WriteLine(json);
        Console.Out.Flush();
    }

    private static void LogToStderr(string message)
    {
        Console.Error.WriteLine($"[{DateTime.UtcNow:HH:mm:ss.fff}] {message}");
        Console.Error.Flush();
    }

    private static string GetExceptionChain(Exception ex)
    {
        var parts = new List<string>();
        var current = ex;
        while (current != null)
        {
            parts.Add($"{current.GetType().Name}: {current.Message}");
            current = current.InnerException;
        }
        return string.Join(" --> ", parts);
    }
}
