using System.ComponentModel;
using Microsoft.UI.Xaml;

namespace RollCallApp.WinUI3.Models;

public sealed partial class RosterItemViewModel : INotifyPropertyChanged
{
    private bool _isExcluded;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int OriginalIndex { get; }
    public string DisplayIndex { get; }
    public string Name { get; }

    public RosterItemViewModel(int originalIndex, string name, bool isExcluded)
    {
        OriginalIndex = originalIndex;
        DisplayIndex = (originalIndex + 1).ToString("D2");
        Name = name;
        _isExcluded = isExcluded;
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
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExcluded)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ExcludedVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RowTextOpacity)));
        }
    }

    public bool IsActive => !_isExcluded;

    public Visibility ExcludedVisibility => _isExcluded ? Visibility.Visible : Visibility.Collapsed;

    public double RowTextOpacity => _isExcluded ? 0.55 : 1.0;
}
