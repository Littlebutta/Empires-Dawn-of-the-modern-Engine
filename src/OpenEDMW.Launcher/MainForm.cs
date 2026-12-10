using System.Diagnostics;
using OpenEDMW.Launcher.Core;

namespace OpenEDMW.Launcher;

/// <summary>The launcher window: shows update status and release notes, and installs, updates or starts the game.</summary>
internal sealed class MainForm : Form
{
    private static readonly Color Background = Color.FromArgb(24, 26, 31);
    private static readonly Color Panel = Color.FromArgb(34, 37, 44);
    private static readonly Color Accent = Color.FromArgb(196, 148, 58);
    private static readonly Color TextColor = Color.FromArgb(232, 232, 232);
    private static readonly Color MutedText = Color.FromArgb(150, 155, 165);

    private readonly UpdateService _service;
    private readonly LauncherConfig _config;
    private readonly bool _justUpdated;
    private readonly CancellationTokenSource _closing = new();

    private readonly Label _versionLabel = new();
    private readonly Label _statusLabel = new();
    private readonly TextBox _notesBox = new();
    private readonly ProgressBar _progressBar = new();
    private readonly Button _actionButton = new();
    private readonly Button _checkButton = new();

    private AvailablePackage? _pendingGame;
    private bool _busy;

    public MainForm(UpdateService service, LauncherConfig config, bool justUpdated)
    {
        _service = service;
        _config = config;
        _justUpdated = justUpdated;
        BuildLayout();
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _service.CleanupAfterUpdate();
        await CheckForUpdatesAsync();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _closing.Cancel();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _closing.Dispose();
        }

