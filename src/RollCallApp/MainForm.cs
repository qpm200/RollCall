
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using RollCallCore;

namespace RollCallApp
{
    /// <summary>
    /// 随机点名助手应用程序的主窗体。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 该窗体提供以下核心功能：
    /// <list type="bullet">
    ///   <item><description>从外部文本文件加载学生名单</description></item>
    ///   <item><description>随机滚动显示学生姓名</description></item>
    ///   <item><description>窗口置顶显示</description></item>
    ///   <item><description>窗口边缘自动隐藏与显示</description></item>
    ///   <item><description>自定义窗口标题</description></item>
    /// </list>
    /// </para>
    /// <para>
    /// 使用方法：点击"点"按钮开始滚动，再次点击停止并显示最终结果。
    /// </para>
    /// <para>
    /// 核心点名逻辑（滚动、防连续重复及彩蛋规则）由 <see cref="MemoryRollCallService"/> 处理。
    /// </para>
    /// </remarks>
    public partial class MainForm : Form
    {
        #region 私有字段

        /// <summary>
        /// 边缘检测定时器，用于监测鼠标位置并控制窗口隐藏/显示。
        /// </summary>
        private Timer edgeTimer;

        /// <summary>
        /// 指示窗口是否处于隐藏状态。
        /// </summary>
        private bool isHidden = false;

        /// <summary>
        /// 当前隐藏的边缘位置（0=左边缘，1=右边缘，2=上边缘，-1=未隐藏）。
        /// </summary>
        private int hiddenEdge = -1;

        /// <summary>
        /// 窗口隐藏时保留的可见边距（像素）。
        /// </summary>
        private const int HIDE_MARGIN = 5;

        /// <summary>
        /// 鼠标触发窗口显示的距离阈值（像素）。
        /// </summary>
        private const int SHOW_THRESHOLD = 50;

        /// <summary>
        /// 用于显示学生姓名的主显示标签。
        /// </summary>
        private Label lblDisplay;

        /// <summary>
        /// 用于显示当前索引的标签（调试用）。
        /// </summary>
        private Label lblIndex;

        /// <summary>
        /// 控制按钮，用于启动/停止滚动。
        /// </summary>
        private Button btnControl;

        /// <summary>
        /// 右键上下文菜单。
        /// </summary>
        private ContextMenuStrip contextMenu;

        #endregion

        #region Win32 API 声明

        /// <summary>
        /// 设置窗口的位置、大小和Z序。
        /// </summary>
        /// <param name="hWnd">窗口句柄。</param>
        /// <param name="hWndInsertAfter">在Z序中位于此窗口之前的窗口句柄。</param>
        /// <param name="X">窗口左上角的X坐标。</param>
        /// <param name="Y">窗口左上角的Y坐标。</param>
        /// <param name="cx">窗口宽度。</param>
        /// <param name="cy">窗口高度。</param>
        /// <param name="uFlags">窗口大小和定位标志。</param>
        /// <returns>如果成功返回true，否则返回false。</returns>
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        /// <summary>
        /// 置顶窗口句柄常量。
        /// </summary>
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        /// <summary>
        /// 保持当前窗口大小的标志。
        /// </summary>
        private const uint SWP_NOSIZE = 0x0001;

        /// <summary>
        /// 保持当前窗口位置的标志。
        /// </summary>
        private const uint SWP_NOMOVE = 0x0002;

        /// <summary>
        /// 显示窗口的标志。
        /// </summary>
        private const uint SWP_SHOWWINDOW = 0x0040;

        /// <summary>
        /// 获取当前鼠标光标位置。
        /// </summary>
        /// <param name="lpPoint">接收光标位置的POINT结构。</param>
        /// <returns>如果成功返回true，否则返回false。</returns>
        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        /// <summary>
        /// 销毁由 <see cref="Bitmap.GetHicon"/> 等函数创建的图标句柄，释放 GDI 资源。
        /// </summary>
        /// <param name="hIcon">要销毁的图标句柄。</param>
        /// <returns>如果成功返回true，否则返回false。</returns>
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        /// <summary>
        /// 表示二维空间中的X和Y坐标的点结构。
        /// </summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            /// <summary>
            /// 点的X坐标。
            /// </summary>
            public int X;

