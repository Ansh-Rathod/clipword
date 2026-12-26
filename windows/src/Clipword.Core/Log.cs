using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Clipword.Core;

public enum LogLevel { Debug, Info, Warning, Error, Fatal }

/// <summary>
/// Append-only local diagnostics. Logging is inert until the process calls
/// <see cref="Start"/> (unit tests therefore never write into the user's data
/// folder). Entries are queued to a background writer so clipboard and keyboard
/// paths don't wait for disk I/O; errors and fatal entries request a flush.
///
/// Privacy rule: callers pass metadata only. Clipboard text, search text, file
/// contents, URLs, image bytes and titles must never be used as messages or
/// context values.
/// </summary>
public static partial class Log
{
    private static readonly object Gate = new();
    private static FileLogWriter? _writer;
    private static bool _crashHandlersInstalled;

    public static bool Started
    {
        get { lock (Gate) return _writer is not null; }
    }

    public static string? CurrentPath
    {
        get { lock (Gate) return _writer?.Path; }
    }

    /// <summary>Starts logging into <c>clipword.log</c> in the active data directory. Idempotent.</summary>
    public static void Start()
    {
        lock (Gate)
        {
            if (_writer is not null) return;
            _writer = new FileLogWriter(Path.Combine(AppEnvironment.DataDirectory, "clipword.log"));
            if (!_crashHandlersInstalled)
            {
                _crashHandlersInstalled = true;
                AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                {
                    if (e.ExceptionObject is Exception ex)
                        Fatal("crash.process", "unhandled process exception", ex, ("terminating", e.IsTerminating));
                    else
                        Fatal("crash.process", "unhandled process exception object", ("terminating", e.IsTerminating));
                };
                TaskScheduler.UnobservedTaskException += (_, e) =>
                {
                    Error("crash.task", "unobserved task exception", e.Exception);
                    e.SetObserved();
                };
                AppDomain.CurrentDomain.ProcessExit += (_, _) =>
                {
                    Debug("log", "process exit flush");
                    Flush(1500);
                };
            }
        }
        Info("log", "logging started", ("testMode", AppEnvironment.TestMode), ("dataDirectoryOverride", AppEnvironment.HasDataDirectoryOverride));
    }

    public static void Debug(string category, string message, params (string Key, object? Value)[] context) =>
        Write(LogLevel.Debug, category, message, null, context);

    public static void Info(string category, string message, params (string Key, object? Value)[] context) =>
        Write(LogLevel.Info, category, message, null, context);

    public static void Warning(string category, string message, params (string Key, object? Value)[] context) =>
        Write(LogLevel.Warning, category, message, null, context);

    public static void Error(string category, string message, params (string Key, object? Value)[] context) =>
        Write(LogLevel.Error, category, message, null, context);

    public static void Error(string category, Exception ex) =>
        Write(LogLevel.Error, category, "operation failed", ex, []);

    public static void Error(string category, string message, Exception ex, params (string Key, object? Value)[] context) =>
        Write(LogLevel.Error, category, message, ex, context);

    public static void Fatal(string category, string message, params (string Key, object? Value)[] context)
    {
        Write(LogLevel.Fatal, category, message, null, context);
        Flush(1000);
    }

    public static void Fatal(string category, string message, Exception ex, params (string Key, object? Value)[] context)
    {
        Write(LogLevel.Fatal, category, message, ex, context);
        Flush(1000);
    }

    private static void Write(LogLevel level, string category, string message, Exception? ex, (string Key, object? Value)[] context)
    {
        FileLogWriter? writer;
        lock (Gate) writer = _writer;
        if (writer is null) return;

        writer.Enqueue(FormatLine(level, category, message, ex, context));
        if (level >= LogLevel.Error) writer.Flush(1000);
    }

