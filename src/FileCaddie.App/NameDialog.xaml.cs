using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using FileCaddie.App.Resources;
using FileCaddie.Core.Storage;

namespace FileCaddie.App;

/// <summary>Asks for a basket name and stays open while the name is already taken.</summary>
public partial class NameDialog : Window
{
    private readonly Action<string> _apply;

    public NameDialog(Window owner, string title, string name, Action<string> apply)
    {
        InitializeComponent();
        TitleBar.FollowTheme(this);
        Owner = owner;
        Title = title;
        _apply = apply;
        NameBox.Text = name;
        NameBox.SelectAll();
        OkButton.IsEnabled = name.Length > 0;
    }

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        OkButton.IsEnabled = !string.IsNullOrWhiteSpace(NameBox.Text);
        ErrorText.Text = "";
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        try
        {
            _apply(NameBox.Text);
            DialogResult = true;
        }
        catch (BasketNameTakenException)
        {
            ErrorText.Text = Strings.BasketNameTaken;
            UIElementAutomationPeer.CreatePeerForElement(ErrorText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            NameBox.Focus();
        }
    }
}
