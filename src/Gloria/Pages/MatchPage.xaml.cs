using Gloria.Services;
using Gloria.ViewModels;

namespace Gloria.Pages;

public partial class MatchPage : ContentPage
{
	private readonly MatchViewModel _viewModel;
	private readonly ProfileState _profiles;
	private bool _appeared;

	public MatchPage(MatchViewModel viewModel, ProfileState profiles)
	{
		_viewModel = viewModel;
		_profiles = profiles;
		InitializeComponent();
		BindingContext = viewModel;
		viewModel.Replay.Redraw += (_, _) => RoundMapView.Invalidate();
	}

	protected override async void OnAppearing()
	{
		base.OnAppearing();
		_profiles.CurrentChanged += OnProfileChanged;
		// The first time, the query attributes load the match; after that, flags may have changed meanwhile.
		if (_appeared)
			await _viewModel.ReloadAsync();
		_appeared = true;
	}

	protected override void OnDisappearing()
	{
		base.OnDisappearing();
		_profiles.CurrentChanged -= OnProfileChanged;
		_viewModel.Replay.Stop();
	}

	/// <summary>This match was shown for the previous profile, who may not even be in the new one's matches.</summary>
	private async void OnProfileChanged(object? sender, EventArgs e) => await Shell.Current.GoToAsync("//matches");
}
