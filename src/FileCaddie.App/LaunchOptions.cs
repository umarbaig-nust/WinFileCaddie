using System.IO;
using System.Windows;
using FileCaddie.Core.Storage;

namespace FileCaddie.App;

/// <param name="Paths">Files and folders to add, as passed by the "Send to" menu.</param>
/// <param name="Exit">Asks the running instance to exit. Used by the installer.</param>
/// <param name="DataFolder">Another folder for the database, with its own running instance. For development.</param>
/// <param name="Theme">Overrides the Windows light or dark setting. For development.</param>
internal sealed record LaunchOptions(string[] Paths, bool Exit, string DataFolder, ThemeMode? Theme)
{
    private const string ExitOption = "--exit";
    private const string DataOption = "--data-folder=";
    private const string ThemeOption = "--theme=";

    /// <summary>Tells the instances of different data folders apart. Empty for the normal one.</summary>
    public string Scope => string.Equals(DataFolder, BasketStore.DefaultFolder, StringComparison.OrdinalIgnoreCase)
        ? ""
        : "-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(DataFolder.ToUpperInvariant())))[..16];

    public static LaunchOptions Parse(string[] arguments)
    {
        var paths = new List<string>();
        var dataFolder = BasketStore.DefaultFolder;
        ThemeMode? theme = null;
        var exit = false;
        foreach (var argument in arguments)
        {
            if (argument.StartsWith(DataOption, StringComparison.Ordinal))
            {
                dataFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(argument[DataOption.Length..]));
            }
            else if (argument.StartsWith(ThemeOption, StringComparison.Ordinal))
            {
                theme = argument[ThemeOption.Length..] == "dark" ? ThemeMode.Dark : ThemeMode.Light;
            }
            else if (argument == ExitOption)
            {
                exit = true;
            }
            else if (!string.IsNullOrWhiteSpace(argument))
            {
                paths.Add(Path.GetFullPath(argument));
            }
        }

        return new([.. paths], exit, dataFolder, theme);
    }
}