        base.Dispose(disposing);
    }

    private void BuildLayout()
    {
        Text = "OpenEDMW Launcher";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? Icon;
        ClientSize = new Size(720, 460);
        MinimumSize = new Size(560, 380);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Background;
        ForeColor = TextColor;
        Font = new Font("Segoe UI", 10f);

        var title = new Label
        {
            Text = "OpenEDMW",
            Font = new Font("Segoe UI Semibold", 24f),
            ForeColor = Accent,
            AutoSize = true,
            Location = new Point(24, 16),
        };

        _versionLabel.AutoSize = true;
        _versionLabel.ForeColor = MutedText;
        _versionLabel.Location = new Point(28, 64);

        _notesBox.Multiline = true;
        _notesBox.ReadOnly = true;
        _notesBox.ScrollBars = ScrollBars.Vertical;
        _notesBox.BorderStyle = BorderStyle.None;
        _notesBox.BackColor = Panel;
        _notesBox.ForeColor = TextColor;
        _notesBox.TabStop = false;
        _notesBox.Location = new Point(24, 96);
        _notesBox.Size = new Size(672, 250);
        _notesBox.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;

        _statusLabel.AutoEllipsis = true;
        _statusLabel.Location = new Point(24, 356);
        _statusLabel.Size = new Size(672, 24);
        _statusLabel.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;

        _progressBar.Location = new Point(24, 384);
        _progressBar.Size = new Size(672, 8);
        _progressBar.Maximum = 1000;
        _progressBar.Visible = false;
        _progressBar.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;

        _checkButton.Text = "Check for updates";
        _checkButton.FlatStyle = FlatStyle.Flat;
        _checkButton.FlatAppearance.BorderColor = MutedText;
        _checkButton.ForeColor = TextColor;
        _checkButton.Location = new Point(24, 406);
        _checkButton.Size = new Size(170, 38);
        _checkButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        _checkButton.Click += async (_, _) => await CheckForUpdatesAsync();

        _actionButton.Text = "Play";
        _actionButton.Font = new Font("Segoe UI Semibold", 12f);
        _actionButton.FlatStyle = FlatStyle.Flat;
        _actionButton.FlatAppearance.BorderSize = 0;
        _actionButton.BackColor = Accent;
        _actionButton.ForeColor = Color.Black;
        _actionButton.Location = new Point(496, 402);
        _actionButton.Size = new Size(200, 44);
        _actionButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        _actionButton.Enabled = false;
        _actionButton.Click += async (_, _) => await OnActionClickedAsync();

        Controls.AddRange([title, _versionLabel, _notesBox, _statusLabel, _progressBar, _checkButton, _actionButton]);
        AcceptButton = _actionButton;
        UpdateVersionLabel();
    }

    private async Task CheckForUpdatesAsync()
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true, "Checking for updates...");
        try
        {
            UpdateCheckResult result = await _service.CheckAsync(_closing.Token);

            if (result.LauncherUpdate is { } launcherUpdate)
            {
                if (_justUpdated)
                {
                    // The package we just installed still reports an older version than its tag; do not loop.
                    _statusLabel.Text = $"Launcher update {launcherUpdate.Release.Tag} did not take effect. Continuing with {_service.LauncherVersion}.";
                }
                else
                {
                    await UpdateLauncherAsync(launcherUpdate);
                    return;
                }
            }

            ShowGameState(result);
        }
        catch (OperationCanceledException)
        {
            // Window is closing.
        }
        catch (UpdateException ex)
        {
            _pendingGame = null;
            _statusLabel.Text = ex.Message;
            ConfigureAction(_service.InstalledGameVersion is null ? null : "Play (offline)");
        }
        finally
        {
            SetBusy(false, null);
        }
    }

    private async Task UpdateLauncherAsync(AvailablePackage package)
    {
        _statusLabel.Text = $"Updating launcher to {package.Release.Tag}...";
        _notesBox.Text = NormalizeNewlines(package.Release.Notes);
        await _service.ApplyLauncherUpdateAsync(package, CreateProgress(), _closing.Token);

        string executable = Environment.ProcessPath ?? Application.ExecutablePath;
        UpdateService.RestartLauncher(executable);
        Close();
    }

    private void ShowGameState(UpdateCheckResult result)
    {
        _pendingGame = result.GameUpdate;
        UpdateVersionLabel();

        if (result.LatestGame is { } latest)
        {
            _notesBox.Text = $"{latest.Release.Title}\r\n\r\n{NormalizeNewlines(latest.Release.Notes)}";
        }

        if (result.GameUpdate is { } update)
        {
            bool installed = result.InstalledGameVersion is not null;
            _statusLabel.Text = installed
                ? $"Game update {update.Release.Tag} is available ({FormatSize(update.Asset.Size)}). All players need the same version."
                : $"Game {update.Release.Tag} is ready to install ({FormatSize(update.Asset.Size)}).";
            ConfigureAction(installed ? "Update and play" : "Install and play");
        }
        else if (result.InstalledGameVersion is not null)
        {
            _statusLabel.Text = "Everything is up to date.";
            ConfigureAction("Play");
        }
        else
        {
            _statusLabel.Text = $"No game build has been published on {_config.RepoOwner}/{_config.RepoName} yet.";
            ConfigureAction(null);
        }
    }

    private async Task OnActionClickedAsync()
    {
        if (_busy)
        {
            return;
        }

        if (_pendingGame is null)
        {
            StartGameAndExit();
            return;
        }

        AvailablePackage package = _pendingGame;
        SetBusy(true, $"Downloading game {package.Release.Tag}...");
        try
        {
            await _service.InstallGameAsync(package, CreateProgress(), _closing.Token);
            _pendingGame = null;
            UpdateVersionLabel();
            _statusLabel.Text = $"Game {package.Release.Tag} installed. Starting...";
            ConfigureAction("Play");
            StartGameAndExit();
        }
        catch (OperationCanceledException)
        {
            // Window is closing.
        }
        catch (UpdateException ex)
        {
            _statusLabel.Text = ex.Message;
        }
        finally
        {
            SetBusy(false, null);
        }
    }

    private void StartGameAndExit()
    {
        try
        {
            using Process process = _service.StartGame();
            Close();
        }
        catch (Exception ex) when (ex is UpdateException or System.ComponentModel.Win32Exception)
        {
            _statusLabel.Text = $"The game could not be started: {ex.Message}";
        }
    }

    private Progress<DownloadProgress> CreateProgress() =>
        new(progress =>
        {
            if (progress.Fraction is { } fraction)
            {
                _progressBar.Style = ProgressBarStyle.Continuous;
                _progressBar.Value = (int)(fraction * _progressBar.Maximum);
            }
            else
            {
                _progressBar.Style = ProgressBarStyle.Marquee;
            }
        });

    private void ConfigureAction(string? text)
    {
        _actionButton.Text = text ?? "Play";
        _actionButton.Tag = text is not null;
        _actionButton.Enabled = text is not null && !_busy;
    }

    private void SetBusy(bool busy, string? status)
    {
        _busy = busy;
        if (status is not null)
        {
            _statusLabel.Text = status;
        }

        _progressBar.Visible = busy;
        _progressBar.Style = ProgressBarStyle.Marquee;
        _progressBar.Value = 0;
        _checkButton.Enabled = !busy;
        _actionButton.Enabled = !busy && _actionButton.Tag is true;
    }

    private void UpdateVersionLabel()
    {
        string game = _service.InstalledGameVersion?.ToString() ?? "not installed";
        _versionLabel.Text = $"Launcher {_service.LauncherVersion}   |   Game {game}   |   Updates from github.com/{_config.RepoOwner}/{_config.RepoName}";
    }

    private static string NormalizeNewlines(string text) => text.ReplaceLineEndings("\r\n");

    private static string FormatSize(long bytes) => bytes switch
    {
        <= 0 => "size unknown",
        < 1024 * 1024 => $"{bytes / 1024d:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024d * 1024):0.#} MB",
        _ => $"{bytes / (1024d * 1024 * 1024):0.##} GB",
    };
}
