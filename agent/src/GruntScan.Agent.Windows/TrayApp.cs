using System.Net.Sockets;
using GruntScan.Agent.Config;
using GruntScan.Agent.Pairing;
using GruntScan.Agent.Scanning;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using NAPS2.Images.Gdi;
using NAPS2.Scan;

namespace GruntScan.Agent.Windows;

/// <summary>Tray icon + the agent server. Pairing codes pop up in their own window.</summary>
internal sealed class TrayApp : ApplicationContext
{
    private readonly AgentServer _server;
    // Hidden window: marshals agent events to the UI thread and owns the driver's dialogs.
    private readonly Form _owner;
    private readonly IntPtr _ownerHandle;
    private readonly NotifyIcon _icon;
    private readonly Dictionary<string, PairingForm> _pairingForms = [];
    private PairedSitesForm? _sitesForm;
    private ScannersForm? _scannersForm;
    private bool _exiting;

    private TrayApp(Func<Func<IntPtr>, AgentServer> createServer)
    {
        _owner = new Form { ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, Opacity = 0 };
        _ownerHandle = _owner.Handle;
        // WM_CLOSE to the hidden window: the installer closing the agent before an upgrade or removal.
        _owner.FormClosed += (_, _) => Exit();
        _server = createServer(() => _ownerHandle);

        _icon = new NotifyIcon
        {
            Icon = AppIcon.Tray,
            Text = AgentInfo.Name,
            Visible = true,
            ContextMenuStrip = BuildMenu(),
        };
        _icon.DoubleClick += (_, _) => ShowSites();

        _server.Pairing.Started += r => _owner.BeginInvoke(new Action(() => ShowPairing(r)));
        _server.Pairing.Ended += (r, end) => _owner.BeginInvoke(new Action(() => EndPairing(r, end)));
    }

    public static TrayApp? TryStart(JsonFileConfigStore store)
    {
        TrayApp? tray = null;
        try
        {
            tray = new TrayApp(dialogParent => AgentServer.Create(new AgentServerOptions
            {
                ConfigStore = store,
                Scanner = new ScannerOptions
                {
                    ImageContext = new GdiImageContext(),
                    ConfigureContext = context => context.SetUpWin32Worker(),
                    DialogParent = dialogParent,
                },
                LoggerFactory = new SimpleLoggerFactory(LogLevel.Warning, WriteEventLog),
            }));
            tray._server.StartAsync().GetAwaiter().GetResult();
            return tray;
        }
        catch (Exception e) when (e is IOException or SocketException)
        {
            var port = tray?._server.Port ?? AgentConfig.DefaultPort;
            MessageBox.Show(
                $"Не вдалося відкрити порт {port}: його вже зайняла інша програма " +
                $"(можливо, агент іншого користувача цього комп'ютера).\n\n{e.Message}",
                AgentInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            tray?.Dispose();
            return null;
        }
    }

    /// <summary>
    /// Warnings into the Application log under the ".NET Runtime" source: it exists on every
    /// Windows, and a new source would need admin rights to register.
    /// </summary>
    private static void WriteEventLog(LogLevel level, string category, string message, Exception? error)
    {
        try
        {
            var text = $"{AgentInfo.Name} {AgentInfo.Version} — {category}\n{message}";
            if (error is not null)
                text += $"\n\n{error}";
            EventLog.WriteEntry(".NET Runtime", text,
                level >= LogLevel.Error ? EventLogEntryType.Error : EventLogEntryType.Warning, 1000);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            // No Event Log access: nothing else to tell.
        }
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem($"{AgentInfo.Name} {AgentInfo.Version}") { Enabled = false });
        menu.Items.Add(new ToolStripMenuItem($"Порт {_server.Port}") { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Підключені сайти…", null, (_, _) => ShowSites());
        menu.Items.Add("Перевірити сканери…", null, (_, _) => ShowScanners());
        var autostart = new ToolStripMenuItem("Запускати разом з Windows") { CheckOnClick = true };
        menu.Opening += (_, _) =>
        {
            var managed = Autostart.IsManaged;
            autostart.Enabled = !managed;
            autostart.Text = managed ? "Запускається разом з Windows (налаштовано адміністратором)" : "Запускати разом з Windows";
            autostart.Checked = Autostart.IsEnabled;
        };
        autostart.CheckedChanged += (_, _) =>
        {
            if (autostart.Checked == Autostart.IsEnabled)
                return;
            if (autostart.Checked)
                Autostart.Enable();
            else
                Autostart.Disable();
        };
        menu.Items.Add(autostart);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Вийти", null, (_, _) => Exit());
        return menu;
    }

    private void ShowPairing(PairingRequest request)
    {
        var form = new PairingForm(request, () => _server.Pairing.Cancel(request.Id));
        _pairingForms[request.Id] = form;
        form.FormClosed += (_, _) => _pairingForms.Remove(request.Id);
        form.Show();
        form.Activate();
    }

    private void EndPairing(PairingRequest request, PairingEnd end)
    {
        if (_pairingForms.TryGetValue(request.Id, out var form))
            form.End();
        if (end == PairingEnd.Confirmed)
            _icon.ShowBalloonTip(5000, AgentInfo.Name, $"Сайт {request.Origin} підключено до сканера.", ToolTipIcon.Info);
    }

    private void ShowSites()
    {
        if (_sitesForm is { IsDisposed: false })
        {
            _sitesForm.Activate();
            return;
        }
        _sitesForm = new PairedSitesForm(_server);
        _sitesForm.Show();
    }

    private void ShowScanners()
    {
        if (_scannersForm is { IsDisposed: false })
        {
            _scannersForm.Activate();
            return;
        }
        _scannersForm = new ScannersForm(_server);
        _scannersForm.Show();
    }

    private void Exit()
    {
        if (_exiting)
            return;
        _exiting = true;
        _icon.Visible = false;
        try
        {
            _server.StopAsync().Wait(TimeSpan.FromSeconds(3));
        }
        catch (AggregateException)
        {
            // Leaving anyway.
        }
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _icon.Dispose();
            _server.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3));
            _owner.Dispose();
        }
        base.Dispose(disposing);
    }
}
