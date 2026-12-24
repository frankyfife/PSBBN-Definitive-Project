using System.Windows;
using System.Windows.Controls;

namespace PsbbnManager;

/// <summary>Button layout, screen size, language, cache and PS2 Linux, applied in one job.</summary>
public partial class ExtrasWindow : Window
{
    private readonly DiskInfo _disk;
    private readonly AppSettings _settings;
    private bool _ready;

    /// <summary>The job to run, set when the user confirmed.</summary>
    public JobSpec? Job { get; private set; }
    /// <summary>True when the user asked for the original text menu instead.</summary>
    public bool OpenClassicMenu { get; private set; }

    // The numbers are the menu entries of scripts/Extras.sh.
    private static readonly (string Answer, string De, string En)[] LanguageList =
    [
        ("", "Nicht ändern", "Do not change"),
        ("4", "Deutsch", "German"),
        ("1", "Englisch", "English"),
        ("3", "Französisch", "French"),
        ("6", "Italienisch", "Italian"),
        ("9", "Spanisch", "Spanish"),
        ("7", "Portugiesisch (Brasilien)", "Portuguese (Brazil)"),
        ("5", "Ungarisch", "Hungarian"),
        ("8", "Russisch", "Russian"),
        ("2", "Japanisch", "Japanese"),
    ];

    public ExtrasWindow(DiskInfo disk, AppSettings settings)
    {
        InitializeComponent();
        Win32.DarkTitleBar(this);
        _disk = disk;
        _settings = settings;

        foreach (var (answer, de, en) in LanguageList)
        {
            var choice = new RadioButton
            {
                GroupName = "language", Style = (Style)FindResource("Pick"), Content = L.T(de, en), Tag = answer,
                IsChecked = answer.Length == 0,
            };
            choice.Checked += OnChanged;
            Languages.Children.Add(choice);
        }
        _ready = true;
    }

    private string LanguageAnswer => Languages.Children.OfType<RadioButton>().First(r => r.IsChecked == true).Tag as string ?? "";

    private bool HomeValid => int.TryParse(HomeBox.Text.Trim(), out int gb) && gb >= 1;

    private void OnChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        bool any = ButtonsKeep.IsChecked != true || ScreenKeep.IsChecked != true || LanguageAnswer.Length > 0
                   || Cache.IsChecked == true || Linux.IsChecked == true;
        StartButton.IsEnabled = any && (Linux.IsChecked != true || HomeValid);
    }

    private void OnStartClick(object sender, RoutedEventArgs e)
    {
        var tasks = new List<string>();
        var answers = new Dictionary<string, string>();

        if (ButtonsKeep.IsChecked != true)
        {
            tasks.Add("buttons");
            answers["BUTTONS"] = ButtonsCross.IsChecked == true ? "1" : "2";
        }
        if (ScreenKeep.IsChecked != true)
        {
            tasks.Add("screen");
            answers["SCREEN"] = Screen43.IsChecked == true ? "1" : ScreenFull.IsChecked == true ? "2" : "3";
        }
        if (LanguageAnswer.Length > 0)
        {
            tasks.Add("language");
            answers["LANGUAGE"] = LanguageAnswer;
        }
        if (Cache.IsChecked == true) tasks.Add("cache");
        if (Linux.IsChecked == true)
        {
            bool ok = Dialogs.Confirm(this, L.T("PS2 Linux installieren?", "Install PS2 Linux?"),
                L.T("Eine bestehende Linux-Installation wird überschrieben. Gibt es keine eigene Home-Partition, gehen alle Linux-Daten verloren.",
                    "An existing Linux installation is overwritten. Without a separate home partition all Linux data is lost."),
                L.T("Installieren", "Install"), danger: true);
            if (!ok) return;
            tasks.Add("linux");
            answers["LINUX_REINSTALL"] = "y";
            answers["LINUX_HOME_GB"] = HomeBox.Text.Trim();
        }

        Job = Jobs.Create("extras", _disk, _settings, answers);
        Job.Variables["PSBBN_EXTRAS"] = string.Join(",", tasks);
        DialogResult = true;
    }

    private void OnClassicClick(object sender, RoutedEventArgs e)
    {
        OpenClassicMenu = true;
        DialogResult = true;
    }
}
