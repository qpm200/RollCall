#ifndef SourceDir
  #define SourceDir "..\..\artifacts\RollCall-winui3-win-x64-self-contained"
#endif

#ifndef OutputDir
  #define OutputDir "..\..\artifacts\RollCall-winui3-win-x64-installer"
#endif

#ifndef AppVersion
  #define AppVersion "3.0.0"
#endif

#define MyAppName "随机点名助手"
#define MyAppDisplayName "随机点名助手 (WinUI 3)"
#define MyAppPublisher "陈消元"
#define MyAppExeName "随机点名助手.exe"
#define MyRosterFileName "随机点名助手.txt"

[Setup]
AppId={{B7D9F3A2-6C4E-4E91-9A2B-5F8D1E3C7A90}
AppName={#MyAppDisplayName}
AppVersion={#AppVersion}
AppVerName={#MyAppDisplayName} {#AppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
OutputDir={#OutputDir}
OutputBaseFilename=RollCall-WinUI3-Setup-x64
SetupIconFile=..\..\RollCallApp\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppDisplayName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes
CloseApplications=yes
RestartApplications=no
ChangesAssociations=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Default.isl"

[LangOptions]
LanguageName=简体中文
LanguageID=$0804
LanguageCodePage=936

[Messages]
SetupAppTitle=安装 - {#MyAppDisplayName}
SetupWindowTitle=安装 - %1
UninstallAppTitle=卸载 - {#MyAppDisplayName}
UninstallAppFullTitle=卸载 %1
ButtonNext=下一步(&N) >
ButtonBack=< 上一步(&B)
ButtonCancel=取消
ButtonInstall=安装(&I)
ButtonFinish=完成(&F)
ButtonYes=是(&Y)
ButtonNo=否(&N)
WelcomeLabel1=欢迎使用 [name] 安装向导
WelcomeLabel2=将在您的计算机中安装 [name/ver]（现代 WinUI 3 版）。%n%n本程序内置 .NET 10 与 Windows App SDK 运行时，无需额外安装依赖。%n建议在继续前关闭正在运行的随机点名助手。
WizardSelectDir=选择安装位置
SelectDirDesc=您希望将 [name] 安装到何处？
SelectDirLabel3=安装程序将把 [name] 安装到以下文件夹中。
WizardSelectTasks=选择附加任务
SelectTasksDesc=您希望安装程序执行哪些附加操作？
SelectTasksLabel2=请选择在安装 [name] 时希望执行的附加任务，然后单击“下一步”。
WizardReady=准备安装
ReadyLabel1=安装程序已准备好在您的计算机上安装 [name]。
ReadyLabel2a=单击“安装”继续此安装过程；如果要查看或更改任何设置，请单击“上一步”。
WizardInstalling=正在安装
InstallingLabel=正在将 [name] 安装到您的计算机，请稍候...
FinishedHeadingLabel=[name] 安装向导已完成
FinishedLabelNoIcons=安装程序已在您的计算机上完成 [name] 的安装。
FinishedLabel=安装程序已在您的计算机上完成 [name] 的安装。您可以通过桌面或开始菜单快捷方式启动应用。
StatusExtractFiles=正在释放程序文件...
StatusCreateIcons=正在创建快捷方式...
StatusCreateRegistryEntries=正在写入系统注册表...
StatusSavingUninstall=正在注册卸载信息...
ConfirmUninstall=确定要从您的计算机完全卸载 %1 及其程序文件吗？（您的学生名单文件将被保留。）
UninstalledAll=%1 已成功从您的计算机中移除。

[CustomMessages]
chinesesimplified.CreateDesktopIcon=创建桌面快捷方式(&D)
chinesesimplified.AutoStart=开机自动启动随机点名助手(&A)
chinesesimplified.AdditionalIcons=快捷方式：
chinesesimplified.StartupOptions=启动选项：
chinesesimplified.LaunchProgram=立即启动 {#MyAppDisplayName}
chinesesimplified.EditRosterShortcut=编辑学生名单

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "autostart"; Description: "{cm:AutoStart}"; GroupDescription: "{cm:StartupOptions}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "{#MyRosterFileName}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#SourceDir}\{#MyRosterFileName}"; DestDir: "{app}"; Flags: ignoreversion onlyifdoesntexist uninsneveruninstall; Permissions: users-modify

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\app.ico"
Name: "{group}\{cm:EditRosterShortcut}"; Filename: "{app}\{#MyRosterFileName}"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\app.ico"; Tasks: desktopicon

[Registry]
Root: HKA; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "RollCallWinUI3"; ValueData: """{app}\{#MyAppExeName}"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram}"; Flags: nowait postinstall skipifsilent
