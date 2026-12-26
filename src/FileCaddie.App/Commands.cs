using System.Windows.Input;

namespace FileCaddie.App;

public static class Commands
{
    public static RoutedCommand NewBasket { get; } = Create(nameof(NewBasket), Key.N, ModifierKeys.Control);
    public static RoutedCommand RenameBasket { get; } = Create(nameof(RenameBasket), Key.F2);
    public static RoutedCommand DeleteBasket { get; } = Create(nameof(DeleteBasket));
    public static RoutedCommand AddFiles { get; } = Create(nameof(AddFiles), Key.O, ModifierKeys.Control);
    public static RoutedCommand AddFolders { get; } = Create(nameof(AddFolders), Key.O, ModifierKeys.Control | ModifierKeys.Shift);
    public static RoutedCommand RemoveItems { get; } = Create(nameof(RemoveItems));
    public static RoutedCommand CheckAgain { get; } = Create(nameof(CheckAgain), Key.F5);
    public static RoutedCommand CopyTo { get; } = Create(nameof(CopyTo));
    public static RoutedCommand MoveTo { get; } = Create(nameof(MoveTo));

    public static RoutedCommand Zip { get; } = Create(nameof(Zip));
    public static RoutedCommand UndoMove { get; } = Create(nameof(UndoMove));

    private static RoutedCommand Create(string name, Key key = Key.None, ModifierKeys modifiers = ModifierKeys.None) =>
        new(name, typeof(Commands), key == Key.None ? [] : [new KeyGesture(key, modifiers)]);
}
