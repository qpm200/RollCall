using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using System.Windows.Forms.VisualStyles;
using RollCallCore;

namespace RollCallApp
{
    /// <summary>
    /// 轻量纯净版名册管理窗口（延续复古浅黄/淡紫 WinForms 风格）。
    /// </summary>
    public sealed class RosterManagerForm : Form
    {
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

        private Label _lblSummary;
        private TextBox _txtSearch;
        private CheckBox _chkOnlyExcluded;
        private ListBox _lstRoster;
        private Button _btnRestoreAll;
        private Button _btnSave;
        private Button _btnCancel;
        private Label _lblHint;
        private bool _resourcesDisposed;

        private static readonly Color WindowBgColor = ColorTranslator.FromOle(0xC0FFFF);
        private static readonly Color SummaryBgColor = ColorTranslator.FromOle(0xFFC0C0);
        private static readonly Color ActiveSummaryTextColor = Color.Black;
        private static readonly Color AlertSummaryTextColor = Color.FromArgb(180, 30, 30);
        private static readonly Color IndexTextColor = Color.FromArgb(112, 112, 112);
        private static readonly Color ExcludedTextColor = Color.FromArgb(145, 145, 145);
        private static readonly Color ExcludedBadgeColor = Color.FromArgb(196, 43, 28);

        public RosterManagerForm(IEnumerable<RosterEntry> entries, bool fileExists, Icon windowIcon = null)
        {
            _workingEntries = (entries ?? Enumerable.Empty<RosterEntry>())
                .Where(e => e != null && !string.IsNullOrWhiteSpace(e.Name))
                .Select(e => new RosterEntry(e.Name.Trim(), e.IsExcluded))
                .ToList();
            _fileExists = fileExists;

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

            if (windowIcon != null)
            {
                this.Icon = windowIcon;
            }

            InitializeComponent();
            RefreshList(false);
        }

        public RosterEntry[] GetUpdatedRoster()
        {
            return _workingEntries.ToArray();
        }

        private void InitializeComponent()
        {
            this.SuspendLayout();

            this.Text = "名册管理";
            this.BackColor = WindowBgColor;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.ShowInTaskbar = false;
            this.TopMost = true;
            this.ClientSize = new Size(380, 480);
            this.Font = _uiFont;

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
            this.Controls.Add(_lblSummary);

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
            this.Controls.Add(lblSearch);

            _txtSearch = new TextBox
            {
                Left = 54,
                Top = 50,
                Width = 212,
                Height = 22,
                Font = _uiFont
            };
#if !NET40
            _txtSearch.PlaceholderText = "输入姓名筛选...";
#endif
            _txtSearch.TextChanged += OnFilterChanged;
            this.Controls.Add(_txtSearch);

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
            this.Controls.Add(_chkOnlyExcluded);

            _lstRoster = new ListBox
            {
                Left = 12,
                Top = 82,
                Width = 356,
                Height = 326,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = 28,
                IntegralHeight = false,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.White,
                Font = _rowFont
            };
            _lstRoster.DrawItem += OnRosterDrawItem;
            _lstRoster.MouseDown += OnRosterMouseDown;
            _lstRoster.KeyDown += OnRosterKeyDown;
            this.Controls.Add(_lstRoster);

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
            this.Controls.Add(_btnRestoreAll);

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
            this.Controls.Add(_btnSave);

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
            this.Controls.Add(_btnCancel);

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
            this.Controls.Add(_lblHint);

            this.AcceptButton = _btnSave;
            this.CancelButton = _btnCancel;

            this.ResumeLayout(false);
        }

        private void OnFilterChanged(object sender, EventArgs e)
        {
            RefreshList(false);
        }

        private void OnRestoreAllClick(object sender, EventArgs e)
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

        private void OnRosterMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;

            int index = _lstRoster.IndexFromPoint(e.Location);
            if (index >= 0 && index < _lstRoster.Items.Count)
            {
                ToggleItemAt(index);
            }
        }

        private void OnRosterKeyDown(object sender, KeyEventArgs e)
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
            var row = _lstRoster.Items[listIndex] as RosterRowItem;
            if (row == null) return;

            int originalIndex = row.OriginalIndex;
            if (originalIndex < 0 || originalIndex >= _workingEntries.Count) return;

