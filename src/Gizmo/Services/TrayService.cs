using System.Windows;
using Forms = System.Windows.Forms;

namespace Gizmo.Services;

/// <summary>The icon next to the clock.</summary>
public sealed class TrayService : IDisposable
{
    private readonly Forms.NotifyIcon _icon;

    public TrayService(AppHost host, Action open, Action quit)
    {
        using var stream = Application.GetResourceStream(new Uri("Assets/gizmo.ico", UriKind.Relative))!.Stream;
        var mute = new Forms.ToolStripMenuItem("Mute my mic", null, (_, _) => host.ToggleVoiceMute());
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Gizmo", null, (_, _) => open());
        menu.Items.Add(mute);
        menu.Items.Add("Stop all sounds", null, (_, _) => _ = host.Playback.StopEverythingAsync());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit Gizmo", null, (_, _) => quit());
        menu.Opening += (_, _) => mute.Checked = host.Settings.VoiceMuted;
        _icon = new Forms.NotifyIcon { Text = "Gizmo", Icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize), ContextMenuStrip = menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) open(); };
    }

    public void Dispose() { _icon.Visible = false; _icon.Dispose(); }
}
