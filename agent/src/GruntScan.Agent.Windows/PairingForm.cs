using GruntScan.Agent.Pairing;

namespace GruntScan.Agent.Windows;

/// <summary>
/// The code a site asks for. The person types it on the site only if they started this —
/// a page that started pairing on its own gets nothing.
/// </summary>
internal sealed class PairingForm : Form
{
    private readonly PairingRequest _request;
    private readonly Action _cancel;
    private readonly Label _countdown = new() { AutoSize = true, ForeColor = SystemColors.GrayText };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private bool _ended;

    public PairingForm(PairingRequest request, Action cancel)
    {
        _request = request;
        _cancel = cancel;

        Text = $"{AgentInfo.Name} — підключення сайту";
        Icon = AppIcon.Window;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        TopMost = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);
        Font = new Font("Segoe UI", 10f);

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label
        {
            AutoSize = true,
            MaximumSize = new Size(420, 0),
            Text = "Сайт хоче підключитися до сканера на цьому комп'ютері:",
        });
        layout.Controls.Add(new Label
        {
            AutoSize = true,
            MaximumSize = new Size(420, 0),
            Font = new Font(Font, FontStyle.Bold),
            Text = request.Origin,
            Margin = new Padding(0, 4, 0, 12),
        });
        layout.Controls.Add(new Label { AutoSize = true, Text = "Якщо це ви — введіть на сайті код:" });
        layout.Controls.Add(new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI", 28f, FontStyle.Bold),
            Text = $"{request.Code.Substring(0, 3)} {request.Code.Substring(3)}",
            Margin = new Padding(0, 8, 0, 8),
        });
        layout.Controls.Add(new Label
        {
            AutoSize = true,
            MaximumSize = new Size(420, 0),
            Text = "Не повідомляйте код нікому. Якщо ви не відкривали цей сайт — натисніть «Скасувати».",
        });
        layout.Controls.Add(_countdown);
        var cancelButton = new Button { Text = "Скасувати", AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(0, 12, 0, 0) };
        cancelButton.Click += (_, _) => Close();
        layout.Controls.Add(cancelButton);
        Controls.Add(layout);
        CancelButton = cancelButton;

        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Tick();
    }

    /// <summary>The pairing ended on the agent's side (confirmed, expired, replaced).</summary>
    public void End()
    {
        _ended = true;
        Close();
    }

    private void Tick()
    {
        var left = _request.ExpiresAt - DateTimeOffset.UtcNow;
        if (left <= TimeSpan.Zero)
        {
            End();
            return;
        }
        _countdown.Text = $"Код дійсний ще {left:m\\:ss}";
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _timer.Dispose();
        if (!_ended)
            _cancel();
        base.OnFormClosed(e);
    }
}
