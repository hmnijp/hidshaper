using System.Text;

namespace HidShaper.Cli;

/// <summary>
/// Duplicates <see cref="Console.Out"/> and <see cref="Console.Error"/> into a log file
/// (append mode, flushed after every write) until disposed. Console output is unchanged.
/// </summary>
internal sealed class ConsoleLog : IDisposable
{
    private readonly TextWriter _previousOut;
    private readonly TextWriter _previousError;
    private readonly StreamWriter _file;
    private readonly TeeWriter _out;
    private readonly TeeWriter _error;
    private bool _disposed;

    private ConsoleLog(string path)
    {
        _previousOut = Console.Out;
        _previousError = Console.Error;
        _file = new StreamWriter(path, append: true, new UTF8Encoding(false)) { AutoFlush = true };
        var gate = new object();
        _out = new TeeWriter(_previousOut, _file, gate);
        _error = new TeeWriter(_previousError, _file, gate);
        Console.SetOut(_out);
        Console.SetError(_error);
    }

    public static ConsoleLog Open(string path) => new(path);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        Console.SetOut(_previousOut);
        Console.SetError(_previousError);
        _file.Dispose();
    }

    private sealed class TeeWriter : TextWriter
    {
        private readonly TextWriter _console;
        private readonly TextWriter _file;
        private readonly object _gate;

        public TeeWriter(TextWriter console, TextWriter file, object gate)
        {
            _console = console;
            _file = file;
            _gate = gate;
        }

        public override Encoding Encoding => _console.Encoding;

        public override void Write(char value)
        {
            lock (_gate)
            {
                _file.Write(value);
                _console.Write(value);
            }
        }

        public override void Write(string? value)
        {
            if (value is null)
                return;
            lock (_gate)
            {
                _file.Write(value);
                _console.Write(value);
            }
        }

        public override void WriteLine()
        {
            lock (_gate)
            {
                _file.WriteLine();
                _console.WriteLine();
            }
        }

        public override void WriteLine(string? value)
        {
            lock (_gate)
            {
                _file.WriteLine(value);
                _console.WriteLine(value);
            }
        }

        public override void Flush()
        {
            lock (_gate)
            {
                _file.Flush();
                _console.Flush();
            }
        }
    }
}
