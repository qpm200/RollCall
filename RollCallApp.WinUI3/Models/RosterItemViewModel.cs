using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace RollCallApp.WinUI3.Models;

public sealed partial class RosterItemViewModel : INotifyPropertyChanged
{
    private static readonly SolidColorBrush TransparentBrush = new(Colors.Transparent);

    private static readonly SolidColorBrush LightExcludedBg = new(Color.FromArgb(255, 253, 240, 240));
    private static readonly SolidColorBrush DarkExcludedBg = new(Color.FromArgb(72, 196, 43, 28));
    private static readonly SolidColorBrush LightExcludedBadgeBg = new(Color.FromArgb(255, 251, 222, 220));
    private static readonly SolidColorBrush DarkExcludedBadgeBg = new(Color.FromArgb(120, 196, 43, 28));
    private static readonly SolidColorBrush LightExcludedBadgeFg = new(Color.FromArgb(255, 196, 43, 28));
    private static readonly SolidColorBrush DarkExcludedBadgeFg = new(Color.FromArgb(255, 255, 153, 164));
    private static readonly SolidColorBrush LightStrikeBrush = new(Color.FromArgb(255, 204, 48, 48));
    private static readonly SolidColorBrush DarkStrikeBrush = new(Color.FromArgb(255, 255, 120, 130));
    private static readonly SolidColorBrush LightCheckFill = new(Color.FromArgb(255, 0, 103, 192));
    private static readonly SolidColorBrush DarkCheckFill = new(Color.FromArgb(255, 96, 205, 255));
    private static readonly SolidColorBrush LightUncheckedBorder = new(Color.FromArgb(255, 150, 150, 150));
    private static readonly SolidColorBrush DarkUncheckedBorder = new(Color.FromArgb(255, 130, 130, 130));
    private static readonly SolidColorBrush LightCheckGlyph = new(Colors.White);
    private static readonly SolidColorBrush DarkCheckGlyph = new(Color.FromArgb(255, 18, 18, 18));
    private static readonly SolidColorBrush LightActiveText = new(Color.FromArgb(255, 26, 26, 26));
    private static readonly SolidColorBrush DarkActiveText = new(Colors.White);
    private static readonly SolidColorBrush LightMutedText = new(Color.FromArgb(255, 138, 138, 138));
    private static readonly SolidColorBrush DarkMutedText = new(Color.FromArgb(255, 150, 150, 150));
    private static readonly SolidColorBrush LightIndexText = new(Color.FromArgb(255, 104, 104, 104));
    private static readonly SolidColorBrush DarkIndexText = new(Color.FromArgb(255, 160, 160, 160));

    private bool _isExcluded;
    private bool _isDark;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int OriginalIndex { get; }
    public string DisplayIndex { get; }
    public string Name { get; }

    public RosterItemViewModel(int originalIndex, string name, bool isExcluded, bool isDark)
    {
        OriginalIndex = originalIndex;
        DisplayIndex = (originalIndex + 1).ToString("D2");
        Name = name;
        _isExcluded = isExcluded;
        _isDark = isDark;
    }

    public bool IsExcluded
    {
        get => _isExcluded;
        set
        {
            if (_isExcluded == value)
            {
                return;
            }

            _isExcluded = value;
            NotifyVisualChanged();
        }
    }

    public bool IsActive => !_isExcluded;

    public Visibility CheckVisibility => _isExcluded ? Visibility.Collapsed : Visibility.Visible;

    public Visibility ExcludedVisibility => _isExcluded ? Visibility.Visible : Visibility.Collapsed;

    public Brush RowBackground => _isExcluded ? (_isDark ? DarkExcludedBg : LightExcludedBg) : TransparentBrush;

    public Brush CheckBoxBackground => _isExcluded ? TransparentBrush : (_isDark ? DarkCheckFill : LightCheckFill);

    public Brush CheckBoxBorderBrush => _isExcluded
        ? (_isDark ? DarkUncheckedBorder : LightUncheckedBorder)
        : (_isDark ? DarkCheckFill : LightCheckFill);

    public Brush CheckGlyphForeground => _isDark ? DarkCheckGlyph : LightCheckGlyph;

    public Brush IndexForeground => _isExcluded
        ? (_isDark ? DarkMutedText : LightMutedText)
        : (_isDark ? DarkIndexText : LightIndexText);

    public Brush NameForeground => _isExcluded
        ? (_isDark ? DarkMutedText : LightMutedText)
        : (_isDark ? DarkActiveText : LightActiveText);

    public Brush StrikeBrush => _isDark ? DarkStrikeBrush : LightStrikeBrush;

    public Brush BadgeBackground => _isDark ? DarkExcludedBadgeBg : LightExcludedBadgeBg;

    public Brush BadgeForeground => _isDark ? DarkExcludedBadgeFg : LightExcludedBadgeFg;

    public void UpdateTheme(bool isDark)
    {
        if (_isDark == isDark)
        {
            return;
        }

        _isDark = isDark;
        NotifyVisualChanged();
    }

    private void NotifyVisualChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExcluded)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CheckVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ExcludedVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RowBackground)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CheckBoxBackground)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CheckBoxBorderBrush)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CheckGlyphForeground)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IndexForeground)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NameForeground)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StrikeBrush)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BadgeBackground)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BadgeForeground)));
    }
}
