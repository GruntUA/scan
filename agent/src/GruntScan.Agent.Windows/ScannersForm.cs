using GruntScan.Agent.Scanning;

namespace GruntScan.Agent.Windows;

/// <summary>
/// What the agent sees through each driver, errors included — for the person or IT to find out
/// why the site shows "Сканерів не знайдено" without going through the site.
/// </summary>
internal sealed class ScannersForm : Form
{
    /// <summary>Network (eSCL) scanners answer mDNS slowly: search longer than the site's first look.</summary>
    private static readonly TimeSpan SearchTime = TimeSpan.FromSeconds(15);

    private readonly AgentServer _server;
    private readonly ListView _list = new()
    {
        View = View.Details,
        FullRowSelect = true,
        MultiSelect = false,
        Dock = DockStyle.Fill,
        HeaderStyle = ColumnHeaderStyle.Nonclickable,
    };
    private readonly Label _status = new() { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 0, 0, 8) };
    private readonly Button _search = new() { Text = "Шукати ще раз", AutoSize = true };
    private CancellationTokenSource? _cancel;

    public ScannersForm(AgentServer server)
    {
        _server = server;
        Text = $"{AgentInfo.Name} — сканери";
        Icon = AppIcon.Window;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(640, 400);
        MinimizeBox = false;
        Font = new Font("Segoe UI", 10f);
        Padding = new Padding(12);

        _list.Columns.Add("Спосіб", 200);
        _list.Columns.Add("Сканер або помилка", 400);

        var hint = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Bottom,
            MaximumSize = new Size(600, 0),
            ForeColor = SystemColors.GrayText,
            Padding = new Padding(0, 8, 0, 0),
            Text = "USB-сканера немає в списку — встановіть драйвер від виробника (WIA або TWAIN). " +
                "Мережевий МФУ знаходиться сам, якщо він у тій самій мережі й підтримує eSCL (AirScan); " +
                "інакше під'єднайте його по USB.",
        };

        var close = new Button { Text = "Закрити", AutoSize = true };
        close.Click += (_, _) => Close();
        _search.Click += async (_, _) => await Search();
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(0, 8, 0, 0),
        };
        buttons.Controls.Add(close);
        buttons.Controls.Add(_search);

        // Dock order: the last added fills what the others leave.
        Controls.Add(_list);
        Controls.Add(_status);
        Controls.Add(hint);
        Controls.Add(buttons);
        CancelButton = close;

        Shown += async (_, _) => await Search();
    }

    private async Task Search()
    {
        _cancel?.Cancel();
        var cancel = _cancel = new CancellationTokenSource();
        _search.Enabled = false;
        _status.Text = $"Пошук сканерів… (до {SearchTime.TotalSeconds:0} с)";
        _list.Items.Clear();
        try
        {
            var reports = await _server.Scanner.Diagnose(cancel.Token, SearchTime);
            if (IsDisposed)
                return;
            Fill(reports);
            var count = reports.Sum(r => r.Devices.Count);
            _status.Text = count == 0 ? "Сканерів не знайдено." : $"Знайдено сканерів: {count}.";
        }
        catch (OperationCanceledException)
        {
            // The window was closed or the search restarted.
        }
        finally
        {
            if (!IsDisposed && ReferenceEquals(cancel, _cancel))
                _search.Enabled = true;
        }
    }

    private void Fill(IReadOnlyList<DriverReport> reports)
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var report in reports)
        {
            var way = WayName(report.Driver);
            if (report.Error is not null)
                _list.Items.Add(new ListViewItem([way, $"Помилка: {report.Error}"]) { ForeColor = Color.Firebrick });
            else if (report.Devices.Count == 0)
                _list.Items.Add(new ListViewItem([way, "нічого не знайдено"]) { ForeColor = SystemColors.GrayText });
            else
                foreach (var device in report.Devices)
                    _list.Items.Add(new ListViewItem([way, device.Name]));
        }
        _list.EndUpdate();
    }

    private static string WayName(string driver) => driver switch
    {
        "wia" => "WIA (USB)",
        "twain" => "TWAIN (USB, 32-біт)",
        "escl" => "Мережа (eSCL / AirScan)",
        _ => driver.ToUpperInvariant(),
    };

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _cancel?.Cancel();
        base.OnFormClosed(e);
    }
}
