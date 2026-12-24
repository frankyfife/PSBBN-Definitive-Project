using System.Windows;

namespace PsbbnManager;

/// <summary>Shows what will change and asks how games should be set up.</summary>
public partial class ApplyWindow : Window
{
    private readonly AppSettings _settings;

    public ApplyWindow(MainViewModel vm, AppSettings settings)
    {
        InitializeComponent();
        Win32.DarkTitleBar(this);
        _settings = settings;

        // What the drive was last set up with wins over what this PC remembers.
        var last = vm.State.Install;
        string core = last.TryGetValue("LOADER_CORE", out var c) ? c : settings.LoaderCore;
        bool Flag(string key, bool fallback) => last.TryGetValue(key, out var v) ? v == "y" : fallback;

        CoreNeutrino.IsChecked = core == "NEUTRINO";
        CoreOpl.IsChecked = core != "NEUTRINO";
        Widescreen.IsChecked = Flag("WIDESCREEN", settings.Widescreen);
        Vmc.IsChecked = Flag("PS2_VMC", settings.Ps2Vmc);
        Hdtv.IsChecked = Flag("HDTVFIX", settings.HdtvFix);
        Retro.IsChecked = Flag("RETROACHIEVEMENTS", settings.RetroAchievements);

        int added = vm.Games.Count(g => g.State == GameState.New);
        int removed = vm.State.Missing.Count;
        int hidden = vm.Games.Count(g => !g.ShowInMenu);
        int shown = vm.Games.Count - hidden;

        Headline.Text = vm.PendingCount == 0
            ? L.T("PSBBN-Menü neu aufbauen", "Rebuild the PSBBN menu")
            : L.T("Änderungen auf die PS2 übernehmen", "Apply the changes to the PS2");

        var parts = new List<string>();
        if (added > 0) parts.Add(L.T($"{added} neue Spiele werden eingerichtet (Cover, Spieledaten, Menüeintrag).",
            $"{added} new games are set up (artwork, game data, menu entry)."));
        if (removed > 0) parts.Add(L.T($"{removed} gelöschte Spiele verschwinden aus dem Menü.",
            $"{removed} deleted games disappear from the menu."));
        parts.Add(L.T($"Danach zeigt das PSBBN-Menü {shown} Spiele" + (hidden > 0 ? $", {hidden} bleiben ausgeblendet." : "."),
            $"Afterwards the PSBBN menu shows {shown} games" + (hidden > 0 ? $", {hidden} stay hidden." : ".")));
        Summary.Text = string.Join(" ", parts);
    }

    private void OnStartClick(object sender, RoutedEventArgs e)
    {
        _settings.LoaderCore = CoreNeutrino.IsChecked == true ? "NEUTRINO" : "OPL";
        _settings.Widescreen = Widescreen.IsChecked == true;
        _settings.Ps2Vmc = Vmc.IsChecked == true;
        _settings.HdtvFix = Hdtv.IsChecked == true;
        _settings.RetroAchievements = Retro.IsChecked == true;
        _settings.Save();
        DialogResult = true;
    }
}
