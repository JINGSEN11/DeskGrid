<div align="center">

# DeskGrid

**面向 Windows 11（兼顾 Windows 10）的开源轻量桌面整理助手与增强型 Fluent Dock 栏**

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![Version](https://img.shields.io/badge/Version-v0.3.8-0A84FF)](https://github.com/JINGSEN11/DeskGrid/releases)
[![Platform](https://img.shields.io/badge/Platform-Windows%2011%20%7C%2010-0078D4?logo=windows)](https://www.microsoft.com/windows)
[![.NET](https://img.shields.io/badge/.NET-10.0%20LTS-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![Zero Dependencies](https://img.shields.io/badge/Dependencies-Zero%203rd--Party-success)](#技术特点)

简体中文 | [English](README_EN.md)

</div>

---

## 简介

**DeskGrid** 基于 **.NET 10 (LTS) + WPF（原生 Fluent Theme）+ Win32 / DWM / Shell COM** 构建，运行期**零第三方 UI 框架依赖**（且零 WinForms 依赖）。旨在提供原生 Win11 Fluent 毛玻璃质感、空闲零 CPU 占用、低内存常驻、零侵入可逆的桌面分区收纳与多屏悬浮 Dock 交互体验。

## 核心特性

### 桌面分区盒子（混合管理模式）
- **虚拟盒子（Virtual Box）**：存放应用、文件、文件夹或网址的快捷引用，**不挪动磁盘原文件**，移出条目绝不删除源文件；自动按规范化路径查重拦截重复快捷方式。
- **目录映射盒子（Folder Portal Box）**：直接绑定任意本地文件夹（如 `Desktop`、`Downloads` 或项目目录），基于 `FileSystemWatcher` 实时同步变动，支持进入子目录与返回上级，删除默认移入回收站。
- **手动拖拽排序**：虚拟盒子与目录映射盒子均支持内部拖拽图标自由调整顺序（目录映射盒子通过 `CustomItemOrder` 独立持久化排序，不改动磁盘原文件）。
- **卷起 / 悬停展开**：双击标题栏或点击折叠按钮即可卷起为标题栏；鼠标悬停或拖入文件时自动平滑展开。
- **桌面友好体验**：原生 Win11 DWM Acrylic/Mica 毛玻璃、设置页平滑实时全局透明度联动（同时保留单盒 4 档通透度微调）、深浅色自动跟随系统、位置与尺寸锁定、网格与边缘吸附、`Win+D` 免疫、双击桌面空白处一键显隐所有盒子。

### 智能分类引导
- **双桌面全量扫描**：一次性扫描个人桌面与公共桌面 `Public\Desktop`，按扩展名与快捷方式元数据落到九个候选分类，弹窗中逐类展示图标、可编辑盒子名、前 4 个样例条目与项目数角标。
- **四级优先级规则引擎**（`ShortcutClassificationEngine`）：先看 URL 协议（`steam://` / `epic://` / `vscode://` / `cursor://` / `onedrive://` 等），再看解析出的安装路径与网址关键词，再看显示名关键词，最后回落到「常用软件」，从上到下命中即止，避免同名误判。
- **五类快捷方式垂直分类**：游戏与娱乐、开发与工具、外设与系统、办公与网盘、常用软件，内置 30+ 启动器协议与 300+ 路径 / 名称关键词，覆盖 Steam、Epic、WeGame、战网、米哈游、VS Code、JetBrains、GitHub Desktop、OneDrive、网盘客户端等。
- **可扩展规则**：`ShortcutClassificationEngine.Default.WithAdditionalRules(...)` 可在不改引擎源码的前提下追加自有规则，`Priority` 越小越先命中；`Evaluate` 同时返回命中阶段与命中词，便于调试与日志。
- **短词防误判**：两三个字母的短关键词按词边界与上下文校验，`5e` 不会把 `5edit` 之类的东西拉进游戏分类。
- **真实快捷方式解析**：`.lnk` 走 Shell COM 取目标路径与参数，`.url` 解析 `URL=` 与 `WorkingDirectory=`，解析失败时安全回落，绝不因为一个坏快捷方式中断整次扫描。
- **安全无损落盘**：只为勾选的分组创建虚拟盒子，磁盘原文件一律不动；确认后自动隐藏系统原生桌面图标，随时可一键恢复。

### 增强型悬浮 Dock 栏
- **四向停靠与像素级微调**：支持 **屏幕底部 / 顶部 / 左侧 / 右侧** 四向停靠（左右侧自动切换竖排布局、细横分割线与底部紧凑居中时钟），支持 `-500 ~ +500 px` 水平/垂直连续偏移微调与一键归零，并自动安全夹紧防止拖出屏幕外。
- **自适应波浪放大与弹窗方向**：底/顶/左/右四向图标波浪放大与电源菜单、多窗口列表弹窗均自动向屏幕内侧展开，纯 GPU `RenderTransform` 60fps 动效，空闲 0% CPU 占用。
- **双显示层级模式**：支持 **始终悬浮置顶** 与 **仅贴桌面（置于所有窗口下方，免疫 `Win+D`）** 实时免重启切换，并可与四边热区联动实现鼠标触边临时置顶呼出。
- **四段式清晰布局**：`[ 快捷工具区 ] | [ 固定应用 / 文件夹区 ] | [ 当前运行中窗口区 ] | [ 极简自定义时钟 ]`。
- **多显示器显示模式**：支持 **仅主显示器**、**所有显示器**、**跟随鼠标所在屏幕** 三种模式，完整适配混合 DPI 与负坐标副屏，彻底消除跨屏重入与位置漂移。
- **Dock 整体缩放**：支持 `0.70x–1.30x` 连续无级缩放并自动按停靠方向预留内侧放大安全空间。
- **便捷固定与拖拽排序**：支持直接从桌面/资源管理器拖入 `.exe`、`.lnk` 或文件夹固定，支持右键菜单「添加固定应用...」与运行区「固定到 Dock」，并支持固定区图标横向/纵向拖拽排序。
- **极简时钟与快捷电源面板**：支持 24/12 小时制、秒数与日期星期开关（实时联动生效）；点击时钟弹出深色毛玻璃快捷电源控制面板（锁定屏幕、睡眠、带确认防误触的重启与关机）。
- **原生桌面图标隐藏记忆与极速自启**：支持通过 Dock 快捷按钮、托盘或设置页一键隐藏/恢复系统原生桌面图标并持久化记忆；开机自启（`--autostart`）时最早阶段自动轮询就绪并恢复隐藏状态，同时将非首屏图标加载延后至 `ContentRendered` 之后，显著加快启动首屏浮现速度。
- **Win11 25H2 隐藏加固与安全退出恢复**：支持彻底隐藏 Windows 原生任务栏（适配 Win11 25H2 Build 26200 消除底部残影），通过系统托盘或设置页左下角「**安全退出**」关闭时自动恢复系统原生任务栏与桌面图标（同时保留用户的隐藏偏好供下次启动恢复），异常崩溃重启亦会自动检测并恢复。

## 版本更新日志

### v0.4.0

#### 新功能
- **边缘文件暂存屉 Drop Shelf**：将文件、文件夹、图片或文本拖到屏幕左/右边缘即可暂存，贴边呼吸条随时滑出展开，支持全部拖出与自动收起，可配置固定边缘或跟随 Dock 位置自动选择对侧。
  - 临时图片/文本落盘到独立临时目录，清空或退出时自动清理，绝不触碰源文件；单图上限 25MB，超大图片自动拒绝避免卡顿。
  - 触发条采用近乎不可见的命中层，不抢焦点、不拦截边缘正常点击；拖拽快速松手落在触发条上也能正确接收。
- **暂存屉图钉固定（Pin）**：本地文件/文件夹可固定常驻，清空只清未固定项，固定路径持久化到配置，重启后自动恢复并剔除失效路径；固定项优先置顶，重复拖入已固定路径不产生副本。
- **暂存屉双击直接打开**：条目双击即可打开，文件夹进资源管理器，.md/.txt/.docx/.pdf 等文档走系统默认程序；双击不误触发拖拽，路径失效时自动清理该项。
- **Dock Aero Peek 与滚轮切桌面（PR #3）**：Dock 图标悬停预览支持 Aero Peek，Dock 胶囊上滚轮切换虚拟桌面。

#### 修复与优化
- **MSIX 打包应用图标修复**：Microsoft Store 等 MSIX FullTrust 应用的 exe 无内嵌图标，改为解析包清单 AppxManifest.xml 的 Logo 资源，Dock 运行位与固定位均可正确显示图标，不再回退为通用图标；缓存按包隔离，不影响普通 exe 与真 UWP 图标。
- **Win11 隐藏加固**：完善 Win11 隐藏原生任务栏与空 Tooltip 托盘图标处理（PR #3）。
- **内存实测**：Release 静置工作集 23–46MB，空闲裁剪后可压至约 3MB，空闲 CPU 接近 0%。
### v0.3.8
- **新增**：全新自定义开始面板（`StartPanelWindow`，感谢 @PangFayue-stack 的 PR #1）——支持独立应用列表、搜索、已安装应用选择器（`SHGetKnownFolderItem` + `IEnumShellItems` 枚举）、拖拽排序与毛玻璃拖拽预览（FLIP 落位动画）、运行按钮及电源操作；新增「开始菜单」设置项（自定义/原生切换、图标大小 20–44px 滑块）、内置系统应用过滤与「显示系统应用」开关、面板内移除模式（红色减号角标与 `Esc` 退出）；保留原生开始菜单回退并将 Dock 开始按钮移至最左侧快捷工具位。
- **新增**：桌面盒子支持虚拟化列表视图模式与拖拽排序（`DesktopBoxWindow` + `DragReorderCalculator`），并支持配置持久化。
- **修复**：Dock 智能避让（Intellihide）改用点击穿透透明度实现，避免干扰 DWM 置顶层级。
- **修复**：完善 Windows 10 系统托盘兼容——Build < 22621 时回退至原生溢出面板（`NotifyIconOverflowWindow`），在外部点击/失焦时主动收起，并修复鼠标停留在 Dock `^` 按钮上时误收起及初始闪现问题。
- **优化**：开始面板应用选择器改为按 40 项懒加载并限制瞬态图标尺寸（48px）且绕过全局 LRU；`ProcessMemoryTrimmer` 补齐冷却窗口内的延迟内存回收与空闲（≥10s）低开销工作集裁剪。

### v0.3.7
- **新增**：全新自绘毛玻璃系统托盘弹窗（`SystemTrayPopupWindow`），通过后台按需扫描 `Shell_TrayWnd` 与 `TopLevelWindowForOverflowXamlIsland` 双 `DesktopWindowContentBridge` 实现零唤醒枚举与多屏/混合 DPI 精准锚定；支持结合 `NotifyIconSettings`、`KnownFolder`、进程元数据与 48 项有界 LRU `IconSnapshot` 解码渲染高清图标，并为百度网盘等动态纯状态 Tooltip（如「同步成功」）补充存在性校验兜底；提供冷启动降级展示与右上角「原生托盘」逃生舱，失焦即异步销毁原生 HWND 与亚克力表面严守 ~20MB 静置内存。
- **新增**：自绘托盘支持左键零唤醒单击 / 180ms 区分双击激活主窗口、自绘毛玻璃右键菜单（激活主窗口、触发原生右键菜单、打开程序所在位置、带系统安全守卫的结束进程），并在 480ms 短窗口内自动捕获与单次无闪烁拉回飞偏的原生右键菜单（独立 60ms 光标复位、排除 `SysShadow`、动态吸纳合法外部前台 PID、UIPI `ERROR_ACCESS_DENIED` 静默安全退出），DeskGrid 自身托盘项直接在鼠标处原地直出。
- **新增**：多屏副屏 Win（开始菜单）按钮定向弹出——新增 `StartMenuTaskbarMatcher` 按目标显示器 `HMONITOR` / 物理重叠匹配对应任务栏并直接调用副屏 `StartButton` 的 `TogglePattern.Toggle()`，在隐藏原生任务栏状态下无闪烁定向弹出在副屏，无副屏任务栏时平滑降级回 `VK_LWIN`。
- **修复**：原生托盘关闭防反弹隐藏修复，引入 `SystemTrayTaskbarRecoveryCoordinator` 与短生命周期 `SetWinEventHook`，关闭后立即及 150ms / 400ms 分段补刀重隐藏原生任务栏并恢复主屏 Dock 置顶。

### v0.3.6
- **升级**：Dock **智能避让（Intellihide）** 全面升级为基于 `DWMWA_EXTENDED_FRAME_BOUNDS` 的同屏可见窗口区域重叠检测，全面覆盖左右分屏（Snap）、四分屏、窗口拖底与全屏/最大化；自动过滤桌面壳层、任务栏及 IDE 浮窗气泡，修复碰底临时呼出后 250ms 自动回落及弹出层关闭后鼠标静止不回落的问题。
- **新增**：控制中心在「系统任务栏」下方新增同款 **「智能避让」快捷开关**，与设置页双向实时同步，并内置开启避让时的面板防误藏互锁。
- **优化**：托管层与非托管层深度内存瘦身（静置常驻工作集从 **200MB+ 压降至 ~20MB，CPU 0%**）：全面移除全工程 12 处高开销软件 `DropShadowEffect`，改用零离屏 Shader 纹理的双层半透明描边环并收紧透明窗口留白；控制中心失焦后异步释放原生 HWND 与 DWM 合成表面；`ShellIconService` 引入像素级 Pbgra32 面积下采样与 128 条 LRU 上限并清理失效句柄；新增事件驱动工作集裁剪器 `ProcessMemoryTrimmer`（带防抖与 15 秒冷却保护），解决打开系统文件对话框后内存暴涨不回落的问题。

### v0.3.5
- **新增**：Dock 栏右侧新增 **系统托盘（System Tray）入口**（`^` 图标，可在设置页 Dock 栏开关显隐），原生兼容 Windows 11 22H2+ XAML Islands 托盘；隐藏系统任务栏时点击可临时显现主屏任务栏 Peek 并同步展开溢出图标面板，底部 Dock 自动平滑淡出并穿透点击避让，失焦或点击外部区域即刻自动回收与复位，且绝不改动 `taskbar_hidden.flag` 与 `ABS_AUTOHIDE` 状态。
- **修复**：控制中心网络/Wi-Fi 磁贴接入原生 `WlanApi` 与网卡检测（`SystemNetworkService`），已联网时与蓝牙磁贴一致高亮显示并展示连接状态/SSID。
- **修复**：强化文件夹与图标透明背景提取（`IconBitmapConverter` 通过 `GetIconInfo` 直接处理 1-bit `hbmMask` 掩码，并在需要透明通道时拒绝全不透明 32bpp 实底位图以安全回退），消除部分文件夹拖出后图标出现黑底/实色底的问题。
- **修复**：改进隐藏系统任务栏后的最小化窗口追踪逻辑（`WindowTrackabilityFilter` + `IVirtualDesktopManager`），保留当前虚拟桌面中被 DWM 标记 Cloaked 的最小化 UWP/现代应用、隐藏 Owner 最小化主窗体与无标题最小化窗口，同时继续准确过滤最小化到托盘（`SW_HIDE`）与其他虚拟桌面窗口。
- **修复**：修复新建桌面盒子绑定文件夹时误报“请选择一个有效的本地文件夹”的问题，完善路径规范化（清理不可见 Unicode 控制字符、全角引号、`file:///` URI、环境变量、裸盘符与 `.lnk` 目录快捷方式）、已知系统下载目录解析及确认前绑定源刷新。
- **优化**：完善双通道（内置 WMI + 外接 DDC/CI）显示器亮度同步控制与默认配置。

### v0.3.3
- **新增**：DeskGrid 专属风格 **Win11 原生 DWM 亚克力 Bento 控制中心（`ControlCenterWindow`）**——采用 `DWMSBT_TRANSIENTWINDOW` 亚克力毛玻璃、`DWMWCP_ROUND` 原生圆角与 `1px #33FFFFFF` 微光内描边，集成顶部电池状态胶囊（无电池台式机自动隐藏）与设置快捷入口、2×2 Bento 磁贴、独立主副屏系统任务栏开关条，以及无圆形拖把极简圆角填充条（Pill Slider）。
- **新增**：**专注模式（一键净面）**——一键联动隐藏/恢复原生桌面图标、系统任务栏与 DeskGrid 桌面盒子，开启前自动记录三项状态快照，退出时严格仅恢复开启前原本可见的元素。
- **新增**：控制中心 **Dock 时钟显隐切换**、**蓝牙射频状态实时探测与左键快速开关（右键直达蓝牙设置）**、**CoreAudio 主音量控制与右侧音量合成器快捷入口（`ms-settings:apps-volume`）**，以及兼容 WMI 内屏与 DDC/CI 外接屏的**自适应亮度调节条**（不支持的显示器自动折叠隐藏）。
- **优化**：重构 Dock 左右极简单色线性矢量图标布局（左侧：`[小眼睛(原生桌面图标)] [网格(桌面盒子)] [+] [⚙]`；右侧：`[Win11 开始菜单] [控制中心] | [时钟]`），消除按钮虚线焦点框，时钟支持等宽数字对齐（`Tabular`），同步升级 `WorkerW` 句柄遍历与 250ms 失焦互锁防抖及高 DPI 精准定位。

### v0.3.2
- **新增**：Dock 运行中应用改为鼠标悬停触发多窗口实时缩略图预览（含防抖、横向快速切换与关闭宽限期）。
- **修复**：修复文件夹/快捷方式透明背景白边问题与 `ApplicationFrameHost` UWP 系统应用 AUMID 识别和图标提取问题。

### v0.3.1
- **新增**：Dock 栏与虚拟桌面盒子支持 Windows 系统图标（`此电脑`、`回收站`、`控制面板`、`网络`、`用户文件夹`），完整支持 Shell 命名空间规范化解析（`shell:::{CLSID}`）、系统图标异步提取、桌面直接拖拽与系统图标右键快捷菜单。
- **新增**：统一深浅色 Fluent 强调色板与全局控件样式表（`ThemePalette` + `FluentStyles.xaml`），统一主强调按钮、低饱和危险按钮与磨砂毛玻璃下拉框弹窗等全局视觉令牌。
- **优化**：智能整理网格排版升级为自适应瀑布流（Adaptive Masonry）算法，按各分类条目数量动态分配列数与盒体尺寸，显著减少空白与纵向溢出。
- **优化**：Dock 栏新增全方向自适应布局约束（`DockLayoutMetrics`），在固定/运行应用较多或高缩放比例时按停靠轴可用屏幕空间平滑收敛缩放与放大上限，杜绝四向停靠溢出屏幕。

### v0.3.0
- **新增**：桌面分类整理引导（Categorization Guide）——扫描个人与公共桌面，按类别生成候选虚拟盒子，支持逐类自定义盒子名、交互式明细抽屉、路径悬停提示与「替换现有盒子」选项，确认后自动隐藏原生桌面图标且不动磁盘原文件。
- **新增**：`ShortcutClassificationEngine` 四级优先级规则引擎与 `IShortcutMetadataResolver` 快捷方式元数据解析，游戏 / 开发 / 外设 / 办公网盘 / 常用软件五类垂直归类，支持 `WithAdditionalRules` 扩展自定义规则并返回命中阶段用于诊断。
- **新增**：默认收件箱自动路由提示 Toast、首次运行智能整理引导入口，以及从设置页打开引导弹窗时的自适应暗化遮罩。
- **新增**：Dock 栏四向停靠（屏幕底部 / 顶部 / 左侧 / 右侧）与像素级位置微调（`DockOffsetX` / `DockOffsetY`，范围 `-500 ~ 500 px` 连续平滑滑块 + 「重置居中 (归零)」快捷按钮 + 防出屏安全边界）。
  - 左侧/右侧自动切换竖排布局、极细半透明横线分割与底部紧凑居中时钟；波浪放大方向、全屏/贴桌面边缘呼出热区、电源面板与多窗口弹窗均按停靠边缘自适应向屏幕内侧展开。
- **新增**：Dock 栏显示层级模式——「始终悬浮置顶（`AlwaysOnTop`）」vs「仅贴桌面（`DesktopOnly`，置于所有窗口下方且免疫 `Win+D`）」，支持实时免重启切换并联动四边热区鼠标触边临时置顶呼出（同步中英双语文案）。
- **新增**：持久化记忆「隐藏系统原生桌面图标」状态（`AppConfig.HideNativeDesktopIcons`），Dock 按钮 / 托盘菜单 / 设置页三端联动保存；启动及开机自启（`--autostart`）最早阶段自动检测并轮询恢复隐藏状态（每 300ms 最多 5 秒等待 Explorer 就绪）；安全退出仍严格恢复系统原生图标显示且不覆盖用户偏好。
- **优化**：开机自启与冷启动首屏速度优化——桌面盒子与 Dock 栏未缓存的异步 Shell 图标提取延后至 `ContentRendered` 首帧渲染完成后执行，后台图标 STA 工作线程按需惰性启动，非首屏监听钩子延后初始化。

### v0.2.0
- **新增**：Dock 多显示器显示模式（仅主显示器 / 所有显示器 / 跟随鼠标所在屏幕），原生 Win32 缓存显示器几何与每屏 DPI，完整支持异构 DPI 与负坐标副屏。
- **新增**：Dock 栏整体缩放滑块（`0.70x–1.30x` 连续平滑实时生效）及自动顶部安全余量计算。
- **新增**：全屏隐藏时「底边热区临时呼出 Dock」功能，支持防误触停顿判定、弹窗/菜单驻留保护与多屏独立状态机。
- **新增**：Dock 栏右侧极简自定义时钟（支持 24/12 小时制、秒数、日期星期开关及完整日期时间 Tooltip）与深色圆角毛玻璃「快捷电源控制面板」（锁定屏幕、睡眠、二次确认重启/关机）。
- **新增**：Dock 外部文件直接拖入固定、右键菜单「添加固定应用...」、Dock 固定区与桌面盒子（虚拟/目录映射）内部手动拖拽排序及持久化。
- **新增**：设置窗口升级为侧边导航布局（外观与桌面 / Dock 栏 / 配置与备份 / 关于与支持），左下角新增独立「安全退出」入口；通过托盘或设置页安全退出时自动恢复原生任务栏与桌面图标。
- **新增**：「关于与支持」页面，展示 MIT 开源与版权声明、GitHub 主页入口，以及带纯白圆角静区的高清微信赞赏码与小红书二维码（支持点击全窗口居中放大预览，按 `Esc` 或点击任意处关闭）。
- **优化与修复**：
  - 根治多显示器切换定位死循环、自身多屏 Dock 窗口递归追踪与后台卡顿；图标提取改为后台 STA 线程异步加载 + LRU 缓存，Dock 空闲时 CPU 占用归零。
  - 虚拟盒子规范化路径自动查重（忽略大小写、末尾斜杠与引号）；设置页滑块（透明度、Dock 缩放、最大放大倍率）均支持无吸附连续平滑拖动并实时联动。
  - `WindowListPopup` 升级为统一深色高对比磨砂卡片，解决亮色壁纸下文字发虚问题。
  - 修复设置页深色模式侧边栏对比度与任务栏隐藏提示联动反向问题，加固 Win11 25H2 任务栏隐藏与退出自动恢复逻辑，并移除冗余 WinForms 依赖大幅精简单文件体积。

### 配置管理与便携运行
- **容灾存储**：配置采用 JSON 原子写入 + 3 份滚动备份自动恢复。
- **一键迁移**：支持导出/导入 `.deskgrid` 配置文件，以及无 UAC 弹窗的开机自启设置。
- **便携模式**：在程序同级目录创建空文件 `portable.flag` 即可启用便携模式，配置自动保存至 `./data/config.json`（默认保存于 `%APPDATA%\DeskGrid\config.json`）。

## 环境要求

- **操作系统**：Windows 11 22H2+（推荐，完整 DWM Acrylic/Mica）或 Windows 10 21H2+（64 位）
- **开发环境**：[.NET 10 SDK](https://dotnet.microsoft.com/download)（用于从源码编译）

## 快速开始

```powershell
# 1. 克隆仓库
git clone https://github.com/JINGSEN11/DeskGrid.git
cd DeskGrid

# 2. 编译解决方案（Release）
dotnet build DeskGrid.sln -c Release

# 3. 运行核心层自动化测试
dotnet run --project tests/DeskGrid.Tests/DeskGrid.Tests.csproj -c Release

# 4. 启动 DeskGrid
dotnet run --project src/DeskGrid.App/DeskGrid.App.csproj -c Release
```

### 发布瘦身单文件绿色版（示例）

```powershell
# 依赖本机 .NET 10 桌面运行时（体积极小）
dotnet publish src/DeskGrid.App/DeskGrid.App.csproj -c Release -r win-x64 --self-contained false -o publish/win-x64

# 打包自包含压缩单文件版本（无需预先安装 .NET 运行时，Linux 跨平台编译可追加 -p:EnableWindowsTargeting=true）
dotnet publish src/DeskGrid.App/DeskGrid.App.csproj -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true \
  -p:PublishReadyToRun=false \
  -p:DebugType=none \
  -p:DebugSymbols=false \
  -o publish/win-x64-standalone
```

## 项目结构

```text
DeskGrid/
├── docs/
│   └── PRD.md                 # 产品需求规格文档
├── src/
│   ├── DeskGrid.App/          # WPF 桌面应用层（Fluent 样式、盒子/Dock 窗口、托盘与设置）
│   ├── DeskGrid.Core/         # 领域模型与核心服务（配置容灾、盒子/Dock 管理、多屏定位与热区状态机）
│   └── DeskGrid.Win32/        # 原生 Win32 / DWM / Shell COM 互操作层（零 WinForms 依赖）
├── tests/
│   └── DeskGrid.Tests/        # 核心层自动化测试
├── DeskGrid.sln
└── LICENSE
```

## 技术特点

- **纯原生零冗余技术栈**：仅使用 .NET 10 + WPF 原生 Fluent Theme + Win32/DWM/Shell API，无外部 NuGet 运行时依赖、无 WinForms 冗余依赖，体积精简且易于审计与维护。
- **清晰分层架构**：核心业务逻辑（`DeskGrid.Core`）、系统底层能力（`DeskGrid.Win32`）与界面层（`DeskGrid.App`）完全解耦。

更多产品细节请参考 [docs/PRD.md](docs/PRD.md)。

## 版权与开源协议

Copyright © 2026 **Jens ([JINGSEN11](https://github.com/JINGSEN11/DeskGrid))**. All Rights Reserved.

本项目基于 [MIT License](LICENSE) 开源发布，纯免费、无广告、无后台联网收集，欢迎自由使用、修改与提交 Pull Request。
