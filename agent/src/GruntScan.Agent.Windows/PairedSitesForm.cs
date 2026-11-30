namespace GruntScan.Agent.Windows;

/// <summary>Sites with access to the scanner; "Від'єднати" revokes a site's token.</summary>
internal sealed class PairedSitesForm : Form
{
    private readonly AgentServer _server;
    private readonly ListView _list = new()
    {
        View = View.Details,
        FullRowSelect = true,
        MultiSelect = false,
        Dock = DockStyle.Fill,
        HeaderStyle = ColumnHeaderStyle.Nonclickable,
    };
    private readonly Button _forget = new() { Text = "Від'єднати", AutoSize = true, Enabled = false };

    public PairedSitesForm(AgentServer server)
    {
        _server = server;
        Text = $"{AgentInfo.Name} — підключені сайти";
        Icon = AppIcon.Window;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(560, 320);
        MinimizeBox = false;
        Font = new Font("Segoe UI", 10f);
        Padding = new Padding(12);

        _list.Columns.Add("Сайт", 340);
        _list.Columns.Add("Підключено", 160);
        _list.SelectedIndexChanged += (_, _) => _forget.Enabled = _list.SelectedItems.Count > 0;

        var close = new Button { Text = "Закрити", AutoSize = true };
        close.Click += (_, _) => Close();
        _forget.Click += (_, _) => Forget();
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(0, 8, 0, 0),
        };
        buttons.Controls.Add(close);
        buttons.Controls.Add(_forget);

        Controls.Add(_list);
        Controls.Add(buttons);
        CancelButton = close;

        _server.Origins.Changed += OnChanged;
        Refill();
    }

    private void OnChanged()
    {
        if (IsHandleCreated)
            BeginInvoke(new Action(Refill));
    }

    private void Refill()
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var site in _server.Origins.List().OrderBy(o => o.Origin))
            _list.Items.Add(new ListViewItem([site.Origin, site.PairedAt.ToLocalTime().ToString("g")]) { Tag = site.Origin });
        _list.EndUpdate();
        _forget.Enabled = false;
    }

    private void Forget()
    {
        if (_list.SelectedItems.Count == 0 || _list.SelectedItems[0].Tag is not string origin)
            return;
        var answer = MessageBox.Show(
            $"Від'єднати {origin}? Щоб сканувати з цього сайту знову, його доведеться підключити ще раз.",
            Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (answer != DialogResult.OK)
            return;
        _server.Jobs.DeleteAll(origin);
        _server.Origins.Forget(origin);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _server.Origins.Changed -= OnChanged;
        base.OnFormClosed(e);
    }
}
