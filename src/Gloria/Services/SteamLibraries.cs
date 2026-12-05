using System.Text.RegularExpressions;

namespace Gloria.Services;

/// <summary>Where Steam keeps its games, and CS2's folders in them.</summary>
public static partial class SteamLibraries
{
	/// <summary>Every Steam library folder: Steam's own, plus those in <c>libraryfolders.vdf</c>.</summary>
	public static IReadOnlyList<string> Find()
	{
#if WINDOWS
		var steam = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
		if (string.IsNullOrEmpty(steam))
			return [];

		var libraries = new List<string> { steam };
		var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
		if (File.Exists(vdf))
		{
			libraries.AddRange(LibraryPath().Matches(File.ReadAllText(vdf)).Select(m => m.Groups[1].Value.Replace(@"\\", @"\")));
		}

		return libraries.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
#else
		return [];
#endif
	}

	/// <summary><c>game\csgo</c> in every library that has CS2 installed.</summary>
	public static IReadOnlyList<string> Cs2GameFolders() => Find()
		.Select(l => Path.Combine(l, "steamapps", "common", "Counter-Strike Global Offensive", "game", "csgo"))
		.Where(Directory.Exists)
		.ToList();

	/// <summary>Whether CS2 is installed in any Steam library.</summary>
	public static bool HasCs2() => Cs2Executable() is not null;

	/// <summary><c>cs2.exe</c> in the first library that has it.</summary>
	public static string? Cs2Executable() => Find()
		.Select(l => Path.Combine(l, "steamapps", "common", "Counter-Strike Global Offensive", "game", "bin", "win64", "cs2.exe"))
		.FirstOrDefault(File.Exists);

	[GeneratedRegex("\"path\"\\s+\"([^\"]+)\"")]
	private static partial Regex LibraryPath();
}
