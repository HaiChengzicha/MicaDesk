# MicaDesk v1.0.4

面向学生的轻量模块化 Windows 11 半透明桌面工作台（原生 `.NET 8` / `WPF`，零 `WebView2` 常驻，基于 MIT 协议开源）。

所有桌面标签与概览小组件均支持**按需开启、自由排序、零资源浪费**：关闭模块后自动隐藏对应入口（含托盘与拖拽上传入口），并停止后台定时轮询与联网请求。默认仅开启学生高频模块，`网盘` 模块默认关闭（从 v2 升级时，若检测到已有 `server.json` 则自动保留开启）。

当前版本为 `v1.0.4`，可使用 `MicaDesk\publish.ps1` 在本地构建单文件发布程序 `MicaDesk.exe`（构建产物与本地备份已通过 `.gitignore` 排除，不纳入仓库版本控制）。

---

## 核心特性

### 1. 模块化桌面工作台（`DesktopHubWindow`）
- **点击 / 快捷键唤起（无悬停展开）**：支持通过 `Alt+Q`、系统托盘或直接点击桌面卡片唤起；**不会因鼠标经过而自动展开**。
- **超紧凑静息态**：收起时自动隐藏顶栏与底栏、将天气压缩为单行（温度 + 图标 + 日期）、隐藏子卡片标题与辅助按钮，并自动折叠空的今日课程、待办与累计日卡片，只保留最精简的桌面信息。
- **两段式平滑动画（120Hz VSync）**：唤起时由原生 `SetWindowPos` 像素去重驱动窗口平滑展开，随后交错淡入文字与顶/底栏控件；按 `Esc` 或点击外部区域时先淡出细节，再平滑收缩回静息高度并退回桌面底层（可在控制中心一键关闭动效）。
- **极简顶栏**：仅保留左侧 `MicaDesk` 标识与右侧「控制中心」按钮（置顶、锁定位置、重置位置等操作位于右键菜单、系统托盘与控制中心）。
- **纯净半透明玻璃视觉**：
  - 锁定 `8px` 圆角，与 Windows 11 原生 `DWMWCP_ROUND` 窗口裁剪严格一致，消除双层圆角锯齿。
  - 提供**暗色 / 浅色**半透明主题 × 三档通透度（`Crystal` / `Balanced` / `Deep`）× 6 套主题强调色。
  - 移除原生黑色虚线焦点框，隐藏桌面卡片右侧垂直滚动条（保留鼠标滚轮流畅滚动）。
  - 概览页置顶累计日采用无内框扁平设计，双项之间以细竖线分隔。
- **5 大可选模块标签**（底栏按启用模块等宽排布并带滑动指示胶囊，仅开 1 个模块时自动隐藏底栏）：
  - **概览**：天气与日期、今日课程、重点待办、网络环境 & IP、近期节假日/纪念日、置顶累计日（均可独立开关并调整顺序）。
  - **日程**：未来三周网格、月历/时间选择器、DDL 重点标记、子任务管理与 Windows 原生 Toast 提醒。
  - **课表**：周次翻页、星期胶囊与日期显示、「上课中 / 下一节」状态横幅，支持法定节假日自动停课（节假日当天不显示课程）。
  - **倒计时**：支持倒计时、累计日与纪念日三种模式，焦点大卡片 + 紧凑列表。
  - **网盘（默认关闭，按需开启）**：通过 SSH/SFTP 直连 Linux 服务器或 NAS 外接硬盘，支持目录浏览、搜索、上传下载、拖拽上传与原生文件预览。

### 2. 控制中心（`StudioWindow`）
采用 Windows 11 Mica 材质与原生标题栏按钮（`UseAeroCaptionButtons="True"`，支持系统 Snap Layouts 分屏），提供 7 大管理分区（不含首次启动向导，场景预设直接内置于「模块中心」）：

1. **大月历 & 日程**：6×7 全月视图、节假日 `休` / `班` 标识、筛选视图与「清理已完成」。
2. **课程表**：小米课表风格 **7×6 交互式周视图网格**，只需录入一周课表即可按学期自动推算整学期；左侧节次时间列支持点击单独修改，并提供「作息时间」批量编辑 6 大节时间、单门课程自定义起止时间（可选）、单双周与法定节假日自动停课开关。
3. **倒计时 & 纪念日**：集中管理自定义倒计时、累计日、纪念日/生日（支持每年重复）以及年度法定节假日联网同步。
4. **模块中心**：自由开关桌面标签与概览小组件、上下调整概览顺序，并提供 3 套一键场景预设（**极简日程党** / **全能学生党** / **开发者 / 服务器**）。
5. **外观与桌面卡片**：暗色/浅色半透明主题、三档通透度、6 套强调色、卡片宽度滑块（`340`–`420px`）、动画开关、卡片显隐/置顶/锁定/重置位置以及固定天气城市。
6. **服务器与网盘**（仅开启网盘模块时显示）：宽敞的 SSH/SFTP 配置与连接测试表单（密码/私钥口令经 Windows DPAPI 加密）。
7. **系统与数据**：全局快捷键、开机自启、**JSON 一键导出/导入备份**（默认不含 `server.json` SSH 凭据）、数据目录入口与开源许可说明。

---

## 项目结构