    /// <summary>Formats one line. Internal for tests; production callers use the level methods above.</summary>
    internal static string FormatLine(LogLevel level, string category, string message, Exception? ex = null, (string Key, object? Value)[]? context = null, DateTimeOffset? timestamp = null, int? threadId = null)
    {
        var sb = new StringBuilder(256);
        sb.Append((timestamp ?? DateTimeOffset.Now).ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture));
        sb.Append(' ').Append(level switch
        {
            LogLevel.Debug => "DBG",
            LogLevel.Info => "INF",
            LogLevel.Warning => "WRN",
            LogLevel.Error => "ERR",
            _ => "FTL",
        });
        sb.Append(" [").Append(Sanitize(category, 80, quote: false)).Append("] ");
        sb.Append(Sanitize(message, 512, quote: false));
        sb.Append(" thread=").Append(threadId ?? Environment.CurrentManagedThreadId);
        if (context is not null)
        {
            foreach (var (key, value) in context)
            {
                if (string.IsNullOrWhiteSpace(key)) continue;
                sb.Append(' ').Append(Sanitize(key, 60, quote: false)).Append('=');
                AppendValue(sb, value);
            }
        }
        if (ex is not null)
        {
            sb.Append(" exception.type=").Append(ex.GetType().FullName ?? ex.GetType().Name);
            sb.Append(" exception.hresult=0x").Append(ex.HResult.ToString("X8", CultureInfo.InvariantCulture));
            sb.Append(" exception.message=");
            AppendValue(sb, ex.Message);
            if (ex.StackTrace is { } stack)
            {
                sb.Append(" exception.stack=");
                AppendValue(sb, stack);
            }
            if (ex.InnerException is { } inner)
            {
                sb.Append(" inner.type=").Append(inner.GetType().FullName ?? inner.GetType().Name);
                sb.Append(" inner.message=");
                AppendValue(sb, inner.Message);
            }
        }
        return sb.ToString();
    }

    public static void Flush(int millisecondsTimeout = 1000)
    {
        FileLogWriter? writer;
        lock (Gate) writer = _writer;
        writer?.Flush(millisecondsTimeout);
    }

    private static void AppendValue(StringBuilder sb, object? value)
    {
        switch (value)
        {
            case null:
                sb.Append("null");
                return;
            case bool b:
                sb.Append(b ? "true" : "false");
                return;
            case string s:
                sb.Append(Sanitize(s, 512, quote: true));
                return;
            case DateTime dt:
                sb.Append('"').Append(dt.ToString("o", CultureInfo.InvariantCulture)).Append('"');
                return;
            case DateTimeOffset dto:
                sb.Append('"').Append(dto.ToString("o", CultureInfo.InvariantCulture)).Append('"');
                return;
            case IFormattable formattable:
                sb.Append(Sanitize(formattable.ToString(null, CultureInfo.InvariantCulture) ?? "", 256, quote: false));
                return;
            default:
                sb.Append(Sanitize(value.ToString() ?? value.GetType().Name, 256, quote: true));
                return;
        }
    }

    [GeneratedRegex(@"(?i)\b(?:https?|file)://[^\s""']+")]
    private static partial Regex UrlPattern();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])(?:[A-Za-z]:\\|\\\\)[^\r\n""']*")]
    private static partial Regex WindowsPathPattern();

    /// <summary>Defense-in-depth redaction for values that were never supposed to be logged.</summary>
    private static string Redact(string text)
    {
        if (text.Contains("://", StringComparison.Ordinal)) text = UrlPattern().Replace(text, "<url>");
        if (text.Contains(":\\", StringComparison.Ordinal) || text.StartsWith("\\\\", StringComparison.Ordinal))
            text = WindowsPathPattern().Replace(text, "<path>");
        return text;
    }

    private static string Sanitize(string text, int maxLength, bool quote)
    {
        text = Redact(text);
        if (text.Length > maxLength) text = text[..maxLength] + "…";
        var sb = new StringBuilder(text.Length + 2);
        if (quote) sb.Append('"');
        foreach (var c in text)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"' when quote: sb.Append("\\\""); break;
                case '\r': sb.Append("\\r"); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (char.IsControl(c)) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }
        if (quote) sb.Append('"');
        return sb.ToString();
    }
}
