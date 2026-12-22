using System.ComponentModel;

namespace RollCallApp.Net10;

/// <summary>
/// Dialog for editing the main window title.
/// </summary>
internal sealed class ChangeTitleDialog : Form
{
    private readonly Font _uiFont;
    private readonly TextBox _txtTitle;
    private readonly Button _btnOk;
    private readonly Button _btnCancel;
    private bool _disposed;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string TitleText => _txtTitle.Text;

    public ChangeTitleDialog(string currentTitle)
    {
        SuspendLayout();

        _uiFont = new Font("宋体", 9F, FontStyle.Regular, GraphicsUnit.Point, 134);

        Text = "修改标题";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(402, 71);
        Font = _uiFont;

        _txtTitle = new TextBox
        {
            Left = 8,
            Top = 24,
            Width = 297,
            Height = 25,
            Text = currentTitle ?? string.Empty
        };

        _btnOk = new Button
        {
            Text = "确定",
            Left = 312,
            Top = 8,
            Width = 81,
            Height = 25,
            DialogResult = DialogResult.OK
        };

        _btnCancel = new Button
        {
            Text = "取消",
            Left = 312,
            Top = 40,
            Width = 81,
            Height = 25,
            DialogResult = DialogResult.Cancel
        };

        Controls.AddRange([_txtTitle, _btnOk, _btnCancel]);

        AcceptButton = _btnOk;
        CancelButton = _btnCancel;

        ResumeLayout(false);
        PerformLayout();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _txtTitle.SelectAll();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && !_disposed)
        {
            _disposed = true;
            _uiFont.Dispose();
        }
    }
}
