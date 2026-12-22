using Microsoft.UI.Xaml;
using RollCallCore;

namespace RollCallApp.WinUI3;

public partial class App : Application
{
    private readonly IRollCallService _rollService = new MemoryRollCallService();
    private readonly IRosterStore _rosterStore = new TextFileNameLoader();
    private MainWindow? _mainWindow;

    public ElementTheme CurrentTheme { get; private set; } = ElementTheme.Default;

    public event Action<ElementTheme>? ThemeChanged;

    public App()
    {
        InitializeComponent();
    }

    public void SetTheme(ElementTheme theme)
    {
        CurrentTheme = theme;
        ThemeChanged?.Invoke(theme);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _mainWindow = new MainWindow(_rollService, _rosterStore);
        _mainWindow.Closed += OnMainWindowClosed;
        _mainWindow.Activate();
    }

    private void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        _rollService.StopRolling();
        _rollService.Dispose();
    }
}
