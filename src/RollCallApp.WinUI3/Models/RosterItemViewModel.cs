using System.ComponentModel;
using Microsoft.UI.Xaml;

namespace RollCallApp.WinUI3.Models;

public sealed partial class RosterItemViewModel : INotifyPropertyChanged
{
    private int _originalIndex;
    private string _displayIndex;
    private bool _isExcluded;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int OriginalIndex => _originalIndex;
    public string DisplayIndex => _displayIndex;
    public string Name { get; }

    public RosterItemViewModel(int originalIndex, string name, bool isExcluded)
    {
        _originalIndex = originalIndex;
        _displayIndex = (originalIndex + 1).ToString("D2");
        Name = name;
        _isExcluded = isExcluded;
    }

    public void SetIndex(int index)
    {
        if (_originalIndex == index)
        {
            return;
        }

        _originalIndex = index;
        _displayIndex = (index + 1).ToString("D2");
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OriginalIndex)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayIndex)));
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
