namespace HarvestThis.Tray;

/// <summary>
/// An invisible, never-shown window that parents the hidden WebView2 controllers and marshals
/// calls onto the UI thread. It's not in the taskbar or Alt+Tab.
/// </summary>
internal sealed class BrowserHostForm : Form
{
    public BrowserHostForm()
    {
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(-32000, -32000);
        Size = new Size(1, 1);
        _ = Handle; // create the window handle now, on the UI thread, without showing it
    }

    protected override CreateParams CreateParams
    {
        get
        {
            const int WS_EX_TOOLWINDOW = 0x00000080; // keep it out of Alt+Tab
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    protected override void SetVisibleCore(bool value) => base.SetVisibleCore(false);
}
