using System.Collections.Concurrent;
using System.Text;

namespace Clipword.Core;

/// <summary>Background rotating file writer. It never throws into application code.</summary>
internal sealed class FileLogWriter : IDisposable
{
    private sealed class WorkItem
    {
        public string? Line;
        public TaskCompletionSource? FlushDone;
    }

    public const long DefaultMaxFileBytes = 1024 * 1024;
    public const int DefaultRetainedFiles = 5;

    private readonly ConcurrentQueue<WorkItem> _queue = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private readonly long _maxFileBytes;
    private readonly int _retainedFiles;
    private StreamWriter? _writer;
    private long _currentBytes;
    private bool _disabled;
    private volatile bool _stop;

    public string Path { get; }

    public FileLogWriter(string path, long maxFileBytes = DefaultMaxFileBytes, int retainedFiles = DefaultRetainedFiles)
    {
        Path = path;
        _maxFileBytes = Math.Max(1024, maxFileBytes);
        _retainedFiles = Math.Max(0, retainedFiles);
        _thread = new Thread(Run) { IsBackground = true, Name = "Clipword log writer" };
        _thread.Start();
    }

    public void Enqueue(string line)
    {
        if (_stop) return;
        _queue.Enqueue(new WorkItem { Line = line });
        _wake.Set();
    }

    public void Flush(int millisecondsTimeout = 1000)
    {
        if (_stop) return;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Enqueue(new WorkItem { FlushDone = done });
        _wake.Set();
        try { done.Task.Wait(millisecondsTimeout); }
        catch { }
    }

    private void Run()
    {
        try
        {
            while (true)
            {
                _wake.WaitOne(250);
                Drain();
                if (_stop && _queue.IsEmpty) break;
            }
        }
        finally
        {
            try { _writer?.Flush(); } catch { }
            try { _writer?.Dispose(); } catch { }
        }
    }

    private void Drain()
    {
        var wrote = false;
        while (_queue.TryDequeue(out var item))
        {
            try
            {
                if (item.Line is not null && !_disabled)
                {
                    WriteLine(item.Line);
                    wrote = true;
                }
                if (item.FlushDone is { } done)
                {
                    if (wrote)
                    {
                        _writer?.Flush();
                        wrote = false;
                    }
                    else
                    {
                        _writer?.Flush();
                    }
                    done.TrySetResult();
                }
            }
            catch
            {
                // Logging must never bring down the app. Disable after a write/rotation failure.
                _disabled = true;
                item.FlushDone?.TrySetResult();
            }
        }
        if (wrote)
        {
            try { _writer?.Flush(); }
            catch { _disabled = true; }
        }
    }

    private void WriteLine(string line)
    {
        EnsureOpen();
        if (_writer is null) return;
        var bytes = Encoding.UTF8.GetByteCount(line) + Environment.NewLine.Length;
        if (_currentBytes > 0 && _currentBytes + bytes > _maxFileBytes) Rotate();
        EnsureOpen();
        if (_writer is null) return;
        _writer.WriteLine(line);
        _currentBytes += bytes;
    }

    private void EnsureOpen()
    {
        if (_writer is not null) return;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var stream = new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 4096);
        _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        _currentBytes = stream.Position;
    }

    private void Rotate()
    {
        _writer?.Flush();
        _writer?.Dispose();
        _writer = null;
        var directory = System.IO.Path.GetDirectoryName(Path)!;
        var name = System.IO.Path.GetFileNameWithoutExtension(Path);
        var extension = System.IO.Path.GetExtension(Path);
        string Archive(int index) => System.IO.Path.Combine(directory, $"{name}.{index}{extension}");

        if (_retainedFiles == 0)
        {
            if (File.Exists(Path)) File.Delete(Path);
            return;
        }
        var oldest = Archive(_retainedFiles);
        if (File.Exists(oldest)) File.Delete(oldest);
        for (var i = _retainedFiles - 1; i >= 1; i--)
        {
            var source = Archive(i);
            if (File.Exists(source)) File.Move(source, Archive(i + 1), overwrite: true);
        }
        if (File.Exists(Path)) File.Move(Path, Archive(1), overwrite: true);
    }

    public void Dispose()
    {
        if (_stop) return;
        _stop = true;
        _wake.Set();
        _thread.Join(2000);
        _wake.Dispose();
    }
}
