using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using RollCallCore;

namespace RollCallApp.Net10;

/// <summary>
/// Main WinForms window for the .NET 10 RollCall desktop application.
/// </summary>
public sealed class MainForm : Form
{
    private const string WindowIconResourceName = "RollCallApp.Net10.Resources.app.ico";
    private const string ButtonIconResourceName = "RollCallApp.Net10.Resources.button_icon.png";
    private const string HomepageUrl = "http://hi.baidu.com/penglaoshi";
    private const string InitialDisplayText = "准备点名";

    private static readonly string[] DefaultStudents =
    [
        "张三", "李四", "王五", "赵六", "钱七", "孙八", "周九", "吴十"
    ];

    private readonly IRollCallService _rollService;
    private readonly INameLoader _nameLoader;
    private readonly EdgeAutoHideController _edgeAutoHide;
    private readonly Font _uiFont;
    private readonly Font _displayFont;
    private readonly Label _lblDisplay;
    private readonly Button _btnControl;
    private readonly ContextMenuStrip _contextMenu;
    private readonly Icon? _windowIcon;
    private readonly Bitmap? _buttonImage;
    private bool _resourcesDisposed;

    public MainForm(IRollCallService rollService, INameLoader nameLoader)
    {
        ArgumentNullException.ThrowIfNull(rollService);
        ArgumentNullException.ThrowIfNull(nameLoader);

        _rollService = rollService;
        _nameLoader = nameLoader;

        SuspendLayout();

        _uiFont = new Font("宋体", 9F, FontStyle.Regular, GraphicsUnit.Point, 134);
        _displayFont = new Font("宋体", 42F, FontStyle.Regular, GraphicsUnit.Point, 134);

        Text = "随机点名助手";
        BackColor = ColorTranslator.FromOle(0xC0FFFF);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(494, 72);
        Font = _uiFont;
        TopMost = true;
        DoubleBuffered = true;

        Assembly assembly = typeof(MainForm).Assembly;
        _windowIcon = LoadEmbeddedIcon(assembly, WindowIconResourceName);
        if (_windowIcon is not null)
        {
            Icon = _windowIcon;
        }

        _buttonImage = LoadEmbeddedBitmap(assembly, ButtonIconResourceName);

        _contextMenu = new ContextMenuStrip();
        _contextMenu.Items.AddRange(
        [
            new ToolStripMenuItem("作者主页", null, OnHomepageClick),
            new ToolStripMenuItem("改变标题", null, OnChangeTitleClick)
        ]);
        ContextMenuStrip = _contextMenu;

        _lblDisplay = new Label
        {
            Text = InitialDisplayText,
            BackColor = ColorTranslator.FromOle(0xFFC0C0),
            Top = 8,
            Height = 56,
            TextAlign = ContentAlignment.MiddleCenter,
            AutoSize = false,
            Font = _displayFont
        };

        _btnControl = new Button
        {
            Text = "点",
            Left = 464,
            Top = 40,
            Width = 25,
            Height = 24,
            TabIndex = 0,
            FlatStyle = FlatStyle.Standard,
            Font = _uiFont,
            TextAlign = ContentAlignment.MiddleCenter,
            Image = _buttonImage,
            ImageAlign = ContentAlignment.MiddleCenter
        };
        _btnControl.Click += OnControlButtonClick;

        Controls.AddRange([_lblDisplay, _btnControl]);

        ResumeLayout(false);
        PerformLayout();

        UpdateDisplayLabel(InitialDisplayText);

        _rollService.NameChanged += OnNameChangedFromCore;
        LoadNames();

        _edgeAutoHide = new EdgeAutoHideController(this);
        _edgeAutoHide.Start();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        UpdateDisplayLabel(_lblDisplay.Text);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        UpdateDisplayLabel(_lblDisplay.Text);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _edgeAutoHide.Stop();
        _rollService.NameChanged -= OnNameChangedFromCore;
        _rollService.StopRolling();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        bool shouldCleanup = disposing && !_resourcesDisposed;
        if (shouldCleanup)
        {
            _resourcesDisposed = true;
            _edgeAutoHide.Dispose();
            _rollService.NameChanged -= OnNameChangedFromCore;
            _rollService.StopRolling();
            _rollService.Dispose();
        }

        base.Dispose(disposing);

        if (shouldCleanup)
        {
            _contextMenu.Dispose();
            _buttonImage?.Dispose();
            _windowIcon?.Dispose();
            _displayFont.Dispose();
            _uiFont.Dispose();
        }
    }

    private void LoadNames()
    {
        string fileName = Path.GetFileNameWithoutExtension(Application.ExecutablePath) + ".txt";
        string filePath = Path.Combine(Application.StartupPath, fileName);
        string[] names = _nameLoader.LoadNames(filePath);
        if (names is { Length: > 0 })
        {
            _rollService.LoadNames(names);
        }

        if (_rollService.NameCount == 0)
        {
            _rollService.LoadNames(DefaultStudents);
        }
    }

    private void OnNameChangedFromCore(string name)
    {
        if (string.IsNullOrEmpty(name) || IsDisposed || Disposing || !IsHandleCreated)
        {
            return;
        }

        if (InvokeRequired)
        {
            try
            {
                BeginInvoke((Action)(() => UpdateDisplayLabel(name)));
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }

            return;
        }

        UpdateDisplayLabel(name);
    }

    private void UpdateDisplayLabel(string text)
    {
        if (IsDisposed || Disposing || _lblDisplay.IsDisposed)
        {
            return;
        }

        Size measured = TextRenderer.MeasureText(text, _lblDisplay.Font, Size.Empty, TextFormatFlags.SingleLine);
        int newWidth = Math.Max(1, measured.Width);

        _lblDisplay.Text = text;
        _lblDisplay.SetBounds((ClientSize.Width - newWidth) / 2, _lblDisplay.Top, newWidth, _lblDisplay.Height);
    }

    private void OnControlButtonClick(object? sender, EventArgs e)
    {
        if (_rollService.IsRolling)
        {
            StopRolling();
        }
        else
        {
            StartRolling();
        }
    }

    private void StartRolling()
    {
        if (_rollService.NameCount == 0)
        {
            MessageBox.Show(
                this,
                "学生名单为空，请先检查同目录下的名单文件。",
                "提示",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        _rollService.StartRolling();
    }

    private void StopRolling()
    {
        _rollService.StopRolling();
    }

    private void OnHomepageClick(object? sender, EventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(HomepageUrl)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(
                this,
                $"无法打开主页：{ex.Message}",
                "提示",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void OnChangeTitleClick(object? sender, EventArgs e)
    {
        using var dialog = new ChangeTitleDialog(Text);
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            Text = dialog.TitleText;
        }
    }

    private static Icon? LoadEmbeddedIcon(Assembly assembly, string resourceName)
    {
        using Stream? stream = assembly.GetManifestResourceStream(resourceName);
        return stream is null ? null : new Icon(stream);
    }

    private static Bitmap? LoadEmbeddedBitmap(Assembly assembly, string resourceName)
    {
        using Stream? stream = assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            return null;
        }

        using Image tempImage = Image.FromStream(stream);
        return new Bitmap(tempImage);
    }
}
