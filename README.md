# 电量侧栏 · BatteryBar

> 两个小标志，住进任务栏；想看详情时再展开，点开即见。

一个轻量的 Windows 任务栏键鼠电量工具。常规模式下只显示 **键盘图标 + 百分比** 和 **鼠标图标 + 百分比**，位于任务栏左侧、天气组件右边；右键小条或托盘图标并选择「打开电量面板」即可展开。面板完全由原生 GDI+ 绘制，不依赖 WebView2 或任何浏览器运行时。

![任务栏双图标电量条](design/taskbar-strip.png)

<img src="design/taskbar-hover.png" width="555" alt="悬停键盘标志时的任务栏胶囊高亮" />

<img src="design/panel-expanded.png" width="336" alt="原生绘制的可选电量面板" />

## 常规模式：天气组件旁的两个标志

- **任务栏左侧集成**：通过 UI Automation 读取 Windows 11 任务栏 `WidgetsButton`（天气组件）的边界，小条放在它右侧 10 个逻辑像素处，垂直居中，与任务栏同高。本机 2560×1440、125% 缩放下，小条窗口位于物理坐标 `210,1380`、尺寸 `205×60`。
- **控制间距**：天气按钮在 `8..198` 物理像素，小条窗口从 `210` 开始，图标内容再内缩约 15 逻辑像素，视觉上紧邻天气又留有呼吸空间；它会检查 UIA 按钮列表，避开居中的应用图标。
- **兜底策略**：如果任务栏应用左对齐、左侧空间不足或系统托盘结构不同，自动回退到系统托盘左侧的空位；若任务栏为竖排或仍无空间，则显示为任务栏上方右下角的小胶囊；自动隐藏、全屏应用或 Explorer 切换期间自动隐藏。
- **只有两个设备标志**：`⌨ 42%`、`🖱 53%`。没有背景、品牌、标题或竖排条；悬停时出现与任务栏输入法指示同风格的胶囊高亮，空白间隙点击透传。
- **不靠颜色区分状态**：正常电量只显示图标与数字；充电、已满、电量偏低、即将耗尽、未知或稍旧时，在百分比后追加小型形状标记（闪电 / 对勾 / 三角感叹号 / 菱形感叹号 / 虚线圆 / 时钟），平时不占空间。
- **不会被任务栏浮层盖住，也不会闪烁**：Windows 11 打开开始、搜索、天气或任务视图时会把任务栏提升到更高的窗口层（z-order band），普通置顶窗口无法保持在它上面。小条把自己的原生 owner 设为任务栏，窗口层随任务栏同步；前台变化后先用 16 ms 周期快速校正，1.2 秒后放宽到 80 ms，2.5 秒后回到常规 1.2 秒。只有小条确实被盖住时才重新 `SetWindowPos`，并且定时校正不再重复重绘分层窗口。实测开始、搜索、天气、快速设置切换期间小条始终位于最上层；逐帧像素采样中开始和搜索没有一帧缺少图标。Explorer 重启时也会自动恢复。同时 UI Automation 暂时读不到天气按钮时会沿用最近一次成功的天气位置并自动重试，不会把小条塞到最左侧天气图标下面。
- **真正全屏才隐藏**：全屏判断会排除 Explorer 和 SystemApps 等系统外壳窗口（不再把开始、搜索、小组件或任务视图误判为全屏游戏 / 应用），并用「任务栏中心被覆盖」「前景窗口覆盖整个显示器」「`SHQueryUserNotificationState` 报告 D3D 全屏」三种信号识别真正全屏，包括无边框全屏、独占全屏和启动器仍在前台的情况。实测全屏测试窗口覆盖时小条隐藏，退出后自动恢复；点击任务栏上的开始、搜索、小组件、任务视图时不再消失。
- **不抢焦点**：小条带 `WS_EX_NOACTIVATE`，悬停不会打断当前应用；左键点击小条不会执行动作，只有右键菜单里的「打开电量面板」才会激活面板窗口。

## 可选展开面板（原生、即开）

