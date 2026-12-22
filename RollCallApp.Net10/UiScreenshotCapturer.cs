using System.Drawing.Imaging;
using System.Text;
using RollCallCore;

namespace RollCallApp.Net10;

/// <summary>
/// Captures real WinForms UI screenshots offscreen via <see cref="Control.DrawToBitmap"/>.
/// </summary>
internal static class UiScreenshotCapturer
{
    private static readonly string[] FallbackStudents =
    [
        "苏玉婷", "陈思枚", "陈文俊", "黄馨莹", "覃庞鑫", "徐婧雯",
        "古思帆", "何杰睿", "赖欣雨", "王云龙", "陈诗雨", "蔡朝然"
    ];

    public static int CaptureAll(string outputDirectory, string? rosterFilePath)
    {
        Directory.CreateDirectory(outputDirectory);
        RosterEntry[] sampleRoster = LoadSampleRoster(rosterFilePath);

        using (var service = new MemoryRollCallService())
        {
            var store = new InMemoryRosterStore(sampleRoster);
            using var mainForm = new MainForm(service, store);
            mainForm.PauseEdgeAutoHide();
            CaptureForm(mainForm, Path.Combine(outputDirectory, "winforms_main_idle.png"), closeAfter: false);

            mainForm.SetDisplayTextForCapture("苏玉婷");
            CaptureForm(mainForm, Path.Combine(outputDirectory, "winforms_main_selected.png"), closeAfter: true);
        }

        using (var rosterForm = new RosterManagerForm(sampleRoster, fileExists: true))
        {
            CaptureForm(rosterForm, Path.Combine(outputDirectory, "winforms_roster_manager.png"), closeAfter: false);
            rosterForm.SetFilterForCapture(string.Empty, onlyExcluded: true);
            CaptureForm(rosterForm, Path.Combine(outputDirectory, "winforms_roster_excluded_only.png"), closeAfter: true);
        }

        using (var titleDialog = new ChangeTitleDialog("随机点名助手"))
        {
            CaptureForm(titleDialog, Path.Combine(outputDirectory, "winforms_change_title.png"), closeAfter: true);
        }

        return 0;
    }

    private static RosterEntry[] LoadSampleRoster(string? rosterFilePath)
    {
        RosterEntry[] loaded = [];
        if (!string.IsNullOrWhiteSpace(rosterFilePath) && File.Exists(rosterFilePath))
        {
            loaded = new TextFileNameLoader().LoadRoster(rosterFilePath).Entries;
        }

        if (loaded.Length == 0)
        {
            loaded = FallbackStudents.Select(name => new RosterEntry(name, false)).ToArray();
        }

        if (loaded.Any(e => e.IsExcluded))
        {
            return loaded;
        }

        return loaded.Select(e =>
            e.Name is "陈文俊" or "王云龙"
                ? e.WithExcluded(true)
                : e).ToArray();
    }

    private static void CaptureForm(Form form, string filePath, bool closeAfter)
    {
        if (!form.Visible)
        {
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(40, 40);
            form.TopMost = false;
            form.Show();
        }

        form.Refresh();
        Application.DoEvents();

        int width = Math.Max(1, form.Width);
        int height = Math.Max(1, form.Height);
        using var bitmap = new Bitmap(width, height);
        form.DrawToBitmap(bitmap, new Rectangle(0, 0, width, height));
        bitmap.Save(filePath, ImageFormat.Png);

        if (closeAfter)
        {
            form.Close();
            Application.DoEvents();
        }
    }

    private sealed class InMemoryRosterStore(RosterEntry[] entries) : IRosterStore
    {
        private readonly RosterEntry[] _entries = entries;

        public string[] LoadNames(string filePath) =>
            _entries.Where(e => !e.IsExcluded).Select(e => e.Name).ToArray();

        public RosterFileData LoadRoster(string filePath) =>
            new(_entries, fileExists: true, new UTF8Encoding(false), "\r\n");

        public void SaveRoster(string filePath, IEnumerable<RosterEntry> entries, Encoding? encoding = null, string? newLine = null)
        {
        }
    }
}
