using System.Windows.Forms.VisualStyles;
using RollCallCore;

namespace RollCallApp.Net10;

/// <summary>
/// PerMonitorV2 DPI-aware roster management dialog preserving the classic WinForms palette.
/// </summary>
internal sealed class RosterManagerForm : Form
{
    private static readonly Color WindowBgColor = ColorTranslator.FromOle(0xC0FFFF);
    private static readonly Color SummaryBgColor = ColorTranslator.FromOle(0xFFC0C0);
    private static readonly Color ActiveSummaryTextColor = Color.Black;
    private static readonly Color AlertSummaryTextColor = Color.FromArgb(180, 30, 30);
    private static readonly Color IndexTextColor = Color.FromArgb(112, 112, 112);
    private static readonly Color ExcludedTextColor = Color.FromArgb(145, 145, 145);
    private static readonly Color ExcludedBadgeColor = Color.FromArgb(196, 43, 28);

    private readonly List<RosterEntry> _workingEntries;
    private readonly bool _fileExists;
    private readonly Font _uiFont;
    private readonly Font _summaryFont;
    private readonly Font _rowFont;
    private readonly Font _badgeFont;
    private readonly Font _hintFont;
    private readonly SolidBrush _excludedBgBrush;
    private readonly SolidBrush _excludedSelectedBgBrush;
    private readonly SolidBrush _selectedBgBrush;
    private readonly SolidBrush _normalBgBrush;
    private readonly Pen _separatorPen;
    private readonly Pen _strikePen;

    private readonly Label _lblSummary;
    private readonly TextBox _txtSearch;
    private readonly CheckBox _chkOnlyExcluded;
    private readonly ListBox _lstRoster;
    private readonly Button _btnRestoreAll;
    private readonly Button _btnSave;
    private readonly Button _btnCancel;
    private readonly Label _lblHint;
    private bool _resourcesDisposed;

    public RosterManagerForm(IEnumerable<RosterEntry> entries, bool fileExists, Icon? windowIcon = null)
    {
        ArgumentNullException.ThrowIfNull(entries);

        _workingEntries = entries
            .Where(e => e is not null && !string.IsNullOrWhiteSpace(e.Name))
            .Select(e => new RosterEntry(e.Name.Trim(), e.IsExcluded))
            .ToList();
        _fileExists = fileExists;

        SuspendLayout();

        _uiFont = new Font("宋体", 9F, FontStyle.Regular, GraphicsUnit.Point, 134);
        _summaryFont = new Font("宋体", 10.5F, FontStyle.Regular, GraphicsUnit.Point, 134);
        _rowFont = new Font("宋体", 10.5F, FontStyle.Regular, GraphicsUnit.Point, 134);
        _badgeFont = new Font("宋体", 8.5F, FontStyle.Regular, GraphicsUnit.Point, 134);
        _hintFont = new Font("宋体", 8.5F, FontStyle.Regular, GraphicsUnit.Point, 134);

        _excludedBgBrush = new SolidBrush(Color.FromArgb(255, 240, 240));
        _excludedSelectedBgBrush = new SolidBrush(Color.FromArgb(244, 223, 223));
        _selectedBgBrush = new SolidBrush(Color.FromArgb(221, 238, 255));
        _normalBgBrush = new SolidBrush(Color.White);
        _separatorPen = new Pen(Color.FromArgb(239, 239, 239));
        _strikePen = new Pen(Color.FromArgb(204, 48, 48), 1.5F);

        Text = "名册管理";
        BackColor = WindowBgColor;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(380, 480);
        Font = _uiFont;

        if (windowIcon is not null)
        {
            Icon = windowIcon;
        }

        _lblSummary = new Label
        {
            Left = 12,
            Top = 10,
            Width = 356,
            Height = 30,
            BackColor = SummaryBgColor,
            BorderStyle = BorderStyle.FixedSingle,
            TextAlign = System.Drawing.ContentAlignment.MiddleCenter,
            Font = _summaryFont
        };

        var lblSearch = new Label
        {
            Text = "搜索：",
            Left = 12,
            Top = 54,
            Width = 42,
            Height = 18,
            BackColor = Color.Transparent,
            Font = _uiFont
        };

        _txtSearch = new TextBox
        {
            Left = 54,
            Top = 50,
            Width = 212,
            Height = 22,
            PlaceholderText = "输入姓名筛选...",
            Font = _uiFont
        };
        _txtSearch.TextChanged += OnFilterChanged;

        _chkOnlyExcluded = new CheckBox
        {
            Text = "仅看已划掉",
            Left = 274,
            Top = 52,
            Width = 96,
            Height = 20,
            BackColor = Color.Transparent,
            Font = _uiFont
        };
        _chkOnlyExcluded.CheckedChanged += OnFilterChanged;

        _lstRoster = new ListBox
        {
            Left = 12,
            Top = 82,
            Width = 356,
            Height = 326,
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = LogicalToDeviceUnits(28),
            IntegralHeight = false,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.White,
            Font = _rowFont
        };
        _lstRoster.DrawItem += OnRosterDrawItem;
        _lstRoster.MouseDown += OnRosterMouseDown;
        _lstRoster.KeyDown += OnRosterKeyDown;

        _btnRestoreAll = new Button
        {
            Text = "全部恢复",
            Left = 12,
            Top = 418,
            Width = 86,
            Height = 28,
            Font = _uiFont
        };
        _btnRestoreAll.Click += OnRestoreAllClick;

        _btnSave = new Button
        {
            Text = "保存",
            Left = 216,
            Top = 418,
            Width = 72,
            Height = 28,
            DialogResult = DialogResult.OK,
            Font = _uiFont
        };

        _btnCancel = new Button
        {
            Text = "取消",
            Left = 296,
            Top = 418,
            Width = 72,
            Height = 28,
            DialogResult = DialogResult.Cancel,
            Font = _uiFont
        };

        _lblHint = new Label
        {
            Text = _fileExists
                ? "点击姓名可划掉/恢复，保存后以 # 注释写回原名单文件"
                : "点击姓名可划掉/恢复，保存后将生成并写入同目录名单文件",
            Left = 12,
            Top = 454,
            Width = 356,
            Height = 18,
            BackColor = Color.Transparent,
            ForeColor = Color.FromArgb(95, 95, 95),
            Font = _hintFont
        };

        Controls.AddRange([_lblSummary, lblSearch, _txtSearch, _chkOnlyExcluded, _lstRoster, _btnRestoreAll, _btnSave, _btnCancel, _lblHint]);

        AcceptButton = _btnSave;
        CancelButton = _btnCancel;

        ResumeLayout(false);
        PerformLayout();

        RefreshList(false);
    }

