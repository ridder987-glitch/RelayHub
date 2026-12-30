using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed class Tray : IDisposable
{
    private readonly Form form;
    private readonly NotifyIcon notification;
    private readonly ContextMenuStrip menu = new();
    private readonly Icon windowIcon, smallIcon;
    private FormWindowState previous = FormWindowState.Normal;
    private bool disposed, restoring;

    // Construct, update and dispose on the dashboard's UI thread.
    public Tray(Form form)
    {
        this.form = form;
        windowIcon = Icon.ExtractIcon(Application.ExecutablePath, 0, SystemInformation.IconSize.Width)
                     ?? (Icon)SystemIcons.Application.Clone();
        smallIcon = Icon.ExtractIcon(Application.ExecutablePath, 0, SystemInformation.SmallIconSize.Width)
                    ?? (Icon)windowIcon.Clone();
        form.Icon = windowIcon;

        menu.Items.Add("&Restore", null, (_, _) => Restore());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("&Close dashboard", null, (_, _) =>
        {
            // Keep confirmation dialogs visible and use the normal shutdown checks.
            Restore();
            if (!disposed && form.Enabled && !form.IsDisposed && !form.Disposing) form.Close();
        });
        notification = new NotifyIcon
        {
            Icon = smallIcon,
            Text = "RelayHub",
            ContextMenuStrip = menu
        };
        notification.MouseDoubleClick += OnDoubleClick;
        form.Resize += OnResize;
        if (form.WindowState == FormWindowState.Maximized) previous = form.WindowState;
    }

    public void SetStatus(string status)
    {
        if (disposed) return;
        string text = "RelayHub";
        if (!string.IsNullOrWhiteSpace(status))
            text += " · " + status.ReplaceLineEndings(" ").Trim();
        if (text.Length > 127) text = text[..126] + "…";
        if (notification.Text != text) notification.Text = text;
    }

    private void OnResize(object? sender, EventArgs e)
    {
        if (disposed || restoring || form.Disposing || form.IsDisposed) return;
        if (form.WindowState != FormWindowState.Minimized)
        {
            previous = form.WindowState;
            return;
        }
        if (!form.Visible) return;
        notification.Visible = true;
        form.Hide();
    }

    private void OnDoubleClick(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) Restore();
    }

    public void Restore()
    {
        if (disposed || form.Disposing || form.IsDisposed) return;
        restoring = true;
        try
        {
            var target = previous;
            if (!form.Visible) form.Show();
            if (form.WindowState != target) form.WindowState = target;
            form.Activate();
            notification.Visible = false;
        }
        finally { restoring = false; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        form.Resize -= OnResize;
        notification.MouseDoubleClick -= OnDoubleClick;
        notification.Visible = false;
        notification.Dispose();
        menu.Dispose();
        smallIcon.Dispose();
        windowIcon.Dispose();
    }
}

