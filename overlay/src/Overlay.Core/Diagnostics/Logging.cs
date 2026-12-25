using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace OverlayAssistant.Core.Diagnostics;

public enum LogLevel
{
    Debug = 0,
    Info = 1,
    Warning = 2,
    Error = 3,
}

public readonly struct LogEntry
{
    public LogEntry(DateTimeOffset timestamp, LogLevel level, string message, string? detail = null)
    {
        Timestamp = timestamp;
        Level = level;
        Message = message ?? string.Empty;
        Detail = detail;
    }

    public DateTimeOffset Timestamp { get; }

    public LogLevel Level { get; }

    public string Message { get; }

    /// <summary>Optional exception text or Win32 error description.</summary>
    public string? Detail { get; }

    public string Format()
    {
        var builder = new StringBuilder();
        builder.Append(Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
        builder.Append(' ');
        builder.Append(Level.ToString().ToUpperInvariant().PadRight(7));
        builder.Append(' ');
        builder.Append(Message);
        if (!string.IsNullOrWhiteSpace(Detail))
        {
            builder.Append(" | ");
            builder.Append(Detail);
        }

        return builder.ToString();
    }
}

public interface ILogSink
{
    void Write(LogEntry entry);
}

/// <summary>Collects entries in memory. Used by the tests and by the control panel.</summary>
public sealed class InMemoryLogSink : ILogSink
{
    private readonly object _gate = new();
    private readonly List<LogEntry> _entries = new();

    public event Action<LogEntry>? EntryWritten;

    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return _entries.ToArray();
            }
        }
    }

    public void Write(LogEntry entry)
    {
        lock (_gate)
        {
            _entries.Add(entry);
        }

        EntryWritten?.Invoke(entry);
    }

    public bool Contains(LogLevel level, string fragment) =>
        Find(level, fragment) is not null;

    public LogEntry? Find(LogLevel level, string fragment)
    {
        foreach (var entry in Entries)
        {
            if (entry.Level == level &&
                entry.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        return null;
    }
}

/// <summary>
/// Appends to a log file. Never throws: an I/O failure is recorded in <see cref="LastError"/>
/// so the caller (a UI error handler) cannot be taken down by logging.
/// </summary>
public sealed class FileLogSink : ILogSink, IDisposable
{
    private readonly object _gate = new();
    private readonly string _path;
    private StreamWriter? _writer;
    private bool _disposed;

    public FileLogSink(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("A log path is required.", nameof(path));
        }

        _path = path;
        LastError = null;
        EnsureDirectory();
    }

    public string Path => _path;

    public string? LastError { get; private set; }

    public void Write(LogEntry entry)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                _writer ??= new StreamWriter(
                    new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.Read),
                    Encoding.UTF8);

                _writer.WriteLine(entry.Format());
                _writer.Flush();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                LastError = ex.Message;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                _writer?.Dispose();
            }
            catch (IOException)
            {
                // Deliberately ignored: closing a log file must never surface an error.
            }

            _writer = null;
        }
    }

    private void EnsureDirectory()
    {
        try
        {
            var directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(_path));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LastError = ex.Message;
        }
    }
}

public sealed class CompositeLogSink : ILogSink
{
    private readonly ILogSink[] _sinks;

    public CompositeLogSink(params ILogSink[] sinks)
    {
        _sinks = sinks ?? throw new ArgumentNullException(nameof(sinks));
    }

    public void Write(LogEntry entry)
    {
        foreach (var sink in _sinks)
        {
            try
            {
                sink.Write(entry);
            }
            catch (Exception)
            {
                // A broken sink must not stop the others.
            }
        }
    }
}

public static class LogSinkExtensions
{
    public static void Debug(this ILogSink sink, string message, string? detail = null) =>
        sink.Write(new LogEntry(DateTimeOffset.Now, LogLevel.Debug, message, detail));

    public static void Info(this ILogSink sink, string message, string? detail = null) =>
        sink.Write(new LogEntry(DateTimeOffset.Now, LogLevel.Info, message, detail));

    public static void Warn(this ILogSink sink, string message, string? detail = null) =>
        sink.Write(new LogEntry(DateTimeOffset.Now, LogLevel.Warning, message, detail));

    public static void Error(this ILogSink sink, string message, Exception? exception = null) =>
        sink.Write(new LogEntry(DateTimeOffset.Now, LogLevel.Error, message, exception?.ToString()));

    public static void Error(this ILogSink sink, string message, string? detail) =>
        sink.Write(new LogEntry(DateTimeOffset.Now, LogLevel.Error, message, detail));
}
