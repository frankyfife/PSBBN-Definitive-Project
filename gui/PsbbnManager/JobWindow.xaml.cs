using System.ComponentModel;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace PsbbnManager;

/// <summary>Runs one background job and shows how far it is.</summary>
public partial class JobWindow : Window
{
    private readonly JobSpec _job;
    private readonly string _successText;
    private readonly CancellationTokenSource _cancel = new();
    private readonly StringBuilder _log = new();
    private bool _running = true;
    private string? _lastError;

    public JobResult? Result { get; private set; }

    public JobWindow(JobSpec job, string title, string successText)
    {
        InitializeComponent();
        Win32.DarkTitleBar(this);
        _job = job;
        _successText = successText;
        Headline.Text = title;
        StepText.Text = L.T("Warte auf die Bestätigung der Windows-Sicherheitsabfrage …",
            "Waiting for the Windows permission prompt to be confirmed …");
        Loaded += async (_, _) => await RunAsync();
    }

    private async Task RunAsync()
    {
        var progress = new Progress<JobProgress>(OnProgress);
        try
        {
            Result = await Jobs.RunAsync(_job, p => ((IProgress<JobProgress>)progress).Report(p), _cancel.Token);
        }
        catch (Exception e)
        {
            Result = new JobResult { ExitCode = 1, Error = e.Message };
        }

        // Let the last progress messages arrive before the result is shown.
        await Task.Delay(150);
        _running = false;
        Bar.IsIndeterminate = false;
        CancelButton.Visibility = Visibility.Collapsed;
        CloseButton.Visibility = Visibility.Visible;
        CloseButton.Focus();
        LineText.Text = "";

        if (Result.ExitCode == 0)
        {
            Bar.Value = 1;
            Bar.Foreground = (Brush)FindResource("Good");
            Headline.Text = L.T("Fertig", "Done");
            StepText.Text = _successText;
        }
        else
        {
            Bar.Value = 1;
            Bar.Foreground = (Brush)FindResource("Danger");
            Headline.Text = Result.ExitCode == 130
                ? L.T("Abgebrochen", "Cancelled")
                : L.T("Das hat nicht geklappt", "That did not work");
            // What the installer itself reported says more than the bare exit code.
            string detail = _lastError ?? Result.Error;
            StepText.Text = detail + (Result.ExitCode is 1223 or 130 ? "" : L.T(
                "\nUnter „Details anzeigen“ steht das vollständige Protokoll.",
                "\nThe full log is under \"Show details\"."));
            CloseButton.Content = L.T("Schließen", "Close");
        }
    }

    private void OnProgress(JobProgress p)
    {
        if (!_running) return;
        if (p.Step != null)
        {
            StepText.Text = p.Step;
            Bar.IsIndeterminate = true;
            LineText.Text = "";
        }
        if (p.Progress is { } value)
        {
            Bar.IsIndeterminate = false;
            Bar.Value = value.Current / (double)value.Total;
        }
        if (p.Error != null) _lastError ??= p.Error;
        if (p.Line != null)
        {
            // The installer announces each stage with a line ending in "..."; show those as the current step.
            string text = p.Line.Trim();
            if (text.EndsWith("...") || text.EndsWith('…'))
            {
                LineText.Text = text;
                Bar.IsIndeterminate = true;
            }
            _log.AppendLine(p.Line);
            if (LogBox.Visibility == Visibility.Visible)
            {
                LogBox.AppendText(p.Line + Environment.NewLine);
                LogBox.ScrollToEnd();
            }
        }
    }

    private void OnDetailsClick(object sender, RoutedEventArgs e)
    {
        if (LogBox.Visibility == Visibility.Visible)
        {
            LogBox.Visibility = Visibility.Collapsed;
            DetailsButton.Content = L.T("Details anzeigen", "Show details");
            Height = 300;
            return;
        }
        LogBox.Text = _log.ToString();
        LogBox.Visibility = Visibility.Visible;
        LogBox.ScrollToEnd();
        DetailsButton.Content = L.T("Details ausblenden", "Hide details");
        Height = 620;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        if (!_running) { Close(); return; }
        bool ok = Dialogs.Confirm(this, L.T("Wirklich abbrechen?", "Really cancel?"),
            L.T("Ein abgebrochener Vorgang kann die Festplatte in einem unfertigen Zustand hinterlassen. Danach muss er noch einmal vollständig durchlaufen.",
                "Cancelling can leave the drive in an unfinished state. The job then has to run completely once more."),
            L.T("Vorgang abbrechen", "Cancel the job"), danger: true, cancel: L.T("Weiterlaufen lassen", "Keep running"));
        if (!ok || !_running) return;
        _cancel.Cancel();
        CancelButton.IsEnabled = false;
        StepText.Text = L.T("Wird abgebrochen …", "Cancelling …");
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_running) e.Cancel = true; // the drive must be handed back to Windows first
        base.OnClosing(e);
    }
}
