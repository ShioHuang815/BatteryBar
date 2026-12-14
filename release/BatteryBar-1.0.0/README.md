# 电量侧栏 · BatteryBar

> 两个小标志，住进任务栏；想看详情时再展开。

一个轻量的 Windows 任务栏键鼠电量工具。常规模式下只显示 **键盘图标 + 百分比** 和 **鼠标图标 + 百分比**，直接嵌入 Windows 任务栏系统托盘左侧，与原生状态图标排在一起；点击它们或托盘图标，才会按需打开完整的电量面板。

![任务栏双图标电量条](design/taskbar-strip.png)

<img src="design/taskbar-hover.png" width="555" alt="悬停键盘标志时的任务栏胶囊高亮" />

<img src="design/panel-expanded.png" width="336" alt="按需展开的电量面板" />

## 常规模式：任务栏里的两个标志

- **真正融入任务栏**：窗口通过 `Shell_TrayWnd` → `TrayNotifyWnd` 定位在系统托盘左侧的空位，高度与任务栏一致；使用逐像素透明分层窗口，不画自己的底板，任务栏的亚克力背景完整透出。
- **只有两个设备标志**：`⌨ 42%`、`🖱 53%`。没有品牌、标题、大面板或竖排侧边条；悬停时出现类似任务栏输入法指示的胶囊高亮。
- **不靠颜色区分状态**：正常电量时只显示图标和数字；当设备充电、已满、电量偏低、即将耗尽、未知或读数稍旧时，在百分比后追加一个小的形状标记（闪电 / 对勾 / 三角感叹号 / 菱形感叹号 / 虚线圆 / 时钟），平时不占空间。
- **开机自启，空闲也轻**：常规模式不创建 WebView2、不加载 HTML，只有一个很小的 WinForms 进程在后台低频查询；本机实测常规模式私有内存约 29–31 MB，WebView2 子进程数为 0。
- **不抢焦点**：任务栏小条带 `WS_EX_NOACTIVATE`，点击它打开面板之前不会打断当前应用。

### 集成位置与兜底

- 主路径：`Shell_TrayWnd` 底部（或顶部）水平任务栏，放在 `TrayNotifyWnd` 左侧 10 个逻辑像素处；当前机器为 2560×1440、125% 缩放，小条位于物理坐标 `1942,1380`，尺寸 `205×60`。
- 如果任务栏左侧空间不足，或任务栏是竖排，或系统托盘结构不可用，小条会退到工作区右下角、任务栏上方，并自动补上深色圆角底板。
- 如果任务栏自动隐藏、处于全屏应用之下或 Explorer 正在切换，小条会跟随隐藏；全屏退出或任务栏恢复后自动回来。
- 每 1.2 秒轻量检查一次任务栏几何，显示器、分辨率、DPI 或任务栏位置变化时自动重新贴合，不抢焦点。

## 可选展开面板

展开面板保留原来的完整设计，但**不再是常规界面，也不会在启动或自启时自动出现**：

- 点击任务栏小条中的任意设备标志、左键单击托盘图标，或选择托盘菜单「打开电量面板」即可打开。
- 面板显示设备名称、来源、百分比、10 格分段电量条、形状刻度说明，以及开机自启、置顶、刷新间隔和手动刷新设置。
- 点击面板右上角 **›**、按 `Esc`、再点一次任务栏小条，或选托盘菜单「收起电量面板」即可收起并回到纯任务栏小条模式。
- 面板收起时立即释放 WebView2 控件及其子进程，只留下任务栏小条；下次打开再按需初始化。在 125% DPI 下，面板的 CSS 画布会自动校正为 336×632 逻辑像素，避免裁切。
- 如果系统没有安装 WebView2 Runtime，任务栏小条和托盘菜单仍可正常使用，只是打开面板时会看到说明提示。

面板支持的电量状态：

| 状态 | 电量范围 | 形状标记（面板） | 形状标记（任务栏小条） |
| --- | --- | --- | --- |
| 充足 | 61–100% | 圆环 + 圆心 | 无（图标 + 数字） |
| 尚可 | 26–60% | 圆角方块 + 方点 | 无（图标 + 数字） |
| 偏低 | 11–25% | 三角形 + 感叹号 | 小三角 + 感叹号 |
| 耗尽 | 0–10% | 菱形 + 感叹号，电量格斜纹 | 小菱形 + 感叹号 |
| 充电中 | 设备上报 | 闪电标记，电量格流光 | 小闪电 |
| 已满 | 设备上报充满 | 圆圈对勾 | 小圆圈对勾 |
| 未读取 / 休眠 / 稍旧 | 无读数或超时 | 虚线圆 / 时钟 + 文案 | `--` / 小虚线圆 / 小时钟 |

