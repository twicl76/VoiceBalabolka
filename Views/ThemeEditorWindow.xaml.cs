using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using VoiceBalabolka.Services;

namespace VoiceBalabolka.Views;

public sealed class ThemeColorEntry : INotifyPropertyChanged
{
    private string _hexColor = "#CCFFFFFF";
    private byte _alpha = 204;
    private bool _isSelected = false;
    private bool _isUpdatingInternal = false;

    public string Key { get; init; } = "";

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
        }
    }

    public string HexColor
    {
        get => _hexColor;
        set
        {
            if (_hexColor == value) return;
            _hexColor = value;
            OnPropertyChanged();
            if (!_isUpdatingInternal && TryParseColor(value, out var c))
            {
                _isUpdatingInternal = true;
                _alpha = c.A;
                OnPropertyChanged(nameof(Alpha));
                OnPropertyChanged(nameof(PreviewBrush));
                _isUpdatingInternal = false;
                OnColorUpdated?.Invoke(this, c);
            }
        }
    }

    public double Alpha
    {
        get => _alpha;
        set
        {
            byte newAlpha = (byte)Math.Clamp(Math.Round(value), 0, 255);
            if (_alpha == newAlpha) return;
            _alpha = newAlpha;
            OnPropertyChanged();
            if (!_isUpdatingInternal)
            {
                _isUpdatingInternal = true;
                if (!TryParseColor(_hexColor, out var c))
                    c = Colors.White;
                c.A = newAlpha;
                _hexColor = $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
                OnPropertyChanged(nameof(HexColor));
                OnPropertyChanged(nameof(PreviewBrush));
                _isUpdatingInternal = false;
                OnColorUpdated?.Invoke(this, c);
            }
        }
    }

    public Brush PreviewBrush => TryParseColor(_hexColor, out var c)
        ? new SolidColorBrush(c)
        : Brushes.Transparent;

    public Action<ThemeColorEntry, Color>? OnColorUpdated { get; set; }

    public void SetColor(Color c, bool notifyLive = false)
    {
        _isUpdatingInternal = true;
        _alpha = c.A;
        _hexColor = $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
        OnPropertyChanged(nameof(Alpha));
        OnPropertyChanged(nameof(HexColor));
        OnPropertyChanged(nameof(PreviewBrush));
        _isUpdatingInternal = false;
        if (notifyLive)
            OnColorUpdated?.Invoke(this, c);
    }

    public static bool TryParseColor(string? text, out Color color)
    {
        color = Colors.Transparent;
        if (string.IsNullOrWhiteSpace(text)) return false;
        try
        {
            if (ColorConverter.ConvertFromString(text.Trim()) is Color c)
            {
                color = c;
                return true;
            }
        }
        catch { }
        return false;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal sealed class ThemeTargetHighlightAdorner : Adorner
{
    private static readonly Pen OuterPen = new(new SolidColorBrush(Color.FromArgb(240, 255, 59, 48)), 2.5);
    private static readonly Pen InnerPen = new(new SolidColorBrush(Color.FromArgb(240, 0, 229, 255)), 1.5)
    {
        DashStyle = DashStyles.Dash
    };
    private static readonly Brush FillBrush = new SolidColorBrush(Color.FromArgb(32, 0, 229, 255));

    static ThemeTargetHighlightAdorner()
    {
        OuterPen.Freeze();
        InnerPen.Freeze();
        FillBrush.Freeze();
    }

    public ThemeTargetHighlightAdorner(UIElement adornedElement) : base(adornedElement)
    {
        IsHitTestVisible = false;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var rect = new Rect(AdornedElement.RenderSize);
        if (rect.Width <= 1 || rect.Height <= 1) return;
        drawingContext.DrawRectangle(FillBrush, OuterPen, rect);
        var innerRect = new Rect(1.5, 1.5, Math.Max(0, rect.Width - 3), Math.Max(0, rect.Height - 3));
        if (innerRect.Width > 1 && innerRect.Height > 1)
            drawingContext.DrawRectangle(null, InnerPen, innerRect);
    }
}

public partial class ThemeEditorWindow : Window
{
    private readonly Window _mainWindow;
    private readonly ThemeManager _themeManager;
    private readonly Action<string> _onThemeSaved;
    private readonly ObservableCollection<ThemeColorEntry> _entries = new();
    private readonly List<(AdornerLayer Layer, Adorner Adorner)> _activeAdorners = new();
    private readonly string _originalThemeOnOpen;
    private bool _isLoadingTheme = false;
    private bool _hasUnsavedLiveEdits = false;

    public ThemeEditorWindow(Window mainWindow, ThemeManager themeManager, Action<string> onThemeSaved)
    {
        InitializeComponent();
        _mainWindow = mainWindow;
        _themeManager = themeManager;
        _onThemeSaved = onThemeSaved;
        _originalThemeOnOpen = _themeManager.CurrentTheme;
        IcColorEntries.ItemsSource = _entries;

        RefreshThemeList(_originalThemeOnOpen);
        _mainWindow.PreviewMouseLeftButtonDown += MainWindow_PreviewMouseLeftButtonDown;
    }

    protected override void OnClosed(EventArgs e)
    {
        _mainWindow.PreviewMouseLeftButtonDown -= MainWindow_PreviewMouseLeftButtonDown;
        ClearTargetHighlights();
        if (_hasUnsavedLiveEdits)
            _themeManager.ChangeTheme(_originalThemeOnOpen, preserveOpacity: true);
        base.OnClosed(e);
    }

    private void RefreshThemeList(string selectName)
    {
        _isLoadingTheme = true;
        CmbTargetTheme.ItemsSource = _themeManager.GetAvailableThemes();
        CmbTargetTheme.SelectedItem = selectName;
        _isLoadingTheme = false;
        LoadThemeIntoEditor(selectName);
    }

    private void LoadThemeIntoEditor(string themeName)
    {
        _isLoadingTheme = true;
        ClearTargetHighlights();
        try
        {
            string name = themeName.Trim().ToLowerInvariant();
            TxtSaveAs.Text = name;
            BtnRestore.IsEnabled = _themeManager.IsBuiltInTheme(name);
            BtnDelete.IsEnabled = !_themeManager.IsBuiltInTheme(name);

            _entries.Clear();
            foreach (var (k, hex) in _themeManager.LoadThemeColorEntries(name))
            {
                var entry = new ThemeColorEntry
                {
                    Key = k,
                    OnColorUpdated = ApplyLivePreviewColor
                };
                if (ThemeColorEntry.TryParseColor(hex, out var c))
                    entry.SetColor(c, notifyLive: false);
                else
                    entry.HexColor = hex;
                _entries.Add(entry);
            }

            _themeManager.ChangeTheme(name, preserveOpacity: false);
            _hasUnsavedLiveEdits = false;
        }
        finally
        {
            _isLoadingTheme = false;
        }
    }

    private void ApplyLivePreviewColor(ThemeColorEntry entry, Color color)
    {
        if (_isLoadingTheme || string.IsNullOrWhiteSpace(entry.Key)) return;
        _hasUnsavedLiveEdits = true;
        _themeManager.ApplyLiveBrushOverride(entry.Key, color);
        HighlightTargetElementsForKey(entry.Key);
    }

    private void CmbTargetTheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingTheme) return;
        if (CmbTargetTheme.SelectedItem is string name)
            LoadThemeIntoEditor(name);
    }

    private void ColorRow_MouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is ThemeColorEntry entry)
            HighlightTargetElementsForKey(entry.Key);
    }

    private void ColorRow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is ThemeColorEntry entry)
        {
            bool wasSelected = entry.IsSelected;
            foreach (var item in _entries)
                item.IsSelected = false;

            if (wasSelected)
            {
                ClearTargetHighlights();
            }
            else
            {
                entry.IsSelected = true;
                HighlightTargetElementsForKey(entry.Key);
            }
        }
    }

    private void Swatch_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is ThemeColorEntry entry)
        {
            e.Handled = true;
            HighlightTargetElementsForKey(entry.Key);
            PickColorForEntry(entry);
        }
    }

    private void BtnPickColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is ThemeColorEntry entry)
        {
            HighlightTargetElementsForKey(entry.Key);
            PickColorForEntry(entry);
        }
    }

    private void PickColorForEntry(ThemeColorEntry entry)
    {
        using var dlg = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            AnyColor = true
        };

        if (ThemeColorEntry.TryParseColor(entry.HexColor, out var current))
            dlg.Color = System.Drawing.Color.FromArgb(255, current.R, current.G, current.B);

        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            byte alpha = (byte)Math.Clamp(Math.Round(entry.Alpha), 0, 255);
            var updated = Color.FromArgb(alpha, dlg.Color.R, dlg.Color.G, dlg.Color.B);
            entry.SetColor(updated, notifyLive: true);
        }
    }

    private void ColorList_MouseLeave(object sender, MouseEventArgs e)
    {
        var selected = _entries.FirstOrDefault(x => x.IsSelected);
        if (selected is not null)
            HighlightTargetElementsForKey(selected.Key);
        else
            ClearTargetHighlights();
    }

    private void MainWindow_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source) return;
        string? matchedKey = FindThemeKeyFromElement(source);
        if (!string.IsNullOrEmpty(matchedKey))
        {
            foreach (var item in _entries)
                item.IsSelected = string.Equals(item.Key, matchedKey, StringComparison.OrdinalIgnoreCase);
            HighlightTargetElementsForKey(matchedKey);
            if (ChkPickLock.IsChecked == true)
                e.Handled = true;
        }
    }

    private static string? FindThemeKeyFromElement(DependencyObject? dep)
    {
        while (dep is not null)
        {
            if (dep is Button or TextBox or ComboBox or CheckBox or DataGrid)
                return "ControlBgBrush";
            if (dep is ListBoxItem lbi && lbi.IsSelected)
                return "AccentBgBrush";
            if (dep is ListBox)
                return "BgAccentBrush";
            if (dep is Border)
                return "WindowBgBrush";

            dep = dep is Visual ? VisualTreeHelper.GetParent(dep) : LogicalTreeHelper.GetParent(dep);
        }
        return null;
    }

    private void HighlightTargetElementsForKey(string key)
    {
        ClearTargetHighlights();
        if (string.IsNullOrWhiteSpace(key)) return;

        var targets = new List<UIElement>();
        CollectMatchingElements(_mainWindow, key, targets);

        foreach (var el in targets.Distinct().Take(24))
        {
            var layer = AdornerLayer.GetAdornerLayer(el);
            if (layer is null) continue;
            var adorner = new ThemeTargetHighlightAdorner(el);
            layer.Add(adorner);
            _activeAdorners.Add((layer, adorner));
        }

        TxtHint.Text = $"{key} ({targets.Count})";
    }

    private static void CollectMatchingElements(DependencyObject root, string key, List<UIElement> matches)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            bool hit = key switch
            {
                "WindowBgBrush" or "BgColor" => child is Grid g && g.Name == "" && VisualTreeHelper.GetParent(g) is Border,
                "BgAccentBrush" or "BgMiddleColor" => child is ListBox or TabControl,
                "ControlBgBrush" or "BgLightBrush" => child is Button or TextBox or DataGrid,
                "AccentBgBrush" or "AccentColor" or "AccentColorBrush" => child is ListBoxItem lbi && lbi.IsSelected,
                "BorderBrush" or "BorderColor" => child is Border b && b.BorderThickness != default,
                "WindowFgBrush" or "FgColor" => child is TextBlock,
                _ => false
            };

            if (hit && child is UIElement uie && uie.IsVisible)
            {
                matches.Add(uie);
                continue;
            }
            CollectMatchingElements(child, key, matches);
        }
    }

    private void ClearTargetHighlights()
    {
        foreach (var (layer, adorner) in _activeAdorners)
        {
            try { layer.Remove(adorner); } catch { }
        }
        _activeAdorners.Clear();
        TxtHint.Text = Lang.Get("Tip_ThemeEditorLive");
    }

    private void BtnSaveAs_Click(object sender, RoutedEventArgs e)
    {
        var name = TxtSaveAs.Text.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(name)) return;
        _themeManager.SaveThemeColorEntries(name, _entries.Select(x => (x.Key, x.HexColor)));
        _hasUnsavedLiveEdits = false;
        RefreshThemeList(name);
        _onThemeSaved(name);
    }

    private void BtnSaveAndApply_Click(object sender, RoutedEventArgs e)
    {
        BtnSaveAs_Click(sender, e);
        Close();
    }

    private void BtnRestore_Click(object sender, RoutedEventArgs e)
    {
        if (CmbTargetTheme.SelectedItem is not string name) return;
        if (_themeManager.TryRestoreBuiltInTheme(name))
        {
            LoadThemeIntoEditor(name);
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

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}
