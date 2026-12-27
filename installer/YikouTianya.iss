; AI最不可替代的关系 动态桌面 安装包
; 与「科学CAD CS16」安装包约定一致：仅当前用户、中文向导、只出 Inno 单文件安装包。
; 程序本体：dist\AI最不可替代的关系.exe（由 scripts\make-bundle.ps1 生成）
#define MyAppName "AI最不可替代的关系 开源客户端"
#define MyAppVersion "1.1.35-open"
#define MyAppPublisher "kexuezhuangxiu.com"
; 相对脚本目录推导路径，不写死盘符/目录，便于在其它机器构建
#define SrcDir AddBackslash(SourcePath) + "..\dist"
; 素材快照目录：由 scripts\打包.ps1 每次打包前从 assets\videos 镜像过来，避免边补图边打包导致半成品
#define VideoSrc AddBackslash(SourcePath) + "..\dist\_pack_videos"
; 安装包输出目录：默认项目上级的 打包区\AI最不可替代的关系（与旧布局一致）
#define SetupDir AddBackslash(SourcePath) + "..\..\打包区\AI最不可替代的关系_开源客户端"

; 编译期断言：exe 必须先由 make-bundle.ps1 组装出来
#if FileExists(SrcDir + "\AI最不可替代的关系.exe") == 0
  #error "找不到 dist\AI最不可替代的关系.exe，请先运行 scripts\make-bundle.ps1"
#endif

[Setup]
; 独立 AppId，可与其它软件并存、各自卸载；保持与旧版一致以支持覆盖升级
AppId={{B1E6F0A2-7C4D-4A92-9E38-5D2F1C7B9A64}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
VersionInfoVersion=1.1.35.0
AppPublisher={#MyAppPublisher}
AppPublisherURL=https://kexuezhuangxiu.com
AppSupportURL=https://kexuezhuangxiu.com
; 开源客户端使用独立安装目录与 AppId，不覆盖私有完整版；安装目录与 AppData 数据/素材目录统一使用品牌名 AI Most Irreplaceable Relationship
DefaultDirName={localappdata}\AI Most Irreplaceable Relationship\Desktop
DisableDirPage=yes
; 升级时强制使用新的品牌目录，不继承旧版 YiKouTianYaOpen 安装路径
UsePreviousAppDir=no
DefaultGroupName={#MyAppName}
UsePreviousGroup=no
PrivilegesRequired=lowest
OutputDir={#SetupDir}
OutputBaseFilename=AI最不可替代的关系_开源客户端_v{#MyAppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayName={#MyAppName}
UninstallDisplayIcon={app}\AI最不可替代的关系.exe
SetupIconFile=..\src\YiKouTianYa.Saver\Assets\app.ico
CloseApplications=yes
RestartApplications=no
CloseApplicationsFilter=一口甜雅.exe,赛博陪伴.exe,AI最不可替代的关系.exe
ShowLanguageDialog=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "installer_lang\ChineseSimplified.isl"

[Dirs]
; 素材目录：安装后即创建，用户把 MP4 / JPG / PNG 放进来即可
Name: "{localappdata}\AI Most Irreplaceable Relationship\videos"
; 互动动作目录（图片/短视频，鼠标点击/左右移动时触发）
Name: "{localappdata}\AI Most Irreplaceable Relationship\videos\reactions"

[InstallDelete]
; 覆盖升级时清理旧品牌 exe 与旧开始菜单分组
Type: files; Name: "{app}\赛博陪伴.exe"
Type: files; Name: "{app}\一口甜雅.exe"
Type: filesandordirs; Name: "{userprograms}\一口甜雅"
Type: filesandordirs; Name: "{userprograms}\赛博陪伴"
; 迁移到新品牌目录后清理旧版开源客户端独立安装目录（不动与私有完整版共享的 YiKouTianYa 数据目录）
Type: filesandordirs; Name: "{localappdata}\YiKouTianYaOpen"
; 覆盖升级时清理跨屏注视判废图（仅保留 a07/a09/a11/a13 有效视角）
Type: files; Name: "{localappdata}\AI Most Irreplaceable Relationship\videos\gaze_cross\gaze_a01_x15y7.png"
Type: files; Name: "{localappdata}\AI Most Irreplaceable Relationship\videos\gaze_cross\gaze_a03_x15y1.png"
Type: files; Name: "{localappdata}\AI Most Irreplaceable Relationship\videos\gaze_cross\gaze_a05_x11y0.png"
Type: files; Name: "{localappdata}\AI Most Irreplaceable Relationship\videos\gaze_cross\gaze_a15_x12y6.png"
Type: files; Name: "{localappdata}\AI Most Irreplaceable Relationship\videos\gaze_cross\gaze_front.png"

[Files]
Source: "{#SrcDir}\AI最不可替代的关系.exe"; DestDir: "{app}"; Flags: ignoreversion
; 随包素材（没有素材时 skipifsourcedoesntexist 跳过，不报错）
Source: "{#VideoSrc}\*"; DestDir: "{localappdata}\AI Most Irreplaceable Relationship\videos"; Flags: ignoreversion recursesubdirs createallsubdirs skipifsourcedoesntexist

[Tasks]
Name: "autostart"; Description: "开机自动启动「AI最不可替代的关系」动态桌面"; GroupDescription: "启动选项："

[Registry]
; 开机自启：只在勾了任务时写，卸载时清掉本安装包写入的这一项
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "YiKouTianYa"; ValueData: """{app}\AI最不可替代的关系.exe"" --desktop"; Flags: uninsdeletevalue; Tasks: autostart

[Icons]
Name: "{group}\AI最不可替代的关系（启动动态桌面）"; Filename: "{app}\AI最不可替代的关系.exe"; Parameters: "--desktop"; WorkingDir: "{app}"
Name: "{group}\AI最不可替代的关系 设置"; Filename: "{app}\AI最不可替代的关系.exe"; Parameters: "--settings"; WorkingDir: "{app}"
Name: "{group}\素材目录"; Filename: "{localappdata}\AI Most Irreplaceable Relationship\videos"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"

[Run]
Filename: "{app}\AI最不可替代的关系.exe"; Parameters: "--desktop"; Description: "立即启动「AI最不可替代的关系」动态桌面（托盘图标可设置/退出）"; Flags: nowait postinstall skipifsilent
; 开机自启单通道：--autostart-install 写 HKCU Run 并清理历史遗留的启动文件夹快捷方式与登录计划任务
Filename: "{app}\AI最不可替代的关系.exe"; Parameters: "--autostart-install"; Flags: runhidden; Tasks: autostart
; 未勾选开机自启时，清理旧版本可能残留的自启项
Filename: "{app}\AI最不可替代的关系.exe"; Parameters: "--autostart-remove"; Flags: runhidden; Tasks: not autostart

[UninstallRun]
Filename: "{app}\AI最不可替代的关系.exe"; Parameters: "--autostart-remove"; Flags: runhidden; RunOnceId: "RemoveAutoStartTask"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"
Type: files; Name: "{userstartup}\AI最不可替代的关系.lnk"
Type: files; Name: "{userstartup}\赛博陪伴.lnk"
Type: files; Name: "{userstartup}\一口甜雅.lnk"
