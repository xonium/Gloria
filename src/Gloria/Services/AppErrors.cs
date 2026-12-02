using Gloria.Data;

namespace Gloria.Services;

/// <summary>
/// Where failures nobody caught end up: written to <c>crash.log</c> in the data folder and shown in the sidebar.
/// A failed query or command then costs the user that one action, not the app.
/// </summary>
public static class AppErrors
{
	/// <summary>Raised on the UI thread with a line to show the user.</summary>
	public static event Action<string>? Reported;

	/// <summary>Set when the database couldn't be opened; the shell shows it and quits.</summary>
	public static string? StartupError { get; set; }

	public static string LogPath => Path.Combine(DatabaseLocation.DataDirectory, "crash.log");

	public static void Report(Exception? exception)
	{
		Log(exception);
		if (exception is null || Reported is not { } reported)
			return;

		var line = $"Something went wrong: {exception.GetBaseException().Message}";
		try
		{
			MainThread.BeginInvokeOnMainThread(() => reported(line));
		}
		catch (Exception)
		{
			// No dispatcher yet, or it is shutting down. The log has it.
		}
	}

	public static void Log(Exception? exception)
	{
		try
		{
			Directory.CreateDirectory(DatabaseLocation.DataDirectory);
			File.AppendAllText(LogPath, $"{DateTimeOffset.Now:O}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
		}
		catch (Exception)
		{
			// Logging must never be what takes the app down.
		}
	}
}
