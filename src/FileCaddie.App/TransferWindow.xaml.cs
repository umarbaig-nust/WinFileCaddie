using System.ComponentModel;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace FileCaddie.App;

public partial class TransferWindow : Window
{
    public TransferWindow(Window owner, TransferViewModel viewModel)
    {
        InitializeComponent();
        TitleBar.FollowTheme(this);
        Owner = owner;
        DataContext = ViewModel = viewModel;
        viewModel.PropertyChanged += OnViewModelChanged;
        PreviewKeyDown += (_, e) =>
        {
            // Not Button.IsCancel, which would close the window without asking the job to stop.
            if (e.Key == Key.Escape && e.OriginalSource is not ComboBox { IsDropDownOpen: true } and not ComboBoxItem)
            {
                e.Handled = true;
                Close();
            }
        };
        Loaded += OnLoaded;
    }

    public TransferViewModel ViewModel { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        CancelButton.Focus();
        if (!await ViewModel.PrepareAsync() && IsVisible)
        {
            Close();
        }
    }

    private async void OnStart(object sender, RoutedEventArgs e) => await ViewModel.StartAsync();

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (ViewModel.IsBusy)
        {
            ViewModel.Cancel();
            // Stay open while running, to show which files were done.
            e.Cancel = ViewModel.IsRunning;
        }

        base.OnClosing(e);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != "")
        {
            return;
        }

        // The stage changed: tell screen readers, and keep the focus on a visible button.
        Dispatcher.InvokeAsync(
            () =>
            {
                UIElementAutomationPeer.CreatePeerForElement(HeadingText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                var button = ViewModel.IsDone ? CloseButton : ViewModel is { IsPreview: true, CanStart: true } ? StartButton : CancelButton;
                button.Focus();
            },
            DispatcherPriority.Loaded);
    }
}
