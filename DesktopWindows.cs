namespace CtrlSSaveAssistant;

internal abstract class PassiveWindow : Form
{
    protected PassiveWindow()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Font = new Font("Microsoft YaHei UI", 9);
        AutoScaleMode = AutoScaleMode.Dpi;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            const int ToolWindow = 0x80;
            const int NoActivate = 0x08000000;
            var parameters = base.CreateParams;
            parameters.ExStyle |= ToolWindow | NoActivate;
            return parameters;
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x21)
        {
            message.Result = 3; // MA_NOACTIVATE
            return;
        }
        base.WndProc(ref message);
    }
}

internal abstract class ReviewDialog : Form
{
    protected TableLayoutPanel LayoutPanel { get; }
    protected FlowLayoutPanel Buttons { get; }

    protected ReviewDialog(string caption, string message, Size size)
    {
        Text = caption;
        Font = new Font("Microsoft YaHei UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = size;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        TopMost = true;
        StartPosition = FormStartPosition.CenterScreen;
        LayoutPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(18),
            RowCount = 3,
            ColumnCount = 1
        };
        LayoutPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        LayoutPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        LayoutPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        LayoutPanel.Controls.Add(new Label
        {
            Text = message,
            AutoSize = true,
            MaximumSize = new Size(size.Width - 44, 0),
            Margin = new Padding(0, 0, 0, 12)
        }, 0, 0);
        Buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = false,
            Margin = Padding.Empty
        };
        LayoutPanel.Controls.Add(Buttons, 0, 2);
        Controls.Add(LayoutPanel);
    }

    protected Button AddButton(string label, DialogResult result)
    {
        var button = new RoundedButton()
        {
            Text = label, AutoSize = true, Height = 34,
            MinimumSize = new Size(80, 34), DialogResult = result, Padding = new Padding(6, 0, 6, 0)
        };
        Buttons.Controls.Add(button);
        return button;
    }
}

internal sealed class CloseReview : ReviewDialog
{
    private readonly System.Windows.Forms.Timer _timeout = new() { Interval = 90_000 };

    internal CloseReview(string name, int pid) : base("已拦截关闭请求",
        $"脚本通过助手请求关闭 {name}（PID {pid}）。\n请先检查并保存工程。", new Size(530, 148))
    {
        var cancel = AddButton("取消关闭", DialogResult.Cancel);
        CancelButton = cancel;
        AddButton("切到软件保存", DialogResult.Retry);
        AddButton("确认已保存，正常退出", DialogResult.OK);
        Shown += (_, _) =>
        {
            cancel.Focus();
            _timeout.Start();
        };
        _timeout.Tick += (_, _) => DialogResult = DialogResult.Cancel;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _timeout.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed class ShutdownReview : ReviewDialog
{
    internal ShutdownReview(IReadOnlyList<ProcessEntry> processes, bool startShutdown, Action<ProcessEntry> save)
        : base(startShutdown ? "保存后关机" : "关机前检查",
            processes.Count == 0 ? "名单中没有正在运行的待处理窗口。" :
                "请逐项检查工程窗口并保存。如果 Windows 正在显示关机界面，可选择取消后返回这里。",
            new Size(550, 280))
    {
        var list = new ListBox { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 12) };
        foreach (var process in processes)
            list.Items.Add($"{process.Name}  ·  PID {process.Pid}");
        LayoutPanel.Controls.Add(list, 0, 1);

        var cancel = AddButton("返回", DialogResult.Cancel);
        CancelButton = cancel;
        var choose = AddButton("向所选软件发送 Ctrl+S", DialogResult.None);
        choose.Enabled = processes.Count != 0;
        choose.Click += (_, _) =>
        {
            int index = list.SelectedIndex;
            if (index >= 0)
                save(processes[index]);
        };
        if (processes.Count != 0)
            list.SelectedIndex = 0;
        AddButton(startShutdown ? "我已处理，正常关机" : "我已处理，放行一次", DialogResult.OK);
        Shown += (_, _) => cancel.Focus();
    }
}