    public RosterEntry[] GetUpdatedRoster() => [.. _workingEntries];

    internal void SetFilterForCapture(string searchText, bool onlyExcluded)
    {
        _txtSearch.Text = searchText;
        _chkOnlyExcluded.Checked = onlyExcluded;
        RefreshList(false);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        _lstRoster.ItemHeight = Math.Max(20, LogicalToDeviceUnits(28));
        _lstRoster.Invalidate();
    }

    private void OnFilterChanged(object? sender, EventArgs e) => RefreshList(false);

    private void OnRestoreAllClick(object? sender, EventArgs e)
    {
        for (int i = 0; i < _workingEntries.Count; i++)
        {
            if (_workingEntries[i].IsExcluded)
            {
                _workingEntries[i] = _workingEntries[i].WithExcluded(false);
            }
        }

        RefreshList(true);
    }

    private void OnRosterMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        int index = _lstRoster.IndexFromPoint(e.Location);
        if (index >= 0 && index < _lstRoster.Items.Count)
        {
            ToggleItemAt(index);
        }
    }

    private void OnRosterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space && _lstRoster.SelectedIndex >= 0)
        {
            ToggleItemAt(_lstRoster.SelectedIndex);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
    }

    private void ToggleItemAt(int listIndex)
    {
        if (_lstRoster.Items[listIndex] is not RosterRowItem row)
        {
            return;
        }

        int originalIndex = row.OriginalIndex;
        if (originalIndex < 0 || originalIndex >= _workingEntries.Count)
        {
            return;
        }

        _workingEntries[originalIndex] = _workingEntries[originalIndex].WithExcluded(!_workingEntries[originalIndex].IsExcluded);
        RefreshList(true, listIndex);
    }

    private void RefreshList(bool preservePosition, int preferredSelectedIndex = -1)
    {
        int savedTopIndex = preservePosition ? _lstRoster.TopIndex : 0;
        int savedSelectedIndex = preferredSelectedIndex >= 0 ? preferredSelectedIndex : (preservePosition ? _lstRoster.SelectedIndex : -1);

        string keyword = _txtSearch.Text.Trim();
        bool onlyExcluded = _chkOnlyExcluded.Checked;

        _lstRoster.BeginUpdate();
        try
        {
            _lstRoster.Items.Clear();
            for (int i = 0; i < _workingEntries.Count; i++)
            {
                RosterEntry entry = _workingEntries[i];
                if (onlyExcluded && !entry.IsExcluded)
                {
                    continue;
                }

                string displayIndex = (i + 1).ToString("D2");
                if (keyword.Length > 0 &&
                    !entry.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase) &&
                    !displayIndex.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                _lstRoster.Items.Add(new RosterRowItem(i, displayIndex, entry));
            }

            if (_lstRoster.Items.Count > 0)
            {
                if (savedSelectedIndex >= 0)
                {
                    _lstRoster.SelectedIndex = Math.Min(savedSelectedIndex, _lstRoster.Items.Count - 1);
                }

                if (preservePosition && savedTopIndex >= 0)
                {
                    _lstRoster.TopIndex = Math.Min(savedTopIndex, _lstRoster.Items.Count - 1);
                }
            }
        }
        finally
        {
            _lstRoster.EndUpdate();
        }

        UpdateSummary();
    }

    private void UpdateSummary()
    {
        int total = _workingEntries.Count;
        int excluded = _workingEntries.Count(e => e.IsExcluded);
        int active = total - excluded;

        _lblSummary.Text = $"共 {total} 人  |  参与抽取 {active} 人  |  已划掉 {excluded} 人";
        _lblSummary.ForeColor = active == 0 ? AlertSummaryTextColor : ActiveSummaryTextColor;
        _btnRestoreAll.Enabled = excluded > 0;
    }

    private void OnRosterDrawItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _lstRoster.Items.Count || _lstRoster.Items[e.Index] is not RosterRowItem row)
        {
            return;
        }

        bool isSelected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
        bool isExcluded = row.Entry.IsExcluded;
        Graphics g = e.Graphics;
        Rectangle bounds = e.Bounds;

        int padX = LogicalToDeviceUnits(8);
        int gapX = LogicalToDeviceUnits(6);
        int indexWidth = LogicalToDeviceUnits(28);
        int badgeWidth = LogicalToDeviceUnits(64);
        int badgePadRight = LogicalToDeviceUnits(6);

        SolidBrush bgBrush = isExcluded
            ? (isSelected ? _excludedSelectedBgBrush : _excludedBgBrush)
            : (isSelected ? _selectedBgBrush : _normalBgBrush);
        g.FillRectangle(bgBrush, bounds);
        g.DrawLine(_separatorPen, bounds.Left, bounds.Bottom - 1, bounds.Right, bounds.Bottom - 1);

        CheckBoxState checkState = isExcluded ? CheckBoxState.UncheckedNormal : CheckBoxState.CheckedNormal;
        Size glyphSize = CheckBoxRenderer.GetGlyphSize(g, checkState);
        int cbLeft = bounds.Left + padX;
        int cbTop = bounds.Top + (bounds.Height - glyphSize.Height) / 2;
        CheckBoxRenderer.DrawCheckBox(g, new Point(cbLeft, cbTop), checkState);

        int idxLeft = cbLeft + glyphSize.Width + gapX;
        var idxRect = new Rectangle(idxLeft, bounds.Top, indexWidth, bounds.Height);
        TextRenderer.DrawText(
            g,
            row.DisplayIndex,
            _rowFont,
            idxRect,
            isExcluded ? ExcludedTextColor : IndexTextColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

        int badgeReserve = isExcluded ? badgeWidth : padX;
        int nameLeft = idxLeft + indexWidth;
        int nameWidth = Math.Max(10, bounds.Right - nameLeft - badgeReserve);
        var nameRect = new Rectangle(nameLeft, bounds.Top, nameWidth, bounds.Height);
        TextRenderer.DrawText(
            g,
            row.Entry.Name,
            _rowFont,
            nameRect,
            isExcluded ? ExcludedTextColor : Color.Black,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        if (isExcluded)
        {
            Size measuredName = TextRenderer.MeasureText(g, row.Entry.Name, _rowFont, new Size(nameWidth, bounds.Height), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            int lineEndX = Math.Min(bounds.Right - badgeReserve - LogicalToDeviceUnits(4), nameLeft + Math.Max(measuredName.Width + LogicalToDeviceUnits(10), LogicalToDeviceUnits(80)));
            int midY = bounds.Top + bounds.Height / 2;
            g.DrawLine(_strikePen, nameLeft - LogicalToDeviceUnits(2), midY, lineEndX, midY);

            var badgeRect = new Rectangle(bounds.Right - badgeWidth + LogicalToDeviceUnits(4), bounds.Top, badgeWidth - badgePadRight - LogicalToDeviceUnits(4), bounds.Height);
            TextRenderer.DrawText(
                g,
                "[已划掉]",
                _badgeFont,
                badgeRect,
                ExcludedBadgeColor,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    protected override void Dispose(bool disposing)
    {
        bool shouldDispose = disposing && !_resourcesDisposed;
        if (shouldDispose)
        {
            _resourcesDisposed = true;
        }

        base.Dispose(disposing);

        if (shouldDispose)
        {
            _strikePen.Dispose();
            _separatorPen.Dispose();
            _normalBgBrush.Dispose();
            _selectedBgBrush.Dispose();
            _excludedSelectedBgBrush.Dispose();
            _excludedBgBrush.Dispose();
            _hintFont.Dispose();
            _badgeFont.Dispose();
            _rowFont.Dispose();
            _summaryFont.Dispose();
            _uiFont.Dispose();
        }
    }

    private sealed class RosterRowItem(int originalIndex, string displayIndex, RosterEntry entry)
    {
        public int OriginalIndex { get; } = originalIndex;
        public string DisplayIndex { get; } = displayIndex;
        public RosterEntry Entry { get; } = entry;

        public override string ToString() => $"{DisplayIndex} {Entry.Name}";
    }
}