            /// <summary>
            /// 点的Y坐标。
            /// </summary>
            public int Y;
        }

        #endregion

        #region Core wiring
        private IRollCallService rollService;
        private IRosterStore rosterStore;
        private string rosterFilePath;
        private Encoding rosterEncoding = new UTF8Encoding(false);
        private string rosterNewLine = "\r\n";
        private bool rosterFileExists;

        private void SetupCore()
        {
            // Initialize the RollCall core with an in-memory implementation from RollCallCore
            rollService = new MemoryRollCallService();
            rosterStore = new TextFileNameLoader();
            rollService.NameChanged += OnNameChangedFromCore;
        }

        private void LoadNamesFromFileAndFeedCore()
        {
            if (rollService == null || rosterStore == null) return;
            string fileName = Path.GetFileNameWithoutExtension(Application.ExecutablePath) + ".txt";
            rosterFilePath = Path.Combine(Application.StartupPath, fileName);
            RosterFileData fileData = rosterStore.LoadRoster(rosterFilePath);
            rosterEncoding = fileData.DetectedEncoding;
            rosterNewLine = fileData.NewLine;
            rosterFileExists = fileData.FileExists;

            if (fileData.Entries.Length > 0)
            {
                rollService.LoadRoster(fileData.Entries);
            }

            if (rollService.TotalRosterCount == 0)
            {
                rollService.LoadNames(new[] { "张三", "李四", "王五", "赵六", "钱七", "孙八", "周九", "吴十" });
            }
        }

        private void OnNameChangedFromCore(string name)
        {
            if (string.IsNullOrEmpty(name) || this.IsDisposed || this.Disposing) return;
            if (this.InvokeRequired)
            {
                try
                {
                    this.BeginInvoke(new Action<string>(UpdateDisplayLabel), name);
                }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
                return;
            }
            UpdateDisplayLabel(name);
        }
        #endregion

        #region 构造函数

        /// <summary>
        /// 初始化 <see cref="MainForm"/> 类的新实例。
        /// </summary>
        /// <remarks>
        /// 构造函数执行以下初始化操作：
        /// <list type="number">
        ///   <item><description>初始化窗体组件</description></item>
        ///   <item><description>设置界面布局</description></item>
        ///   <item><description>初始化核心点名服务</description></item>
        ///   <item><description>加载学生名单并注入核心服务</description></item>
        ///   <item><description>初始化边缘检测定时器</description></item>
        /// </list>
        /// </remarks>
        public MainForm()
        {
            InitializeComponent();
            SetupLayout();
            SetupCore();
            LoadNamesFromFileAndFeedCore();
            SetupTimers();
        }

        #endregion

        #region 初始化方法

