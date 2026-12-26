using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using FileCaddie.App.Resources;
using FileCaddie.Core.Transfer;
using Microsoft.Win32;

namespace FileCaddie.App;

public partial class MainWindow : Window
{
    public MainWindow(MainViewModel viewModel)
    {
        // Set first: buttons ask whether their command can run while the XAML is still loading.
        ViewModel = viewModel;
        InitializeComponent();
        TitleBar.FollowTheme(this);
        DataContext = viewModel;
        SendToBox.IsChecked = SendToShortcut.Exists;
        // By itself WPF only re-checks commands after mouse or keyboard input, not when files arrive from outside.
        viewModel.PropertyChanged += (_, _) => CommandManager.InvalidateRequerySuggested();
        Loaded += (_, _) => BasketList.Focus();
    }

    public MainViewModel ViewModel { get; }

    private IEnumerable<ItemViewModel> SelectedItems => ItemList.SelectedItems.Cast<ItemViewModel>();

    private void NeedsBasket(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = ViewModel.SelectedBasket is not null;

    private void NeedsItems(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = !ViewModel.IsEmpty;

    private void NeedsMoveToUndo(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = ViewModel.CanUndo;

    private void NeedsSelectedItems(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = ItemList?.SelectedItems.Count > 0;

    private void NeedsFilesOnClipboard(object sender, CanExecuteRoutedEventArgs e)
    {
        try
        {
            e.CanExecute = Clipboard.ContainsFileDropList();
        }
        catch (ExternalException)
        {
            // Another program has the clipboard open right now.
        }
    }

    private void OnNewBasket(object sender, ExecutedRoutedEventArgs e) =>
        new NameDialog(this, Strings.NewBasketTitle, "", ViewModel.CreateBasket).ShowDialog();

    private void OnRenameBasket(object sender, ExecutedRoutedEventArgs e)
    {
        var basket = ViewModel.SelectedBasket!;
        new NameDialog(this, Strings.RenameBasketTitle, basket.Name, name => ViewModel.RenameBasket(basket, name)).ShowDialog();
    }

    private void OnDeleteBasket(object sender, ExecutedRoutedEventArgs e)
    {
        var basket = ViewModel.SelectedBasket!;
        var answer = MessageBox.Show(
            this, string.Format(Strings.DeleteBasketQuestion, basket.Name), Strings.AppName,
            MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.OK)
        {
            ViewModel.DeleteBasket(basket);
        }
    }

    private async void OnAddFiles(object sender, ExecutedRoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = Strings.ChooseFiles, Multiselect = true, DereferenceLinks = false };
        if (dialog.ShowDialog(this) == true)
        {
            await ViewModel.AddPathsAsync(dialog.FileNames);
        }
    }

    private async void OnAddFolders(object sender, ExecutedRoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Strings.ChooseFolders, Multiselect = true };
        if (dialog.ShowDialog(this) == true)
        {
            await ViewModel.AddPathsAsync(dialog.FolderNames);
        }
    }

    private async void OnPaste(object sender, ExecutedRoutedEventArgs e) =>
        await ViewModel.AddPathsAsync([.. Clipboard.GetFileDropList().Cast<string>()]);

    private async void OnRemoveItems(object sender, ExecutedRoutedEventArgs e) =>
        await ViewModel.RemoveItemsAsync([.. SelectedItems]);

    private async void OnCheckAgain(object sender, ExecutedRoutedEventArgs e) => await ViewModel.RefreshAsync();

    private void OnCopyTo(object sender, ExecutedRoutedEventArgs e) => Transfer(TransferMode.Copy, Strings.ChooseCopyDestination);

    private void OnMoveTo(object sender, ExecutedRoutedEventArgs e) => Transfer(TransferMode.Move, Strings.ChooseMoveDestination);

    private void Transfer(TransferMode mode, string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        if (dialog.ShowDialog(this) == true)
        {
            RunJob(new TransferJob(ViewModel.Runner, ViewModel.SelectedBasket!.Id, dialog.FolderName, mode));
        }
    }

    private void OnZip(object sender, ExecutedRoutedEventArgs e)
    {
        var basket = ViewModel.SelectedBasket!;
        var dialog = new SaveFileDialog
        {
            Title = Strings.ChooseZip,
            Filter = Strings.ZipFilter + "|*.zip",
            FileName = string.Join("_", basket.Name.Split(Path.GetInvalidFileNameChars())) + ".zip",
        };
        if (dialog.ShowDialog(this) == true)
        {
            // The dialog has already asked before choosing an existing archive.
            RunJob(new ZipJob(ViewModel.Runner, basket.Id, dialog.FileName, File.Exists(dialog.FileName)));
        }
    }

    private void OnUndoMove(object sender, ExecutedRoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            this, Strings.UndoQuestion, Strings.UndoTitle, MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.OK)
        {
            RunJob(new UndoJob(ViewModel.Runner));
        }
    }

    private async void RunJob(IJob job)
    {
        new TransferWindow(this, new TransferViewModel(job)).ShowDialog();
        await ViewModel.RefreshAsync();
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        // Never "move": Explorer would delete the originals after the drop.
        e.Effects = !e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.None
            : e.AllowedEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy
            : e.AllowedEffects & DragDropEffects.Link;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        OnDragOver(sender, e);
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            // Dropping on a basket in the list adds to that basket.
            var row = ItemsControl.ContainerFromElement(BasketList, (DependencyObject)e.OriginalSource) as ListBoxItem;
            await ViewModel.AddPathsAsync(paths, row?.DataContext as BasketViewModel);
        }
    }

    // Not the Click event, which screen readers do not raise when they toggle a check box.
    private void OnSendToChanged(object sender, RoutedEventArgs e)
    {
        if (SendToBox.IsChecked == SendToShortcut.Exists)
        {
            return;
        }

        try
        {
            if (SendToBox.IsChecked == true)
            {
                SendToShortcut.Create();
            }
            else
            {
                SendToShortcut.Remove();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, string.Format(Strings.SendToFailed, ex.Message), Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Error);
        }

        SendToBox.IsChecked = SendToShortcut.Exists;
    }

    private void OnStatusUpdated(object? sender, DataTransferEventArgs e) =>
        UIElementAutomationPeer.FromElement(StatusText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
}