- **打开方式（仅右键菜单）**：右键点击任务栏小条中的任一标志，或右键托盘图标，选择「打开电量面板」。左键点击小条或托盘图标都不会打开面板；重复启动/开机自启也不会自动弹出。打开后窗口立即显示，不再等待浏览器启动或网页加载。
- **默认位置**：出现在任务栏小条（天气组件）正上方、屏幕左侧，水平方向与小条左边缘对齐，底边与任务栏之间保留约 6–15 像素间距；不再出现在屏幕右侧。
- **可拖拽**：按住面板顶部的品牌 / 标题区域（标题旁有一组六点握把）拖动即可移动面板，松手后自动夹紧在当前显示器工作区内并保存位置，下次打开恢复到拖动后的位置。托盘菜单里的「恢复面板默认位置」可回到天气 / 小条上方。
- **收起方式**：点击面板右上角 **›**、按 `Esc`，或右键菜单选择「收起电量面板」。
- **面板内容**：设备名称、来源、百分比、10 格分段电量条、不依赖颜色的形状刻度说明，以及开机自启、自动刷新间隔（15 / 30 / 60 秒）、立即刷新和退出。
- **按需创建**：面板窗口和 GDI+ 绘制资源只在第一次打开时初始化，收起后隐藏并复用；无论是否打开过，都没有 WebView2、浏览器子进程或外部运行时。
- **关于「置顶」**：该选项已删除。它原本只影响收起按钮和托盘菜单里的面板窗口；面板由菜单命令打开时本就会激活到前台，保留置顶没有实际收益，反而会让面板遮挡其他应用。现在面板是普通前台窗口，再次通过右键菜单选择打开即可把它带回最前。任务栏小条仍在任务栏内保持可见（这是集成所需，不是可配置项）。

### 电量状态

| 状态 | 电量范围 | 形状标记（面板） | 形状标记（任务栏小条） |
| --- | --- | --- | --- |
| 充足 | 61–100% | 圆环 + 圆心 | 无（图标 + 数字） |
| 尚可 | 26–60% | 圆角方块 + 方点 | 无（图标 + 数字） |
| 偏低 | 11–25% | 三角形 + 感叹号 | 小三角 + 感叹号 |
| 耗尽 | 0–10% | 菱形 + 感叹号，电量格斜纹 | 小菱形 + 感叹号 |
| 充电中 | 设备上报 | 闪电标记，电量格斜纹/亮点 | 小闪电 |
| 已满 | 设备上报充满 | 圆圈对勾 | 小圆圈对勾 |
| 未读取 / 休眠 / 稍旧 | 无读数或超时 | 虚线圆 / 时钟 + 文案 | `--` / 小虚线圆 / 小时钟 |

当设备暂时休眠而无响应时，保留上一次读数并标注「稍旧」或对应休眠提示，不会闪成「未检测到」。

## 本机实测

| 设备 | 电量 | 读取来源 |
| --- | --- | --- |
| CHERRY MX 3.0S Pokemon（2.4 GHz Dongle） | 42–43%（实测期间插线充电时显示 43% + 闪电） | Cherry HID `FF1C:0092`，只读查询 `04 20 00 1A 06` |
| Logitech G502 X LIGHTSPEED | 53% | Logitech HID++ 2.0，Unified Battery 特征 `0x1004` |

这两组数字不是写死的演示数据：`tools\bin\BatteryBarProbe.exe` 及运行中的界面都从真实接收器读到相同结果。

## 快速开始

### 从发布包安装（推荐）