        /// <summary>
        /// 初始化窗体组件，设置窗体基本属性和上下文菜单。
        /// </summary>
        /// <remarks>
        /// 设置内容包括：
        /// <list type="bullet">
        ///   <item><description>窗体标题、背景色、边框样式</description></item>
        ///   <item><description>窗体大小和起始位置</description></item>
        ///   <item><description>从嵌入资源加载应用图标</description></item>
        ///   <item><description>创建右键上下文菜单</description></item>
        /// </list>
        /// </remarks>
        private void InitializeComponent()
        {
            this.Text = "随机点名助手";
            this.BackColor = ColorTranslator.FromOle(0xC0FFFF);
            this.FormBorderStyle = FormBorderStyle.FixedSingle;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.ClientSize = new Size(494, 72);
            this.Font = new Font("宋体", 9F, FontStyle.Regular, GraphicsUnit.Point, 134);

            try
            {
                var assembly = Assembly.GetExecutingAssembly();
                var resourceNames = assembly.GetManifestResourceNames();
                var iconResource = resourceNames.FirstOrDefault(n => n.Contains("app_icon"));

                if (iconResource != null)
                {
                    using (var stream = assembly.GetManifestResourceStream(iconResource))
                    {
                        if (stream != null)
                        {
                            using (var bitmap = new Bitmap(stream))
                            {
                                IntPtr hIcon = bitmap.GetHicon();
                                try
                                {
                                    using (var tempIcon = Icon.FromHandle(hIcon))
                                    {
                                        this.Icon = (Icon)tempIcon.Clone();
                                    }
                                }
                                finally
                                {
                                    DestroyIcon(hIcon);
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
            }

            contextMenu = new ContextMenuStrip();
            var menuManageRoster = new ToolStripMenuItem("名册管理...", null, OnManageRosterClick);
            var menuSeparator = new ToolStripSeparator();
            var menuChangeTitle = new ToolStripMenuItem("改变标题", null, OnChangeTitleClick);
            var menuHomepage = new ToolStripMenuItem("作者主页", null, OnHomepageClick);
            contextMenu.Items.AddRange(new ToolStripItem[] { menuManageRoster, menuSeparator, menuChangeTitle, menuHomepage });
            this.ContextMenuStrip = contextMenu;
        }

        /// <summary>
        /// 重写窗体加载事件，设置窗口置顶。
        /// </summary>
        /// <param name="e">包含事件数据的 <see cref="EventArgs"/>。</param>
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            SetWindowPos(this.Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        }

        /// <summary>
        /// 设置界面布局，创建并配置所有控件。
        /// </summary>
        /// <remarks>
        /// 创建以下控件：
        /// <list type="bullet">
        ///   <item><description>lblDisplay - 主显示标签，用于显示学生姓名</description></item>
        ///   <item><description>lblIndex - 索引标签，用于调试显示</description></item>
        ///   <item><description>btnControl - 控制按钮，用于启动/停止滚动</description></item>
        /// </list>
        /// </remarks>
        private void SetupLayout()
        {
            lblDisplay = new Label
            {
                Text = "准备点名",
                BackColor = ColorTranslator.FromOle(0xFFC0C0),
                Top = 8,
                Height = 56,
                TextAlign = ContentAlignment.MiddleCenter,
                AutoSize = true,
                Font = new Font("宋体", 42F, FontStyle.Regular, GraphicsUnit.Point, 134)
            };
            this.Controls.Add(lblDisplay);

            UpdateDisplayLabel("准备点名");

            lblIndex = new Label
            {
                Text = "0",
                Left = 456,
                Top = 0,
                Width = 17,
                Height = 29,
                Visible = false,
                TextAlign = ContentAlignment.MiddleCenter,
                AutoSize = true,
                Font = new Font("宋体", 21.75F, FontStyle.Regular, GraphicsUnit.Point, 134)
            };
            this.Controls.Add(lblIndex);

            btnControl = new Button
            {
                Text = "点",
                Left = 464,
                Top = 40,
                Width = 25,
                Height = 24,
                TabIndex = 0,
                FlatStyle = FlatStyle.Standard,
                Font = new Font("宋体", 9F, FontStyle.Regular, GraphicsUnit.Point, 134),
                TextAlign = ContentAlignment.MiddleCenter
            };

            try
            {
                var assembly = Assembly.GetExecutingAssembly();
                var resourceNames = assembly.GetManifestResourceNames();
                var imageResource = resourceNames.FirstOrDefault(n => n.Contains("button_icon") || n.Contains("QQ20260320"));

                if (imageResource != null)
                {
                    using (var stream = assembly.GetManifestResourceStream(imageResource))
                    {
                        if (stream != null)
                        {
                            using (var tempImage = Image.FromStream(stream))
                            {
                                btnControl.Image = new Bitmap(tempImage);
                                btnControl.ImageAlign = ContentAlignment.MiddleCenter;
                            }
                        }
                    }
                }
            }
            catch
            {
            }

            btnControl.Click += BtnControl_Click;
            this.Controls.Add(btnControl);
        }

        /// <summary>
        /// 初始化并配置边缘检测定时器。
        /// </summary>
        /// <remarks>
        /// 创建边缘检测定时器（间隔1000毫秒）；滚动计时由 <see cref="MemoryRollCallService"/> 负责。
        /// </remarks>
        private void SetupTimers()
        {
            edgeTimer = new Timer { Interval = 1000 };
            edgeTimer.Tick += EdgeTimer_Tick;
            edgeTimer.Start();
        }

        #endregion

        #region 滚动控制方法

        /// <summary>
        /// 更新显示标签的文本内容并自动调整位置居中。
        /// </summary>
        /// <param name="text">要显示的文本内容。</param>
        /// <remarks>
        /// 该方法会根据文本长度自动调整标签宽度，并保持水平居中。
        /// </remarks>
        private void UpdateDisplayLabel(string text)
        {
            if (this.IsDisposed || this.Disposing || lblDisplay == null || lblDisplay.IsDisposed) return;

            lblDisplay.Text = text;
            lblDisplay.AutoSize = true;
            lblDisplay.Refresh();

            int newWidth = lblDisplay.PreferredWidth;
            lblDisplay.AutoSize = false;
            lblDisplay.Width = newWidth;

            lblDisplay.Left = (this.ClientSize.Width - newWidth) / 2;
        }

        /// <summary>
        /// 控制按钮的点击事件处理程序，切换滚动状态。
        /// </summary>
        /// <param name="sender">事件源。</param>
        /// <param name="e">事件数据。</param>
        private void BtnControl_Click(object sender, EventArgs e)
        {
            if (rollService != null && rollService.IsRolling)
            {
                StopRolling();
            }
            else
            {
                StartRolling();
            }
        }

        /// <summary>
        /// 开始滚动显示学生姓名。
        /// </summary>
        /// <remarks>
        /// 委托 <see cref="MemoryRollCallService"/> 开始滚动；如果学生名单为空，显示提示信息并返回。
        /// </remarks>
        private void StartRolling()
        {
            if (rollService == null)
            {
                SetupCore();
                LoadNamesFromFileAndFeedCore();
            }
            if (rollService == null) return;
            if (rollService.NameCount == 0)
            {
                string message = rollService.TotalRosterCount > 0
                    ? "当前所有学生均已被划掉，请右键打开“名册管理”恢复后再点名。"
                    : "学生名单为空，请先检查同目录下的名单文件。";
                MessageBox.Show(message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            rollService.StartRolling();
        }

        /// <summary>
        /// 停止滚动并显示最终选中的学生姓名。
        /// </summary>
        /// <remarks>
        /// 委托 <see cref="MemoryRollCallService"/> 执行停止逻辑及最终选择算法（含防连续重复及彩蛋规则），
        /// 结果通过 <see cref="IRollCallService.NameChanged"/> 事件更新到界面。
        /// </remarks>
        private void StopRolling()
        {
            rollService?.StopRolling();
        }

        #endregion

        #region 边缘隐藏功能

        /// <summary>
        /// 边缘检测定时器的Tick事件处理程序，检测鼠标位置并控制窗口隐藏/显示。
        /// </summary>
        /// <param name="sender">事件源。</param>
        /// <param name="e">事件数据。</param>
        /// <remarks>
        /// <para>
        /// 隐藏逻辑：
        /// <list type="bullet">
        ///   <item><description>窗口位于屏幕左边缘且鼠标移到右侧时隐藏</description></item>
        ///   <item><description>窗口位于屏幕右边缘且鼠标移到左侧时隐藏</description></item>
        ///   <item><description>窗口位于屏幕上边缘且鼠标移到下方时隐藏</description></item>
        /// </list>
        /// </para>
        /// <para>
        /// 显示逻辑：当鼠标移动到距离屏幕边缘50像素范围内时显示窗口。
        /// </para>
        /// </remarks>
        private void EdgeTimer_Tick(object sender, EventArgs e)
        {
            try
            {
                GetCursorPos(out POINT cursorPos);

                Rectangle screenBounds = Screen.PrimaryScreen.Bounds;
                Rectangle formBounds = this.Bounds;

                int formBottom = formBounds.Bottom;
                int formRight = formBounds.Right;
                int formLeft = formBounds.Left;
                int formTop = formBounds.Top;

                bool cursorBelowForm = cursorPos.Y > formBottom;
                bool cursorRightOfForm = cursorPos.X > formRight;
                bool cursorLeftOfForm = cursorPos.X < formLeft;

                if (!isHidden)
                {
                    bool shouldHideTop = formTop <= 0 && cursorBelowForm;
                    bool shouldHideLeft = formLeft <= 0 && cursorRightOfForm;
                    bool shouldHideRight = formRight >= screenBounds.Width && cursorLeftOfForm;

                    if (shouldHideTop)
                    {
                        HideToEdge(2);
                    }
                    else if (shouldHideLeft)
                    {
                        HideToEdge(0);
                    }
                    else if (shouldHideRight)
                    {
                        HideToEdge(1);
                    }
                }
                else
                {
                    bool shouldShow = false;

                    switch (hiddenEdge)
                    {
                        case 0:
                            shouldShow = cursorPos.X <= SHOW_THRESHOLD &&
                                         cursorPos.Y >= formTop &&
                                         cursorPos.Y <= formBottom;
                            break;
                        case 1:
                            shouldShow = cursorPos.X >= screenBounds.Width - SHOW_THRESHOLD &&
                                         cursorPos.Y >= formTop &&
                                         cursorPos.Y <= formBottom;
                            break;
                        case 2:
                            shouldShow = cursorPos.Y <= SHOW_THRESHOLD &&
                                         cursorPos.X >= formLeft &&
                                         cursorPos.X <= formRight;
                            break;
                    }

                    if (shouldShow)
                    {
                        ShowFromEdge();
                    }
                }
            }
            catch
            {
            }
        }

        /// <summary>
        /// 将窗口隐藏到指定的屏幕边缘。
        /// </summary>
        /// <param name="edge">边缘位置：0=左边缘，1=右边缘，2=上边缘。</param>
        /// <remarks>
        /// 窗口隐藏时保留5像素的可见边距，便于用户识别窗口位置。
        /// </remarks>
        private void HideToEdge(int edge)
        {
            hiddenEdge = edge;
            isHidden = true;

            switch (edge)
            {
                case 0:
                    this.Left = -(this.Width - HIDE_MARGIN);
                    break;
                case 1:
                    this.Left = Screen.PrimaryScreen.Bounds.Width - HIDE_MARGIN;
                    break;
                case 2:
                    this.Top = -(this.Height - HIDE_MARGIN);
                    break;
            }
        }

        /// <summary>
        /// 将窗口从隐藏的边缘恢复显示。
        /// </summary>
        /// <remarks>
        /// 根据之前隐藏的边缘位置，将窗口恢复到屏幕相应边缘的可见位置。
        /// </remarks>
        private void ShowFromEdge()
        {
            isHidden = false;

            switch (hiddenEdge)
            {
                case 0:
                    this.Left = 0;
                    break;
                case 1:
                    this.Left = Screen.PrimaryScreen.Bounds.Width - this.Width;
                    break;
                case 2:
                    this.Top = 0;
                    break;
            }

            hiddenEdge = -1;
        }

        #endregion

        #region 菜单事件处理

        /// <summary>
        /// "名册管理"菜单项的点击事件处理程序。
        /// </summary>
        /// <param name="sender">事件源。</param>
        /// <param name="e">事件数据。</param>
        private void OnManageRosterClick(object sender, EventArgs e)
        {
            if (rollService == null || rosterStore == null)
            {
                SetupCore();
                LoadNamesFromFileAndFeedCore();
            }

            if (rollService == null || rosterStore == null) return;

            if (rollService.IsRolling)
            {
                StopRolling();
            }

            if (edgeTimer != null)
            {
                edgeTimer.Stop();
            }

            try
            {
                using (var dialog = new RosterManagerForm(rollService.GetRoster(), rosterFileExists, this.Icon))
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK)
                    {
                        return;
                    }

                    RosterEntry[] updated = dialog.GetUpdatedRoster();
                    rollService.LoadRoster(updated);

                    if (lblDisplay != null &&
                        lblDisplay.Text != "准备点名" &&
                        (rollService.NameCount == 0 || !updated.Any(entry => !entry.IsExcluded && entry.Name == lblDisplay.Text)))
                    {
                        UpdateDisplayLabel("准备点名");
                    }

                    try
                    {
                        rosterStore.SaveRoster(rosterFilePath, updated, rosterEncoding, rosterNewLine);
                        rosterFileExists = true;
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(
                            this,
                            string.Format("名册已在本次运行中生效，但写回文件失败：\n{0}", ex.Message),
                            "保存提示",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Warning);
                    }
                }
            }
            finally
            {
                if (!this.IsDisposed && !this.Disposing && edgeTimer != null)
                {
                    edgeTimer.Start();
                }
            }
        }

        /// <summary>
        /// "作者主页"菜单项的点击事件处理程序。
        /// </summary>
        /// <param name="sender">事件源。</param>
        /// <param name="e">事件数据。</param>
        private void OnHomepageClick(object sender, EventArgs e)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("http://hi.baidu.com/penglaoshi")
                {
                    UseShellExecute = true
                });
            }
            catch { }
        }

        /// <summary>
        /// "改变标题"菜单项的点击事件处理程序。
        /// </summary>
        /// <param name="sender">事件源。</param>
        /// <param name="e">事件数据。</param>
        private void OnChangeTitleClick(object sender, EventArgs e)
        {
            using (var dialog = new ChangeTitleDialog())
            {
                dialog.TitleText = this.Text;
                if (dialog.ShowDialog() == DialogResult.OK)
                {
                    this.Text = dialog.TitleText;
                }
            }
        }

        #endregion

        #region 重写事件

        /// <summary>
        /// 重写窗体关闭事件，确保定时器和核心服务正确停止并释放。
        /// </summary>
        /// <param name="e">包含关闭原因的 <see cref="FormClosingEventArgs"/>。</param>
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (edgeTimer != null)
            {
                edgeTimer.Stop();
                edgeTimer.Dispose();
                edgeTimer = null;
            }

            if (rollService != null)
            {
                rollService.NameChanged -= OnNameChangedFromCore;
                rollService.CancelRolling();
                rollService.Dispose();
                rollService = null;
            }

            base.OnFormClosing(e);
        }

        #endregion
    }

