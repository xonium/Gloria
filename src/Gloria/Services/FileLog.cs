using Gloria.Data;
using Microsoft.Extensions.Logging;

namespace Gloria.Services;

/// <summary>
/// Writes warnings and errors to <c>gloria.log</c> in the data folder, so an installed copy leaves something to
/// look at. When the file passes <see cref="MaxBytes"/> it becomes <c>gloria.log.1</c> and a new one starts.
/// </summary>
public sealed class FileLogProvider : ILoggerProvider
{
	private const long MaxBytes = 1 << 20;

	private static readonly Lock Gate = new();

	public static string LogPath => Path.Combine(DatabaseLocation.DataDirectory, "gloria.log");

	public ILogger CreateLogger(string categoryName) => new FileLogger(categoryName);

	public void Dispose()
	{
	}

	private static void Write(string line)
	{
		try
		{
			lock (Gate)
			{
				Directory.CreateDirectory(DatabaseLocation.DataDirectory);
				if (new FileInfo(LogPath) is { Exists: true, Length: > MaxBytes })
					File.Move(LogPath, LogPath + ".1", overwrite: true);
				File.AppendAllText(LogPath, line);
			}
		}
		catch (Exception)
		{
			// Logging must never be what takes the app down.
		}
	}

	private sealed class FileLogger(string category) : ILogger
	{
		public IDisposable? BeginScope<TState>(TState state)
			where TState : notnull => null;

		public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
		{
			if (!IsEnabled(logLevel))
				return;

			var text = $"{DateTimeOffset.Now:O} {logLevel} {category}: {formatter(state, exception)}{Environment.NewLine}";
			Write(exception is null ? text : $"{text}{exception}{Environment.NewLine}");
		}
	}
}
