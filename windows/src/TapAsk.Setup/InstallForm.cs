using System.ComponentModel;

namespace TapAsk.Setup;

internal sealed class InstallForm : Form
{
    private readonly TextBox directory = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right, AccessibleName = "安装目录" };
    private readonly Button browse = new() { Text = "浏览…", AutoSize = true };
    private readonly Button install = new() { Text = "安装", AutoSize = true };
    private readonly Button cancel = new() { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
    private readonly Label status = new() { AutoSize = true, Dock = DockStyle.Fill, AccessibleRole = AccessibleRole.StatusBar };
    private readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Style = ProgressBarStyle.Marquee, Visible = false };
    private readonly Func<string, Task> performInstall;
    private bool busy;
    public bool Installed { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal string DirectoryText { get => directory.Text; set => directory.Text = value; }

    public InstallForm(string initialDirectory, bool alreadyInstalled, Func<string, Task> performInstall)
    {
        SuspendLayout();
        this.performInstall = performInstall;
        Text = "安装 TapAsk";
        Font = SystemFonts.MessageBoxFont;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimumSize = new Size(580, 0);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MinimizeBox = MaximizeBox = false;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Padding = new Padding(24);
        directory.Text = initialDirectory;
        directory.ReadOnly = alreadyInstalled;
        browse.Enabled = !alreadyInstalled;
        if (alreadyInstalled) install.Text = "更新安装";

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 6 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var title = new Label { Text = alreadyInstalled ? "更新 TapAsk" : "选择安装目录", AutoSize = true,
            Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold), Margin = new Padding(0, 0, 0, 14) };
        layout.Controls.Add(title, 0, 0); layout.SetColumnSpan(title, 2);
        var instruction = new Label { Text = alreadyInstalled ? "更新将沿用当前目录，网页登录和偏好会保留。" : "可使用默认位置，也可以选择其他本地文件夹。",
            AutoSize = true, MaximumSize = new Size(520, 0), Margin = new Padding(0, 0, 0, 12) };
        layout.Controls.Add(instruction, 0, 1); layout.SetColumnSpan(instruction, 2);
        layout.Controls.Add(directory, 0, 2); layout.Controls.Add(browse, 1, 2);
        status.Margin = new Padding(0, 12, 0, 12);
        status.MaximumSize = new Size(520, 0);
        layout.Controls.Add(status, 0, 3); layout.SetColumnSpan(status, 2);
        layout.Controls.Add(progress, 0, 4); layout.SetColumnSpan(progress, 2);
        var buttons = new FlowLayoutPanel { Anchor = AnchorStyles.Right, AutoSize = true,
            WrapContents = false, FlowDirection = FlowDirection.RightToLeft,
            Margin = new Padding(0, 16, 0, 0) };
        buttons.Controls.AddRange([cancel, install]);
        layout.Controls.Add(buttons, 0, 5); layout.SetColumnSpan(buttons, 2);
        Controls.Add(layout);
        AcceptButton = install;
        CancelButton = cancel;
        cancel.Click += (_, _) => Close();
        browse.Click += (_, _) =>
        {
            using var picker = new FolderBrowserDialog { Description = "选择 TapAsk 安装目录",
                SelectedPath = directory.Text };
            if (picker.ShowDialog(this) == DialogResult.OK) directory.Text = picker.SelectedPath;
        };
        install.Click += async (_, _) => await InstallAsync();
        FormClosing += (_, e) => { if (busy) e.Cancel = true; };
        ResumeLayout();
    }

    private async Task InstallAsync()
    {
        busy = true;
        install.Enabled = cancel.Enabled = browse.Enabled = directory.Enabled = false;
        progress.Visible = true;
        status.Text = "正在安装，请稍候…";
        try
        {
            await performInstall(directory.Text);
            Installed = true;
            busy = false;
            Close();
        }
        catch (Exception ex) when (Installer.IsExpectedFailure(ex))
        {
            status.Text = ex.Message;
        }
        finally
        {
            busy = false;
            if (!IsDisposed)
            {
                progress.Visible = false;
                install.Enabled = cancel.Enabled = directory.Enabled = true;
                browse.Enabled = !directory.ReadOnly;
            }
        }
    }
}
