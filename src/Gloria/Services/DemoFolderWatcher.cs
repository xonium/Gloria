using Gloria.Data;
using Gloria.Data.Import;
using Microsoft.Extensions.Logging;

namespace Gloria.Services;

/// <summary>
/// Imports demos as they land in the saved demo folders, while the app runs: a match downloaded in CS2 shows up
/// without a restart or a rescan. A demo is queued once it has stopped growing and its writer has let go of it.
/// Turned off with the <see cref="SettingKey"/> setting.
/// </summary>
public sealed class DemoFolderWatcher(ImportQueue queue, AppSettings settings, ILogger<DemoFolderWatcher> logger) : IDisposable
{
	public const string SettingKey = "auto-import";

	private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(5);
	private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(2);

	private readonly List<FileSystemWatcher> _watchers = [];
	private readonly SettlingFiles _files = new(Quiet);
	private Timer? _timer;

	public bool Enabled
	{
		get => settings.Get(SettingKey) != "off";
		set
		{
			settings.Set(SettingKey, value ? null : "off");
			Sync();
		}
	}

	/// <summary>Watches the folders saved now. Call at startup and whenever the folders or the setting change.</summary>
	public void Sync()
	{
		foreach (var watcher in _watchers)
			watcher.Dispose();
		_watchers.Clear();
		_files.Clear();
		if (!Enabled)
			return;

		foreach (var folder in settings.DemoFolders)
		{
			try
			{
				if (!Directory.Exists(folder))
					continue;

				var watcher = new FileSystemWatcher(folder, "*.dem")
				{
					IncludeSubdirectories = true,
					NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
				};
				watcher.Created += (_, e) => _files.Saw(e.FullPath, DateTimeOffset.UtcNow);
				watcher.Changed += (_, e) => _files.Saw(e.FullPath, DateTimeOffset.UtcNow);
				watcher.Renamed += (_, e) => _files.Saw(e.FullPath, DateTimeOffset.UtcNow);
				watcher.Error += (_, e) => logger.LogWarning(e.GetException(), "Watching {Folder} failed", folder);
				watcher.EnableRaisingEvents = true;
				_watchers.Add(watcher);
			}
			catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
			{
				// A folder on a drive that is gone, or one we may not read: the rescan at startup says the same.
				logger.LogWarning(ex, "Can't watch {Folder}", folder);
			}
		}

		_timer ??= new Timer(_ => Check(), null, CheckEvery, CheckEvery);
	}

	private void Check()
	{
		if (_files.Count == 0)
			return;

		try
		{
			var now = DateTimeOffset.UtcNow;
			var settled = _files.Settled(now, SizeOf);
			var ready = new List<string>();
			foreach (var path in settled)
			{
				// Still open for writing somewhere: look again later.
				if (CanRead(path))
					ready.Add(path);
				else
					_files.Saw(path, now);
			}

			if (ready.Count > 0)
				MainThread.BeginInvokeOnMainThread(async () => await queue.EnqueueAsync(ready));
		}
		catch (Exception ex)
		{
			logger.LogWarning(ex, "Checking for new demos failed");
		}
	}

	private static long? SizeOf(string path)
	{
		try
		{
			var file = new FileInfo(path);
			return file.Exists ? file.Length : null;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	private static bool CanRead(string path)
	{
		try
		{
			using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
			return true;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return false;
		}
	}

	public void Dispose()
	{
		_timer?.Dispose();
		foreach (var watcher in _watchers)
			watcher.Dispose();
	}
}
