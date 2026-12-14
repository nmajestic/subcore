using Microsoft.Extensions.Logging;

namespace Subcore.Mcp;

internal sealed class FileLoggerProvider(string logPath) : ILoggerProvider
{
    private const long MaxBytes = 5 * 1024 * 1024;
    private readonly Lock _lock = new();

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose()
    {
    }

    private void Write(LogLevel level, string category, string message, Exception? exception)
    {
        var line = exception is null
            ? $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} [{level}] [{category}] {message}{Environment.NewLine}"
            : $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} [{level}] [{category}] {message}{Environment.NewLine}{exception}{Environment.NewLine}";

        try
        {
            lock (_lock)
            {
                var dir = Path.GetDirectoryName(logPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                if (File.Exists(logPath) && new FileInfo(logPath).Length > MaxBytes)
                    File.Move(logPath, logPath + ".prev", overwrite: true);

                File.AppendAllText(logPath, line);
            }
        }
        catch
        {
            // Logging must never crash the stdio MCP server.
        }
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
                return;

            var message = formatter(state, exception);
            if (string.IsNullOrEmpty(message) && exception is null)
                return;

            provider.Write(logLevel, category, message, exception);
        }
    }
}
