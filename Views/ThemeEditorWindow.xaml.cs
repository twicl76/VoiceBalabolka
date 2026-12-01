using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VoiceBalabolka.Services;

namespace VoiceBalabolka.Views;

public sealed class ThemeColorEntry : INotifyPropertyChanged
{
    private string _hexColor = "#FFFFFFFF";
    public string Key { get; init; } = "";

    public string HexColor
    {
        get => _hexColor;
        set
        {
            if (_hexColor != value)
            {
                _hexColor = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HexColor)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreviewBrush)));
            }
        }
    }

    public Brush PreviewBrush
    {
        get
        {
            try
            {
                var col = (Color)ColorConverter.ConvertFromString(_hexColor);
                return new SolidColorBrush(col);
            }
            catch
            {
                return Brushes.Transparent;
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class ThemeEditorWindow : Window
{
    private readonly ThemeManager _themeManager;
    private readonly Action<string> _onThemeSaved;
    private readonly ObservableCollection<ThemeColorEntry> _entries = new();

    public ThemeEditorWindow(ThemeManager themeManager, Action<string> onThemeSaved)
    {
        InitializeComponent();
        _themeManager = themeManager;
        _onThemeSaved = onThemeSaved;
        GridColors.ItemsSource = _entries;
        RefreshThemeList(_themeManager.CurrentTheme);
    }

    private void RefreshThemeList(string selectName)
    {
        CmbTargetTheme.ItemsSource = _themeManager.GetAvailableThemes();
        CmbTargetTheme.SelectedItem = selectName;
    }

    private void CmbTargetTheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CmbTargetTheme.SelectedItem is not string name) return;
        TxtSaveAs.Text = name;
        BtnRestore.IsEnabled = _themeManager.IsBuiltInTheme(name);
        BtnDelete.IsEnabled = !_themeManager.IsBuiltInTheme(name);

        _entries.Clear();
        foreach (var (k, hex) in _themeManager.LoadThemeColorEntries(name))
            _entries.Add(new ThemeColorEntry { Key = k, HexColor = hex });
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        var name = TxtSaveAs.Text.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(name)) return;

        _themeManager.SaveThemeColorEntries(name, _entries.Select(x => (x.Key, x.HexColor)));
        RefreshThemeList(name);
        _onThemeSaved(name);
    }

    private void BtnRestore_Click(object sender, RoutedEventArgs e)
    {
        if (CmbTargetTheme.SelectedItem is not string name) return;
        if (_themeManager.TryRestoreBuiltInTheme(name))
        {
            CmbTargetTheme_SelectionChanged(sender, null!);
            _onThemeSaved(name);
        }
    }

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (CmbTargetTheme.SelectedItem is not string name) return;
        if (_themeManager.DeleteCustomTheme(name))
        {
            RefreshThemeList("dark");
            _onThemeSaved("dark");
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}