1. 解压 `release\BatteryBar-1.0.0.zip`。
2. 在解压目录打开 PowerShell，执行：

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
   ```

3. 程序会安装到 `%LOCALAPPDATA%\Programs\BatteryBar`，创建开始菜单快捷方式，写入当前用户的开机启动项并启动。启动后不会弹出面板，只在天气组件右侧显示两个小标志。

安装脚本无需管理员权限；默认安装完即启用开机自启。重复安装会先优雅关闭旧实例。`-DisableAutoStart` 可在安装时关闭开机自启，`-NoLaunch` 可只安装不启动。

仓库里已有一份可直接运行的构建：双击 `dist\BatteryBar\BatteryBar.exe` 即可（整个程序目录只有约 0.35 MB）。它默认也会把自身加入当前用户的开机启动项，可在面板或托盘菜单中关闭。

### 怎么用

- **打开面板**：右键任务栏小条里的键盘/鼠标标志，或右键托盘图标 →「打开电量面板」。左键点击不动作。
- **收起面板**：面板右上角 **›**、`Esc`，或右键菜单 →「收起电量面板」。
- **设置**：面板底部可切换开机自启、自动刷新间隔（15 / 30 / 60 秒）、手动刷新；托盘右键菜单也都有。
- **移动面板**：按住面板顶部标题区域拖动；在托盘右键菜单选「恢复面板默认位置」可回到左侧默认位置。
- **菜单**：在任务栏小条上点右键会直接弹出同一个托盘菜单。
- **退出**：点面板底部「退出」，或托盘右键「退出电量侧栏」。按 `Alt+F4` 只会收起面板，不会退出进程。
- **电量提醒**：键盘或鼠标电量不高于 20% 且未充电时，每次跌破阈值发送一次 Info 气泡通知。
- 小条始终位于主显示器任务栏；面板尺寸为 336×632 逻辑像素，默认出现在小条上方左侧，可按住顶部标题区域拖到任意位置并记住。

## 开机自启

自启通过当前用户注册表实现，不需要计划任务或管理员权限：

```text
HKCU\Software\Microsoft\Windows\CurrentVersion\Run
  BatteryBar = "C:\Users\<用户名>\AppData\Local\Programs\BatteryBar\BatteryBar.exe" --autostart
```

`--autostart` 启动时只显示任务栏小条和托盘图标，不主动抢焦点、**始终不自动打开面板**；重复启动也只会记录日志，不会弹出面板。开关状态保存在 `%APPDATA%\BatteryBar\config.json`；在界面里打开 / 关闭会立即增删注册表项。若写入失败，界面会保持原状态并提示原因。

卸载：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\uninstall.ps1
```

卸载脚本会先请求应用正常退出，移除开机启动项、开始菜单快捷方式和安装目录。加 `-PurgeData` 还会删除偏好设置、日志和旧版可能遗留的 WebView2 缓存。

## 设备支持

| 类型 | 读取方式 | 状态 |
| --- | --- | --- |
| CHERRY 2.4 GHz 键盘接收器 | 厂商 HID `FF1C:0092`，读取回复第 8 字节电量、第 9 字节充电标记 | 本机 MX 3.0S Pokemon 实测通过；同协议的其他 CHERRY 接收器可复用 |
| Logitech HID++ 2.0 键鼠 | 依次尝试 Unified Battery `0x1004`、Battery Level Status `0x1000`、Battery Voltage `0x1001`；LIGHTSPEED / Unifying / Bolt 接收器及直连 HID++ 设备 | 本机 G502 X LIGHTSPEED 实测通过；多数 Logitech 无线鼠标、键盘适用 |
| 未列出的设备 / 纯蓝牙 BLE 键盘鼠标 | 暂未内置通用 BLE GATT 读取 | 任务栏仍保留两个槽位并显示 `--`，面板显示「未读取 / 未检测到」，不显示假数据 |

设备角色来自 Logitech HID++ 的 Device Type（键盘 / 小键盘 / 鼠标 / 触控板 / 轨迹球），CHERRY 接收器按其键盘协议归入键盘。若同时发现多个同类设备，优先显示有新鲜读数、正在充电且刚刚响应的那一个。

## 读取、隐私与轻量

- 只打开接收器 / 设备的**厂商自定义 HID 集合**做电量查询，不读取键盘、鼠标输入集合，不记录按键或鼠标移动。
- 所有查询都是只读的；不向设备写入配置，不修改 DPI、回报率或灯光。
- 程序没有网络请求；没有内置浏览器、HTML、JavaScript 引擎或 WebView2 依赖，所有界面均由 .NET Framework Windows Forms / GDI+ 原生绘制。
- 常规模式空闲时本机实测私有内存约 39 MB，无子进程；面板打开只增加少量 GDI 对象，无额外浏览器进程。
- 配置保存在 `%APPDATA%\BatteryBar\config.json`；保存开机自启、自动刷新间隔、面板是否拖动过及其屏幕坐标（启动时始终以任务栏小条模式开始）。置顶选项已移除。
- 日志保存在 `%LOCALAPPDATA%\BatteryBar\logs\app.log`，最多保留约 768 KB 并轮转一份；内含设备型号、电量、轮询和错误信息，不含输入内容。
- 安装目录只有 4 个文件：`BatteryBar.exe`、`BatteryBar.exe.config`、`app.ico`、`app-icon.png`（发布包另含脚本、README、许可与截图）。