当设备暂时休眠而无响应时，保留上一次读数并标注「稍旧」或对应休眠提示，不会闪成「未检测到」。

## 本机实测

在这台机器上，程序真实读取到：

| 设备 | 电量 | 读取来源 |
| --- | --- | --- |
| CHERRY MX 3.0S Pokemon（2.4 GHz Dongle） | 42% | Cherry HID `FF1C:0092`，只读查询 `04 20 00 1A 06` |
| Logitech G502 X LIGHTSPEED | 53% | Logitech HID++ 2.0，Unified Battery 特征 `0x1004` |

这两组数字不是写死的演示数据：`tools\bin\BatteryBarProbe.exe` 及运行中的界面都从真实接收器读到相同结果。

## 快速开始

### 从发布包安装（推荐）

1. 解压 `release\BatteryBar-1.0.0.zip`。
2. 在解压目录打开 PowerShell，执行：

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
   ```

3. 程序会安装到 `%LOCALAPPDATA%\Programs\BatteryBar`，创建开始菜单快捷方式，写入当前用户的开机启动项并启动。启动后不会弹出面板，只会在任务栏托盘左侧出现两个小标志。

安装脚本无需管理员权限；默认安装完即启用开机自启。重复安装会先关闭旧实例。`-DisableAutoStart` 可在安装时关闭开机自启，`-NoLaunch` 可只安装不启动。

仓库里已有一份可直接运行的构建：双击 `dist\BatteryBar\BatteryBar.exe` 即可。它默认也会把自身加入当前用户的开机启动项（可在面板或托盘菜单中关闭）。

### 怎么用

- **打开面板**：点击任务栏小条里的键盘或鼠标标志；或左键单击托盘图标；或托盘右键 →「打开电量面板」。
- **收起面板**：面板右上角 **›**、`Esc`、再点一次小条，或托盘右键 →「收起电量面板」。
- **设置**：面板底部可切换开机自启、面板保持置顶、自动刷新间隔（15 / 30 / 60 秒）和手动刷新；托盘右键菜单也都有。
- **菜单**：在任务栏小条上点右键会直接弹出同一个托盘菜单。
- **退出**：点面板底部「退出」，或托盘右键「退出电量侧栏」。按 `Alt+F4` 只会收起面板，不会退出进程。
- **电量提醒**：键盘或鼠标电量不高于 20% 且未充电时，每次跌破阈值发送一次 Info 气泡通知。
- 小条始终位于主显示器任务栏的系统托盘左侧；面板则固定贴靠主显示器工作区右下角。

## 开机自启

自启通过当前用户注册表实现，不需要计划任务或管理员权限：

```text
HKCU\Software\Microsoft\Windows\CurrentVersion\Run
  BatteryBar = "C:\Users\<用户名>\AppData\Local\Programs\BatteryBar\BatteryBar.exe" --autostart
```

`--autostart` 启动时只显示任务栏小条和托盘图标，不主动抢焦点、不打开面板。开关状态保存在 `%APPDATA%\BatteryBar\config.json`；在界面里打开 / 关闭会立即增删注册表项。若写入失败，界面会保持原状态并提示原因。

卸载：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\uninstall.ps1
```

卸载脚本会先请求应用正常退出，移除开机启动项、开始菜单快捷方式和安装目录。加 `-PurgeData` 还会删除偏好设置、日志和 WebView2 缓存。

## 设备支持

| 类型 | 读取方式 | 状态 |
| --- | --- | --- |
| CHERRY 2.4 GHz 键盘接收器 | 厂商 HID `FF1C:0092`，读取回复第 8 字节电量、第 9 字节充电标记 | 本机 MX 3.0S Pokemon 实测通过；同协议的其他 CHERRY 接收器可复用 |
| Logitech HID++ 2.0 键鼠 | 依次尝试 Unified Battery `0x1004`、Battery Level Status `0x1000`、Battery Voltage `0x1001`；LIGHTSPEED / Unifying / Bolt 接收器及直连 HID++ 设备 | 本机 G502 X LIGHTSPEED 实测通过；多数 Logitech 无线鼠标、键盘适用 |
| 未列出的设备 / 纯蓝牙 BLE 键盘鼠标 | 暂未内置通用 BLE GATT 读取 | 任务栏仍保留两个槽位并显示 `--`，面板显示「未读取 / 未检测到」，不显示假数据 |

设备角色来自 Logitech HID++ 的 Device Type（键盘 / 小键盘 / 鼠标 / 触控板 / 轨迹球），CHERRY 接收器按其键盘协议归入键盘。若同时发现多个同类设备，优先显示有新鲜读数、正在充电且刚刚响应的那一个。

## 读取与隐私