            _workingEntries[originalIndex] = _workingEntries[originalIndex].WithExcluded(!_workingEntries[originalIndex].IsExcluded);
            RefreshList(true, listIndex);
        }

        private void RefreshList(bool preservePosition, int preferredSelectedIndex = -1)
        {
            int savedTopIndex = preservePosition ? _lstRoster.TopIndex : 0;
            int savedSelectedIndex = preferredSelectedIndex >= 0 ? preferredSelectedIndex : (preservePosition ? _lstRoster.SelectedIndex : -1);

            string keyword = (_txtSearch.Text ?? string.Empty).Trim();
            bool onlyExcluded = _chkOnlyExcluded.Checked;

            _lstRoster.BeginUpdate();
            try
            {
                _lstRoster.Items.Clear();
                for (int i = 0; i < _workingEntries.Count; i++)
                {
                    RosterEntry entry = _workingEntries[i];
                    if (onlyExcluded && !entry.IsExcluded) continue;

                    string displayIndex = (i + 1).ToString("D2");
                    if (!string.IsNullOrEmpty(keyword))
                    {
                        bool matchName = entry.Name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0;
                        bool matchIndex = displayIndex.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!matchName && !matchIndex) continue;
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
            int excluded = 0;
            for (int i = 0; i < total; i++)
            {
                if (_workingEntries[i].IsExcluded) excluded++;
            }
            int active = total - excluded;

            _lblSummary.Text = string.Format("共 {0} 人  |  参与抽取 {1} 人  |  已划掉 {2} 人", total, active, excluded);
            _lblSummary.ForeColor = active == 0 ? AlertSummaryTextColor : ActiveSummaryTextColor;
            _btnRestoreAll.Enabled = excluded > 0;
        }

        private void OnRosterDrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _lstRoster.Items.Count) return;

            var row = _lstRoster.Items[e.Index] as RosterRowItem;
            if (row == null) return;

            bool isSelected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            bool isExcluded = row.Entry.IsExcluded;
            Graphics g = e.Graphics;
            Rectangle bounds = e.Bounds;

            SolidBrush bgBrush = isExcluded
                ? (isSelected ? _excludedSelectedBgBrush : _excludedBgBrush)
                : (isSelected ? _selectedBgBrush : _normalBgBrush);
            g.FillRectangle(bgBrush, bounds);
            g.DrawLine(_separatorPen, bounds.Left, bounds.Bottom - 1, bounds.Right, bounds.Bottom - 1);

            CheckBoxState checkState = isExcluded ? CheckBoxState.UncheckedNormal : CheckBoxState.CheckedNormal;
            Size glyphSize = CheckBoxRenderer.GetGlyphSize(g, checkState);
            int cbLeft = bounds.Left + 8;
            int cbTop = bounds.Top + (bounds.Height - glyphSize.Height) / 2;
            CheckBoxRenderer.DrawCheckBox(g, new Point(cbLeft, cbTop), checkState);

            int idxLeft = cbLeft + glyphSize.Width + 6;
            var idxRect = new Rectangle(idxLeft, bounds.Top, 28, bounds.Height);
            TextRenderer.DrawText(
                g,
                row.DisplayIndex,
                _rowFont,
                idxRect,
                isExcluded ? ExcludedTextColor : IndexTextColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

            int badgeReserve = isExcluded ? 64 : 8;
            int nameLeft = idxLeft + 28;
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
                int lineEndX = Math.Min(bounds.Right - badgeReserve - 4, nameLeft + Math.Max(measuredName.Width + 10, 80));
                int midY = bounds.Top + bounds.Height / 2;
                g.DrawLine(_strikePen, nameLeft - 2, midY, lineEndX, midY);

                var badgeRect = new Rectangle(bounds.Right - 60, bounds.Top, 54, bounds.Height);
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

        private sealed class RosterRowItem
        {
            public int OriginalIndex { get; }
            public string DisplayIndex { get; }
            public RosterEntry Entry { get; }

            public RosterRowItem(int originalIndex, string displayIndex, RosterEntry entry)
            {
                OriginalIndex = originalIndex;
                DisplayIndex = displayIndex;
                Entry = entry;
            }

            public override string ToString()
            {
                return DisplayIndex + " " + Entry.Name;
            }
        }
    }
}