## 从源码构建

环境：Windows 10/11 x64、.NET Framework 4.8（Windows 自带）。没有其他运行时或 SDK 依赖。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

- 使用系统自带的 .NET Framework `csc.exe`，引用系统 `System.Windows.Forms`、`System.Drawing`、`System.Web.Extensions` 以及 `WPF\UIAutomationClient.dll`、`UIAutomationTypes.dll`、`WindowsBase.dll`（用于读取天气按钮坐标）。
- 构建会生成 `dist\BatteryBar`（exe、config、图标）和只读探针 `tools\bin\BatteryBarProbe.exe`。修改 `src\BatteryBar` 下的 C# 后重新运行构建即可；不再有前端构建步骤。
- 发布包：

  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\package-release.ps1
  ```

### 验证真实读数

```powershell
.\tools\bin\BatteryBarProbe.exe
.\tools\bin\BatteryBarProbe.exe --loop 8 --wait 1500
```

探针使用与界面相同的 `BatteryService` 与提供器，输出 JSON。没有所需设备时返回退出码 5，而不是伪造数字。

### 界面验证

- 任务栏小条：用 `FindWindow(null, "BatteryBar mini strip")` 可定位透明分层窗口；日志会记录物理位置与放置方式（taskbar / floating fallback）。
- 面板打开耗时：通过右键菜单打开面板后轮询可见的 `WindowsForms10*` 标题为「电量侧栏」的窗口即可测量；本机实测菜单命令到窗口可见约 1–20 ms。
- 真实鼠标点击面板内的开机自启、15s/30s/60s、刷新、退出和收起区域，都已做过交互验证。

## 目录结构

```text
BatteryBar/
  src/BatteryBar/
    MiniStripForm.cs     任务栏透明双图标小条 + 天气旁定位（UI Automation）
    MainForm.cs          托盘、原生 GDI+ 展开面板、设置与交互
    BatteryService.cs    两设备槽位、轮询与低电量提醒
    HidProviders.cs      CHERRY / Logitech HID++ 电量读取
    HidNative.cs         HID / SetupAPI 互操作
    AppConfig.cs         配置与开机自启
    Program.cs           单实例、启动入口
    Resources/           app.ico、app-icon.png
  tools/                 构建辅助、探针、图标生成、截图与打包脚本
  dist/BatteryBar/       可直接运行的构建产物
  release/               发布文件夹与 zip
  design/                任务栏截图、面板截图
  build.ps1 / install.ps1 / uninstall.ps1
```

## 已知限制

- 目前没有通用蓝牙 BLE GATT 读取；只支持上表列出的 CHERRY 与 Logitech HID++ 协议。
- 某些无线鼠标进入深度休眠后会暂时不响应 HID++ 查询；此时保留上次读数并标注「稍旧」，移动鼠标唤醒后下一次刷新会自动恢复。Logitech 鼠标的休眠情况已在真实设备上验证。
- 任务栏小条只贴靠主显示器；天气定位依赖标准 Windows 11 任务栏的 UI Automation 结构。找不到天气组件、任务栏左对齐或左侧没有空位时，会回退到系统托盘左侧；竖排/托盘结构不可用时使用右下角悬浮胶囊。
- 当前只做 Windows 10/11 x64 构建。

## 许可与致谢

本项目代码采用 MIT 许可，详见 [LICENSE](LICENSE)；程序不捆绑任何第三方运行时或代码库，详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

协议行为参考了公开的 Linux HID++ 驱动文档与 [CHERRY 电量查询协议说明](https://github.com/zcmk123/cherry-battery-state)；没有捆绑这些项目的源码。