- 只打开接收器 / 设备的**厂商自定义 HID 集合**做电量查询，不读取键盘、鼠标输入集合，不记录按键或鼠标移动。
- 所有查询都是只读的；不向设备写入配置，不修改 DPI、回报率或灯光。
- 常规模式不启动 WebView2；面板只加载随程序分发的本地静态文件，通过本地虚拟域名 `batterybar.local`，CSP 禁止远程脚本与内联脚本。程序没有网络请求。
- 配置保存在 `%APPDATA%\BatteryBar\config.json`；保存开机自启、面板置顶、刷新间隔和最近面板状态（启动时始终以任务栏小条模式开始）。
- 日志保存在 `%LOCALAPPDATA%\BatteryBar\logs\app.log`，最多保留约 768 KB 并轮转一份；内含设备型号、电量、轮询和错误信息，不含输入内容。

## 从源码构建

环境：Windows 10/11 x64、.NET Framework 4.8（Windows 自带）。任务栏小条不需要 WebView2 Runtime；打开可选面板才需要 Microsoft Edge WebView2 Runtime（Windows 11 和大多数 Windows 10 已自带）。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

- 使用系统自带的 .NET Framework `csc.exe`，不依赖 Visual Studio、Node 或 npm。
- WebView2 SDK 已放在 `tools\vendor\webview2-sdk`；若缺失，从 NuGet 下载 `Microsoft.Web.WebView2`（本项目使用 `1.0.4370.26`）并解压到该目录，保证保留 `lib\net462\Microsoft.Web.WebView2.Core.dll`、`WinForms.dll` 和 `runtimes\win-x64\native\WebView2Loader.dll`。
- 构建会生成 `dist\BatteryBar` 和只读探针 `tools\bin\BatteryBarProbe.exe`。前端静态文件没有打包步骤，修改 `src\wwwroot` 后重新运行构建即可。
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

### 界面预览与开发脚本

- `src\wwwroot\index.html?preview=1&kb=42&mouse=53` 在普通浏览器里使用内置 mock 检查可选面板的各种状态；可以传 `kb=8&mouse=18`（低电量）、`kbCharging=1`、`absent=mouse`、`kbStale=1` 等参数。桌面程序里不会加载 mock 数据。
- `tools\capture.mjs` 用本机 Edge 无头模式导出面板设计截图；`tools\capture-live.mjs`、`tools\cdp-eval.mjs` 可在设置 `BATTERYBAR_DEBUG_PORT` 并打开面板后检查运行中的 WebView2。默认发行运行不启用远程调试、开发者工具或右键菜单。
- 任务栏小条用逐像素透明窗口绘制，测试时可用 Win32 `FindWindow(null, "BatteryBar mini strip")` 定位并检查；调试端口只会在面板打开后监听。

## 目录结构

```text
BatteryBar/
  src/BatteryBar/
    MiniStripForm.cs     任务栏透明双图标小条 + 任务栏定位
    MainForm.cs          托盘、可选面板懒加载、电量服务桥接
    BatteryService.cs    两设备槽位、轮询与低电量提醒
    HidProviders.cs      CHERRY / Logitech HID++ 电量读取
    HidNative.cs         HID / SetupAPI 互操作
    AppConfig.cs         配置与开机自启
    Program.cs           单实例、启动入口
  src/wwwroot/           可选展开面板界面（HTML / CSS / JS / 图标）
  tools/                 构建辅助、探针、资源生成、截图与打包脚本
  dist/BatteryBar/       可直接运行的构建产物
  release/               发布文件夹与 zip
  design/                任务栏截图、面板预览
  build.ps1 / install.ps1 / uninstall.ps1
```

## 已知限制

- 目前没有通用蓝牙 BLE GATT 读取；只支持上表列出的 CHERRY 与 Logitech HID++ 协议。
- 某些无线鼠标进入深度休眠后会暂时不响应 HID++ 查询；此时保留上次读数并标注「稍旧」，移动鼠标唤醒后下一次刷新会自动恢复。Logitech 鼠标的休眠情况已在真实设备上验证。
- 任务栏小条只贴靠主显示器；任务栏为竖排、系统托盘被修改或空间不足时会使用右下角悬浮胶囊兜底，而不是强行覆盖托盘图标。
- 面板依赖 WebView2 Runtime；缺失时不影响任务栏小条和托盘菜单。
- 当前只做 Windows 10/11 x64 构建。

## 许可与致谢

本项目代码采用 MIT 许可，详见 [LICENSE](LICENSE)。随程序分发的 WebView2 SDK 文件归 Microsoft 所有，详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

协议行为参考了公开的 Linux HID++ 驱动文档与 [CHERRY 电量查询协议说明](https://github.com/zcmk123/cherry-battery-state)；没有捆绑这些项目的源码。
