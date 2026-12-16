namespace Gloria.Services;

/// <summary>
/// Development aids, driven by environment variables so they never trigger in normal use:
/// <list type="bullet">
/// <item>GLORIA_IMPORT imports a demo file or folder (paths separated by ';') and waits for it before anything else.</item>
/// <item>GLORIA_START_ROUTE opens a screen at startup, e.g. <c>encounter?id=12</c> or <c>//matches</c>.</item>
/// <item>GLORIA_CAPTURE saves a PNG of that screen after it has rendered; GLORIA_CAPTURE_SHELL=1 includes the sidebar.
/// Desktop screenshot tools see WinUI content as black, so this is how to check the UI from a script.</item>
/// <item>GLORIA_CAPTURE_SCROLL scrolls the page down by that many pixels before the capture, to check what is below the fold.</item>
/// <item>GLORIA_STRATEGY_AT moves the Strategies page's plan to that many seconds before the capture;
/// GLORIA_STRATEGY_HEAT=ours shows where the winning rounds had their players, =theirs where the other side was, =off none.
/// GLORIA_STRATEGY_PATHS=1 shows the other side's typical paths.
/// GLORIA_STRATEGY_PICK=n selects the n-th strategy (from 1) and GLORIA_STRATEGY_NAME gives it that nickname.</item>
/// <item>GLORIA_HIGHLIGHTS_MARK=n marks the first n recordable highlights on the Highlights page before the capture.</item>
/// <item>GLORIA_RECORD records the scene named by GLORIA_RECORD_SCENE (replay, overview or compare) as frames into that
/// folder, then quits; see <see cref="DevRecorder"/>.</item>
/// <item>GLORIA_THROW throws an exception with that message on the UI thread, as a failing page query would.</item>
/// <item>GLORIA_CLIP_OPTIONS=1 opens the clip options of Record clip over the start screen; a capture then shows them.
/// GLORIA_SCENARIO_OPTIONS=1 does the same for the scenario options of Replay scenario.</item>
/// </list>
/// Combine with GLORIA_DATA_DIR to run against a scratch database.
/// </summary>
public static class DevHooks
{
	public static async Task RunAsync(Shell shell)
	{
		if (Environment.GetEnvironmentVariable("GLORIA_IMPORT") is { Length: > 0 } import
			&& shell.Handler?.MauiContext?.Services.GetService<ImportQueue>() is { } queue)
		{
			foreach (var item in import.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			{
				if (Directory.Exists(item))
					await queue.EnqueueFolderAsync(item);
				else
					await queue.EnqueueAsync([item], again: true);
			}

			while (queue.Remaining > 0)
				await Task.Delay(500);
		}

		if (Environment.GetEnvironmentVariable("GLORIA_START_ROUTE") is { Length: > 0 } route)
			await shell.GoToAsync(route);

		if (Environment.GetEnvironmentVariable("GLORIA_RECORD") is { Length: > 0 } folder)
		{
			await DevRecorder.RunAsync(shell, folder, Environment.GetEnvironmentVariable("GLORIA_RECORD_SCENE") ?? "");
			return;
		}

		// Fails the way a page's query would, to check that the app reports it and carries on.
		if (Environment.GetEnvironmentVariable("GLORIA_THROW") is { Length: > 0 } message)
		{
			MainThread.BeginInvokeOnMainThread(async () =>
			{
				await Task.Yield();
				throw new InvalidOperationException(message);
			});
		}

		// Not awaited: the options wait for a choice, and the capture below should see them open.
		if (Environment.GetEnvironmentVariable("GLORIA_CLIP_OPTIONS") is { Length: > 0 }
			&& shell.Handler?.MauiContext?.Services.GetService<ClipOptionsDialog>() is { } clipOptions)
			_ = clipOptions.AskAsync();
		else if (Environment.GetEnvironmentVariable("GLORIA_SCENARIO_OPTIONS") is { Length: > 0 }
			&& shell.Handler?.MauiContext?.Services.GetService<ScenarioOptionsDialog>() is { } scenarioOptions)
			_ = scenarioOptions.AskAsync();

		if (Environment.GetEnvironmentVariable("GLORIA_CAPTURE") is not { Length: > 0 } path)
			return;

		if (shell.Window is { } window)
		{
			window.Width = 1440;
			window.Height = 1000;
		}

		await Task.Delay(4000);
		if (shell.CurrentPage?.BindingContext is ViewModels.StrategiesViewModel strategies)
		{
			if (int.TryParse(Environment.GetEnvironmentVariable("GLORIA_STRATEGY_PICK"), out var pick) && pick >= 1 && pick <= strategies.Strategies.Count)
				strategies.Strategies[pick - 1].Select.Execute(null);
			if (Environment.GetEnvironmentVariable("GLORIA_STRATEGY_NAME") is { Length: > 0 } nickname)
			{
				strategies.NicknameDraft = nickname;
				strategies.SaveNameCommand.Execute(null);
			}

			if (Environment.GetEnvironmentVariable("GLORIA_STRATEGY_HEAT") is { Length: > 0 } heat)
				strategies.SetHeat(heat switch { "theirs" => ViewModels.HeatMode.Theirs, "off" => ViewModels.HeatMode.Off, _ => ViewModels.HeatMode.Ours });
			if (Environment.GetEnvironmentVariable("GLORIA_STRATEGY_PATHS") is { Length: > 0 })
				strategies.ToggleResponseCommand.Execute(null);
			if (double.TryParse(Environment.GetEnvironmentVariable("GLORIA_STRATEGY_AT"), System.Globalization.CultureInfo.InvariantCulture, out var at))
				strategies.Position = at;
			await Task.Delay(500);
		}

		if (shell.CurrentPage?.BindingContext is ViewModels.HighlightsViewModel highlights
			&& int.TryParse(Environment.GetEnvironmentVariable("GLORIA_HIGHLIGHTS_MARK"), out var mark))
		{
			highlights.MarkFirst(mark);
			await Task.Delay(500);
		}

		if (int.TryParse(Environment.GetEnvironmentVariable("GLORIA_CAPTURE_SCROLL"), out var scroll)
			&& shell.CurrentPage is ContentPage { Content: ScrollView scrollView })
		{
			await scrollView.ScrollToAsync(0, scroll, animated: false);
			await Task.Delay(500);
		}

		VisualElement target = shell.Navigation.ModalStack.LastOrDefault() is { } modal ? modal
			: Environment.GetEnvironmentVariable("GLORIA_CAPTURE_SHELL") is { Length: > 0 } || shell.CurrentPage is null ? shell
			: shell.CurrentPage;
		if (await target.CaptureAsync() is { } shot)
		{
			await using var file = File.Create(path);
			await shot.CopyToAsync(file);
		}
	}
}
