namespace Gloria.ViewModels;

/// <summary>
/// Refreshes a page's view model when the page appears, and on changes elsewhere (an import, another profile) only
/// while it shows. The view models are singletons, so without this every import re-queried every page.
/// </summary>
public sealed class VisibleRefresh(Func<Task> refresh)
{
	private bool _visible;

	public Task AppearAsync()
	{
		_visible = true;
		return refresh();
	}

	public void Disappear() => _visible = false;

	/// <summary>Something the page shows changed. A hidden page picks it up when it appears.</summary>
	public async void Request()
	{
		if (_visible)
			await refresh();
	}
}
