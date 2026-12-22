import tkinter as tk
from tkinter import messagebox
import webbrowser
import sys
import os
class RandomNamePickerUI:
    def __init__(self, root, ctrl):
        self.root = root
        self.ctrl = ctrl
        self.result_label = None
        self.random_label = None
        self.start_button = None
        self.popup_menu = None
    def setup_window(self):
        self.root.title("随机点名器")
        try:
            icon_path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "icons", "app_icon.ico")
            if os.path.exists(icon_path):
                self.root.iconbitmap(icon_path)
        except Exception as e:
            pass
        self.root.geometry("494x72")
        self.root.resizable(False, False)
        self.root.attributes('-topmost', True)
        self.center_window()
        self.root.configure(bg='#FFFFC0')
        self.root.overrideredirect(False)
        self.root.resizable(False, False)
        try:
            import ctypes
            is_64bit = sys.maxsize > 2**32
            hwnd = self.root.winfo_id()
            if is_64bit:
                style = ctypes.windll.user32.GetWindowLongW(hwnd, -16)
                new_style = style & ~0x10000 & ~0x20000
                ctypes.windll.user32.SetWindowLongW(hwnd, -16, new_style)
            else:
                style = ctypes.windll.user32.GetWindowLongA(hwnd, -16)
                new_style = style & ~0x10000 & ~0x20000
                ctypes.windll.user32.SetWindowLongA(hwnd, -16, new_style)
        except:
            pass
    def center_window(self):
        self.root.update_idletasks()
        width = 494
        height = 72
        x = (self.root.winfo_screenwidth() // 2) - (width // 2)
        y = (self.root.winfo_screenheight() // 2) - (height // 2)
        self.root.geometry(f'{width}x{height}+{x}+{y}')
    def create_widgets(self):
        main_frame = tk.Frame(self.root, bg='#FFFFC0')
        main_frame.pack(fill=tk.BOTH, expand=True)
        self.result_label = tk.Label(
            main_frame, 
            text="准备点名", 
            font=("宋体", 42),
            bg='#c0c0ff',
            fg='black',
            relief=tk.FLAT,
            anchor="center"
        )
        self.result_label.place(x=120, y=8, width=225, height=56)
        self.random_label = tk.Label(
            main_frame,
            text="",
            font=("宋体", 22),
            bg='#FFFFC0',
            fg='black'
        )
        self.random_label.place(x=456, y=0, width=17, height=29)
        self.start_button = tk.Button(
            main_frame, 
            text="点",
            command=self.ctrl.toggle_picking,
            font=("宋体", 10),
            relief=tk.RAISED,
            bd=2,
            width=3,
            height=1
        )
        self.start_button.place(x=464, y=40, width=25, height=24)
        self.popup_menu = tk.Menu(self.root, tearoff=0)
        self.popup_menu.add_command(label="名单人数", command=self.show_name_count)
        self.popup_menu.add_separator()
        self.popup_menu.add_command(label="修改标题", command=self.change_title)
        if self.ctrl.history_enabled:
            self.popup_menu.add_separator()
            self.popup_menu.add_command(label="查看点名历史", command=self.show_pick_history)
            self.popup_menu.add_command(label="清空点名历史", command=self.clear_pick_history)
    def create_context_menu(self):
        try:
            self.popup_menu.delete(0, tk.END)
        except:
            self.popup_menu = tk.Menu(self.root, tearoff=0)
        self.popup_menu.add_command(label="名单人数", command=self.show_name_count)
        self.popup_menu.add_separator()
        self.popup_menu.add_command(label="修改标题", command=self.change_title)
        if self.ctrl.history_enabled:
            self.popup_menu.add_separator()
            self.popup_menu.add_command(label="查看点名历史", command=self.show_pick_history)
            self.popup_menu.add_command(label="清空点名历史", command=self.clear_pick_history)
    def show_context_menu(self, event):
        try:
            self.popup_menu.tk_popup(event.x_root, event.y_root)
        finally:
            self.popup_menu.grab_release()
    def update_result(self, text):
        if self.result_label is not None:
            self.result_label.config(text=text)
    def set_start_button_text(self, text):
        if self.start_button is not None:
            self.start_button.config(text=text)
    def bind_events(self):
        self.root.bind('<Key>', self.on_key_press)
        self.root.bind('<Button-3>', self.show_context_menu)
    def open_config(self):
        config_window = tk.Toplevel(self.root)
        config_window.title("配置")
        config_window.geometry("256x449")
        config_window.resizable(False, False)
        config_window.configure(bg='#C0FFC0')
        config_window.update_idletasks()
        x = (config_window.winfo_screenwidth() // 2) - (256 // 2)
        y = (config_window.winfo_screenheight() // 2) - (449 // 2)
        config_window.geometry(f'256x449+{x}+{y}')
        list_frame = tk.Frame(config_window, bg='#FFFFC0')
        list_frame.place(x=5, y=6, width=129, height=436)
        list_label = tk.Label(
            list_frame, 
            text="姓名列表", 
            font=("宋体", 12, "bold"),
            bg='#FFFFC0'
        )
        list_label.pack(anchor=tk.W, padx=5, pady=5)
        listbox_frame = tk.Frame(list_frame, bg='#FFFFC0')
        listbox_frame.pack(fill=tk.BOTH, expand=True, padx=5, pady=5)
        scrollbar = tk.Scrollbar(listbox_frame)
        scrollbar.pack(side=tk.RIGHT, fill=tk.Y)
        name_listbox = tk.Listbox(
            listbox_frame, 
            yscrollcommand=scrollbar.set,
            font=("宋体", 10),
            bg='#FFFFC0',
            selectmode=tk.SINGLE,
            relief=tk.SUNKEN,
            bd=2,
            highlightthickness=0
        )
        name_listbox.pack(side=tk.LEFT, fill=tk.BOTH, expand=True)
        scrollbar.config(command=name_listbox.yview)
        for i, name in enumerate(self.ctrl.names):
            name_listbox.insert(tk.END, f"{i+1}  {name}")
        right_frame = tk.Frame(config_window, bg='#C0FFC0')
        right_frame.place(x=140, y=6, width=110, height=436)
        mode_label = tk.Label(
            right_frame, 
            text="点名模式:\n全部人员",
            font=("宋体", 12, "bold"),
            bg='#C0FFC0',
            fg='black',
            justify=tk.CENTER
        )
        mode_label.place(x=10, y=60, width=90, height=60)
        help_button = tk.Button(
            right_frame, 
            text="?", 
            command=self.show_help,
            font=("宋体", 10),
            bg='#FFFFC0',
            relief=tk.RAISED,
            bd=2,
            highlightthickness=0,
            width=3,
            height=1
        )
        help_button.place(x=160, y=8, width=33, height=33)
        button_frame = tk.Frame(right_frame, bg='#C0FFC0')
        button_frame.place(x=10, y=420, width=130, height=20)
        save_button = tk.Button(
            button_frame, 
            text="保存参数", 
            command=lambda: self.save_config(config_window),
            font=("宋体", 8),
            bg='#FFFFC0',
            relief=tk.RAISED,
            bd=2,
            highlightthickness=0,
            width=12
        )
        save_button.pack(pady=2)
        random_button = tk.Button(
            button_frame, 
            text="随机抽取参数", 
            command=lambda: messagebox.showinfo("提示", "当前模式为全部人员，无需设置参数"),
            font=("宋体", 8),
            bg='#FFFFC0',
            relief=tk.RAISED,
            bd=2,
            highlightthickness=0,
            width=12
        )
        random_button.pack(pady=2)
    def save_config(self, window):
        try:
            messagebox.showinfo("提示", "配置已保存")
            window.destroy()
        except Exception as e:
            messagebox.showerror("错误", f"保存配置失败: {str(e)}")
    def show_help(self):
        help_text = """使用说明：
1. 点击\"点\"按钮开始随机点名
2. 再次点击\"停\"按钮停止点名并显示结果
3. 点击\"配置\"按钮可以查看点名模式
4. 右键点击窗口可以打开菜单
5. 选择\"名单人数\"可以查看名单总人数和历史记录数量
6. 选择\"查看点名历史\"可以查看最近点名的学生
7. 选择\"清空点名历史\"可以清空所有点名记录
8. 按F12功能键可以开关历史记录功能

点名策略说明：
- 当历史记录功能启用时，程序会记录最近10次点名的学生
- 点名时会优先选择不在历史记录中的学生
- 如果所有学生都在历史记录中，则清空历史记录重新选择
- 点名过程中会降低历史记录中学生的显示频率
- 当历史记录功能禁用时，点名完全随机，不考虑历史记录"""
        messagebox.showinfo("使用说明", help_text)
    def change_title(self):
        dialog = tk.Toplevel(self.root)
        dialog.title("修改标题")
        dialog.geometry("603x106")
        dialog.resizable(False, False)
        dialog.update_idletasks()
        x = (dialog.winfo_screenwidth() // 2) - (603 // 2)
        y = (dialog.winfo_screenheight() // 2) - (106 // 2)
        dialog.geometry(f'603x106+{x}+{y}')
        main_frame = tk.Frame(dialog)
        main_frame.pack(fill=tk.BOTH, expand=True)
        title_entry = tk.Entry(main_frame, width=50)
        title_entry.place(x=15, y=35, width=450, height=30)
        title_entry.insert(0, self.root.title())
        ok_button = tk.Button(
            main_frame, 
            text="确定", 
            command=lambda: self.apply_title(title_entry.get(), dialog),
            width=15
        )
        ok_button.place(x=475, y=15, width=120, height=35)
        cancel_button = tk.Button(
            main_frame, 
            text="取消", 
            command=dialog.destroy,
            width=15
        )
        cancel_button.place(x=475, y=60, width=120, height=35)
    def apply_title(self, title, dialog):
        self.root.title(title)
        dialog.destroy()
    def show_name_count(self):
        total_count = len(self.ctrl.names)
        if self.ctrl.history_enabled:
            history_count = len(self.ctrl.pick_history)
            message = f"名单总人数：{total_count}人\n"
            message += f"历史记录：{history_count}人\n"
            message += f"历史记录功能：启用"
        else:
            message = f"名单总人数：{total_count}人\n"
            message += f"历史记录功能：禁用"
        messagebox.showinfo("名单人数", message)
    def show_pick_history(self):
        if not self.ctrl.pick_history:
            messagebox.showinfo("点名历史", "当前没有点名历史记录")
            return
        history_text = "最近点名的学生（按时间顺序）：\n\n"
        for i, name in enumerate(reversed(self.ctrl.pick_history), 1):
            history_text += f"{i}. {name}\n"
        messagebox.showinfo("点名历史", history_text)
    def clear_pick_history(self):
        if not self.ctrl.pick_history:
            messagebox.showinfo("提示", "当前没有点名历史记录")
            return
        result = messagebox.askyesno("确认", "确定要清空所有点名历史记录吗？")
        if result:
            self.ctrl.pick_history = []
            messagebox.showinfo("提示", "点名历史记录已清空")
    def open_homepage(self):
        webbrowser.open("http://hi.baidu.com/penglaoshi")
    def on_key_press(self, event):
        if event.keysym == 'space':
            self.ctrl.toggle_picking()
        if event.keysym == 'F12':
            self.ctrl.toggle_history_feature()
    def update_window_position(self):
        self.root.after(1000, self.update_window_position)