    /// <summary>
    /// 用于修改主窗体标题的对话框。
    /// </summary>
    /// <remarks>
    /// 提供一个简单的输入对话框，允许用户自定义主窗体的标题文本。
    /// </remarks>
    public class ChangeTitleDialog : Form
    {
        #region 私有字段

        /// <summary>
        /// 标题文本输入框。
        /// </summary>
        private TextBox txtTitle;

        /// <summary>
        /// 确认按钮。
        /// </summary>
        private Button btnOK;

        /// <summary>
        /// 取消按钮。
        /// </summary>
        private Button btnCancel;

        #endregion

        #region 属性

        /// <summary>
        /// 获取或设置对话框中的标题文本。
        /// </summary>
        /// <value>标题文本字符串。</value>
        public string TitleText
        {
            get { return txtTitle.Text; }
            set { txtTitle.Text = value; }
        }

        #endregion

        #region 构造函数

        /// <summary>
        /// 初始化 <see cref="ChangeTitleDialog"/> 类的新实例。
        /// </summary>
        public ChangeTitleDialog()
        {
            InitializeComponent();
        }

        #endregion

        #region 初始化方法

        /// <summary>
        /// 初始化对话框组件，设置窗体属性和控件布局。
        /// </summary>
        /// <remarks>
        /// 创建以下控件：
        /// <list type="bullet">
        ///   <item><description>txtTitle - 标题文本输入框</description></item>
        ///   <item><description>btnOK - 确认按钮，返回 DialogResult.OK</description></item>
        ///   <item><description>btnCancel - 取消按钮，返回 DialogResult.Cancel</description></item>
        /// </list>
        /// </remarks>
        private void InitializeComponent()
        {
            this.Text = "修改标题";
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.StartPosition = FormStartPosition.CenterParent;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.ClientSize = new Size(402, 71);
            this.Font = new Font("宋体", 9F, FontStyle.Regular, GraphicsUnit.Point, 134);

            txtTitle = new TextBox
            {
                Left = 8,
                Top = 24,
                Width = 297,
                Height = 25
            };
            this.Controls.Add(txtTitle);

            btnOK = new Button
            {
                Text = "确定",
                Left = 312,
                Top = 8,
                Width = 81,
                Height = 25,
                DialogResult = DialogResult.OK
            };
            this.Controls.Add(btnOK);

            btnCancel = new Button
            {
                Text = "取消",
                Left = 312,
                Top = 40,
                Width = 81,
                Height = 25,
                DialogResult = DialogResult.Cancel
            };
            this.Controls.Add(btnCancel);

            this.AcceptButton = btnOK;
            this.CancelButton = btnCancel;
        }

        #endregion
    }
}