```text
MicaDesk/
├── .gitignore                            # Git 忽略规则（排除 bin/obj/exe/本地备份等）
├── MicaDesk.sln                          # Visual Studio 解决方案
├── LICENSE                               # MIT 开源协议
├── README.md                             # 项目说明文档
└── MicaDesk/
    ├── MicaDesk.csproj                   # .NET 8 / WPF / WPF-UI 4.3.0
    ├── app.manifest
    ├── publish.ps1                       # 轻量 / 自包含单文件发布脚本
    ├── App.xaml / App.xaml.cs            # DI 容器、v2→v3 配置迁移、托盘与窗口协调
    ├── Controls/
    │   └── WeatherBackdropControl.cs     # 桌面卡片动态天气背景控件
    ├── Helpers/
    │   ├── FormatHelper.cs
    │   ├── IPopupGuardHost.cs
    │   └── Win32WindowHelper.cs          # 亚克力/Mica、SWP_NOOWNERZORDER 120Hz 窗口缩放
    ├── Models/
    │   ├── AppSettings.cs                # schema v3、模块开关、概览排序、外观配置
    │   ├── CourseScheduleData.cs         # 学期、节次时间、课程模型（含自定义时间与节假日停课）
    │   ├── CountdownItem.cs
    │   ├── ScheduleItem.cs
    │   ├── SpecialDateItem.cs
    │   ├── ServerProfile.cs / ServerMetrics.cs / RemoteDriveItem.cs / RemoteFileItem.cs / TransferProgressInfo.cs
    ├── Resources/
    │   └── MicaDeskStyles.xaml           # 无焦点框样式与按压微动效
    ├── Services/
    │   ├── BackupService.cs              # JSON 导出/导入备份（排除 SSH 凭据）
    │   ├── CourseScheduleStorageService.cs
    │   ├── SettingsService.cs            # SettingsChanged 广播与迁移
    │   ├── ScheduleStorageService.cs / CountdownStorageService.cs / SpecialDateStorageService.cs
    │   ├── DesktopInfoService.cs         # 天气与网络信息
    │   ├── HolidayService.cs             # 法定节假日联网同步与本地缓存
    │   ├── HotkeyAndStartupService.cs / ReminderService.cs / TrayIconService.cs
    │   ├── CredentialVault.cs            # Windows DPAPI 凭据加密
    │   └── SshConnectionService.cs / SftpTransferService.cs / ServerMonitorService.cs / ServerProfileStorageService.cs / FilePreviewService.cs
    ├── ViewModels/
    │   ├── MainViewModel.cs              # 动态标签栏与窗口控制状态
    │   ├── DesktopWidgetViewModel.cs     # 概览数据与零浪费按需刷新
    │   ├── CourseViewModel.cs            # 课表推算、节假日跳过与实时同步
    │   ├── ScheduleViewModel.cs / CountdownViewModel.cs / ServerViewModel.cs
    │   └── StudioViewModel.cs            # 控制中心 7 大分区与 7×6 课表网格交互
    └── Views/
        ├── DesktopHubWindow.xaml(.cs)    # 桌面工作台主窗体与两段式展开/收起动画
        ├── CourseView.xaml(.cs)
        ├── ScheduleView.xaml(.cs)
        ├── CountdownView.xaml(.cs)
        ├── ServerView.xaml(.cs)
        ├── FilePreviewWindow.xaml(.cs)
        └── StudioWindow.xaml(.cs)        # 控制中心（Win11 Mica + 原生标题栏按钮）
```

---

## 日常快捷键与交互

| 操作 | 效果 |
| :--- | :--- |
| `Alt+Q`（可在控制中心自定义） | 唤起 / 收起桌面工作台 |
| 点击桌面卡片 / 系统托盘图标 | 唤起并平滑展开桌面工作台 |
| `Esc` / 点击桌面外部空白处 | 淡出细节并收缩回紧凑静息态，退回桌面底层 |
| 右键桌面卡片 | 立即刷新、开关概览组件、重置位置、打开控制中心或隐藏卡片 |
| 点击顶栏右侧按钮 | 打开控制中心（`StudioWindow`） |
| 拖拽文件到「网盘」标签页 | 自动上传至当前远程目录（仅开启网盘模块时生效） |
| 概览页点击局域网 IP | 复制局域网 IP 到剪贴板 |

---

## 数据存储与隐私说明

所有数据均本地保存于 `%AppData%\MicaDesk\`：

| 文件 | 说明 |
| :--- | :--- |
| `settings.json` | 模块开关、概览排序、外观材质、快捷键、窗口位置与天气城市缓存 |
| `schedules.json` | 日程与子任务 |
| `courses.json` | 学期设置、作息时间、法定节假日停课开关与课程列表 |
| `countdowns.json` | 自定义倒计时与累计日 |
| `special_dates.json` | 自定义纪念日与生日 |
| `server.json` | 可选 SSH 服务器配置（密码 / 私钥口令为 Windows DPAPI 密文） |
| `holidays_YYYY.json` | 年度法定节假日与调休本地缓存 |

外部网络接口仅在对应组件开启时按需调用，不收集或上传任何个人数据：
- 天气预报与城市搜索：`Open-Meteo`（`api.open-meteo.com` / `geocoding-api.open-meteo.com`）
- 公网 IP 与定位（仅在开启网络信息卡片或未固定城市时调用）：`ip-api.com` / `api.ip.sb` / `ipwho.is`
- 法定节假日同步：`timor.tech` / `holiday-cn`（jsDelivr CDN）

---

## 构建与发布

要求：Windows 10 / 11（推荐 Windows 11）、.NET 8 SDK。

```powershell
# 调试构建
dotnet build MicaDesk\MicaDesk.csproj -c Debug --nologo

# 轻量单文件发布（输出到根目录 MicaDesk.exe，需本机已装 .NET 8 Runtime）
powershell -ExecutionPolicy Bypass -File MicaDesk\publish.ps1

# 自包含单文件发布（输出到 MicaDesk\publish-standalone\MicaDesk.exe，免安装 Runtime）
powershell -ExecutionPolicy Bypass -File MicaDesk\publish.ps1 -Standalone
```

---

## 开源协议

本项目基于 [MIT License](LICENSE) 开源。
