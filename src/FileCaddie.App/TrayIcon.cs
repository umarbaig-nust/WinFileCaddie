using System.Windows;
using FileCaddie.App.Resources;
using Forms = System.Windows.Forms;

namespace FileCaddie.App;

internal sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;

    public TrayIcon(Action open, Action exit)
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(Strings.TrayOpen, null, (_, _) => open());
        menu.Items.Add(Strings.TrayExit, null, (_, _) => exit());

        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Resources/FileCaddie.ico")).Stream;
        _icon = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize),
            Text = Strings.AppName,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                open();
            }
        };
        _icon.BalloonTipClicked += (_, _) => open();
    }

    public void Notify(string text) => _icon.ShowBalloonTip(5000, Strings.AppName, text, Forms.ToolTipIcon.None);

    public void Dispose()
    {
        // Without this the icon stays visible until the mouse passes over it.
        _icon.Visible = false;
        _icon.Dispose();
    }
}
