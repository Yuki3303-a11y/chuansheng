# 传声 · Transmit

> 当前源码版本为 **2.0.0-phase9**，配套 Android **0.8.0-local**。阶段计划和实测范围见 [2.0 开发记录](docs/TRANSMIT-2.0.md)。

手机用底部导航切换连接、电脑控制、通知与隐私、文件。Windows 协作通知列表在收到新消息时会保留当前阅读位置。

投屏时点进手机输入框，即可用 Windows 中文输入法选词上屏。点击传声转发的 Windows 手机通知，或双击「USB 双向协作」中的通知，可以在手机实体屏幕关闭的状态下投屏打开来源应用。有安全锁时需完成 Android 验证；保持同一投屏会话，便可继续在电脑上回复。

新增「熄屏投屏」：先勾选再开启画面，或在单路投屏时切换。复用 scrcpy 实体显示电源控制，切换不重启音视频进程；USB 投屏期间保持设备唤醒，关闭时由 scrcpy 恢复。多路画面请在各窗口使用 Alt+O / Alt+Shift+O。手机手动按电源键后，菜单勾选仍表示启动偏好，不是屏幕传感状态。

在 PowerShell 运行 `./build.ps1 -Portable`，生成 `Transmit-v2.0.0-phase9.exe`。托盘和「USB 双向协作」窗口都可开启手机 USB 网络共享；切换导致原 USB 音视频会话掉线时，传声会等待手机重新连接并恢复会话。手机端「连接」页提供熄屏通知的电池设置入口。运行中可在资源管理器右键单个文件，通过「传声 → 发送到手机」推送。手机端「文件」页可主动发送以及领取电脑共享的文件。安装和权限见 [Android 使用与构建](android/README.md) 和 [协作操作说明](docs/ANDROID-USAGE.md)。

![platform](https://img.shields.io/badge/platform-Windows%2010%2F11-0078D6)
![.NET](https://img.shields.io/badge/.NET%20Framework-4.x-512BD4)
![scrcpy](https://img.shields.io/badge/scrcpy-4.1-3DDC84)
![license](https://img.shields.io/badge/license-MIT-green)

把手机的声音和画面投到 Windows：**音频转发、屏幕镜像、麦克风监听、剪贴板同步、文件互传、手机任务管理**。
基于 [scrcpy](https://github.com/Genymobile/scrcpy) 的托盘小工具，**无需账号、云服务器或互联网**，USB 或局域网直连。

> 目标很简单：电脑的耳机和键盘，接着用手机。

---

## 功能

| 能力 | 说明 |
|---|---|
| **手机声音进电脑** | 手机放歌/看视频，声音从电脑耳机出来 |
| **画面镜像** | 一个窗口看手机屏幕，**音画同步**（同一进程解码，不会错位） |
| **手机麦克风** | 两种用法：**监听**（菜单开关，默认关、独立）／**共享**（无菜单项，默认关，开画面时自动跟随） |
| **手机音量** | 在电脑上直接调手机媒体音量（走 `input keyevent`，绕开部分机型对 `cmd media_session --set` 的拦截） |
| **剪贴板互通** | 纯文本，双向 |
| **文件互传** | 保留完整文件名的推送/取回、图片/视频预览、目录树浏览、搜索、删除（带回收站可还原） |
| **手机任务管理器** | 应用名称、CPU、内存平铺显示，按占用排序、自动刷新、强停应用 |
| **USB 通知协作（2.0）** | 配套 APK 接收系统通知，Windows 显示、更新、撤销；支持应用过滤、隐私隐藏和点击通知进入投屏 |
| **手机操作电脑（2.0）** | 触摸板、Unicode 输入、音量/媒体、固定快捷键及有限组合；控制和锁屏分别授权 |
| **托盘常驻** | 无主窗口，左键或右键菜单操作，支持 Windows 登录自启动；退出时用 Job 对象兜底杀掉子进程 |
| **命令行** | 所有功能都能用 `pat --xxx` 调用，可接脚本 |

## 系统要求

**电脑**

| 项目 | 要求 |
|---|---|
| 系统 | Windows 10 1809+ / Windows 11，**64 位** |
| 运行时 | .NET Framework 4.x（Win10 1903 以后系统自带） |
| 驱动 | USB 方式需要手机 ADB 驱动（多数 Win10/11 自动装好）；**WiFi 方式不需要任何驱动** |

**手机**

| 项目 | 要求 |
|---|---|
| Android | **11 及以上**才有音频转发；10 及更早只能看画面、**没有声音** |
| 开发者选项 | 必须打开（设置 → 关于手机 → 连点版本号 7 次） |
| 调试开关 | USB：开「USB 调试」；WiFi：开「无线调试」 |
| 网络 | WiFi 方式需与电脑同一局域网 |

2.0 配套 APK 最低 Android 8（API 26），目标 Android 16；普通音频转发仍要求 Android 11+。USB 协作目前仅支持一台已配对 USB 手机，需安装 APK、确认配对并启动前台服务；通知功能需手动授予通知访问。无需 Root / KernelSU 模块。HyperOS 后台限制与第三方通知内容遵从系统和应用策略。

## 下载与使用

**[下载传声 2.0 公开测试版](https://github.com/Yuki3303-a11y/chuansheng/releases/tag/v2.0.0-phase9)**。在附件中下载 Windows 便携 EXE。需要手机通知同步、手机控制电脑或从手机发起文件传输时，再安装同页的 Android APK。此 APK 使用调试签名，后续改用正式签名时通常需要卸载重装并重新配对。

1. 体验 2.0 请下载 `Transmit-v2.0.0-phase9.exe`；需要此前的稳定版可下载 [v1.1.5](https://github.com/Yuki3303-a11y/chuansheng/releases/tag/v1.1.5)。两个版本的便携包均已包含 scrcpy 和 ADB。
2. 双击运行（文件名可随意改）→ **首次会解压约 25 MB** 到 `%LOCALAPPDATA%\PhoneAudioTray\`（5~15 秒）
3. 托盘出现图标，左键或右键 →「连接手机」打开连接窗口 → 选设备 → 连接
4. 右键托盘菜单可开画面、调音量、传文件、看进程

详细说明见 **[使用手册.md](./使用手册.md)**（含常见问题排查、命令行完整命令表）。

## 命令行

程序目录里的 `pat.cmd` 是包装器（GUI 程序不会把输出交给控制台，这个脚本处理了等待与输出）：

```cmd
cd /d "<程序所在文件夹>"
pat --status
pat --connect-usb
pat --video on
pat --volume-phone 80
pat --stop-all
```

`pat --help` 查看全部命令。也可以用程序内的「调试窗口 → 本机（程序命令）」直接敲 `--status`。

## 从源码构建

也可在 PowerShell 执行 `./build.ps1 -Portable`，默认复用 `%LOCALAPPDATA%\PhoneAudioTray\4.1` 的运行时；用 `-Runtime` 指定其他目录。输出 `Transmit-v<版本>.exe`。

需要 Windows 自带的 C# 编译器（.NET Framework 4.8 自带 `csc.exe`，无需装 Visual Studio）：

```cmd
build.cmd            :: 编译开发版 传声.exe（运行时去 D:\Apply\Scrcpy 或 settings.txt 的 scrcpyDir 找 scrcpy）
build.cmd portable   :: 打包单文件版（需要把 scrcpy 运行时放在同目录或设置 SCRCPY_DIR）
```

也可使用 PowerShell 构建，运行时路径支持空格：

```powershell
./build.ps1
./build.ps1 -Portable -Runtime '<scrcpy 4.1 运行时目录>'
```

回归检查说明见 [tests/README.md](tests/README.md)。

## 目录结构

```
src/                  C# 源码（单文件编译，无 NuGet 依赖）
  Program.cs          托盘、会话管理、命令分发
  Ui.cs               连接窗口 / 音量 / 调试窗口
  FileBrowser.cs      文件浏览、回收站
  Transfer.cs         推送、拉取、搜索
  MediaPreview.cs     图片/视频预览、临时缓存
  ProcessTree.cs      手机任务管理器
  AppIcons.cs         APK 图标提取 + 包名中文名映射（236 条）
  Toast.cs            Windows 通知（WinRT，经 PowerShell 5.1 桥接）
  Shortcut.cs         创建带 AppUserModelID 的开始菜单快捷方式
  Cli.cs              命名管道 IPC + 命令行解析
  ScreenPower.cs      scrcpy 熄屏启动参数与运行中切换
  Cooperation.cs      USB 协作、配对授权及通知列表
  UsbProtocol.cs      帧限制与双向认证
  PhoneNotifications.cs 通知镜像与 Windows Toast 桥接
  RemoteControl.cs    白名单桌面键鼠与媒体操作
  Welcome.cs          首次启动引导
  JobObject.cs        保证退出时子进程一起结束
  Payload.cs          单文件版：释放内嵌的 scrcpy/adb
  PinOverlay.cs       窗口置顶浮层（已改由托盘菜单控制，保留作参考）
使用手册.md           面向使用者的完整手册
pat.cmd              命令行包装器
build.cmd            构建脚本
LICENSE              MIT（本仓库代码）
android/             Kotlin 原生配套 APK（独立构建）
docs/                USB 协议、Android 构建与验收记录
```

## 实现要点

- **音视频同源**：画面和播放音频跑在**同一个 scrcpy 进程**里，共用内部时钟，天然同步；关窗口＝进程结束，所以会自动退回「仅音频」而不是断连。
- **麦克风独立**：`--audio-source=mic` 另起一路 `scrcpy --no-video --no-window`，与画面互不影响。
- **不产生孤儿进程**：子进程挂到 Windows Job 对象（`KILL_ON_JOB_CLOSE`），主程序退出/崩溃时一起结束。
- **通知可显示**：桌面程序要发 Toast，必须有带 `System.AppUserModel.ID` 的开始菜单快捷方式，程序首次运行会自动创建。
- **跨进程命令**：GUI 程序跑 `--status` 时创建命名管道服务端，第二份实例只发指令不新开界面。

## 已知限制

- Android 10 及以下**没有声音**（scrcpy 的音频捕获 API 是 11 才有的）
- 剪贴板只同步**纯文本**（图片/文件不行，Android 剪贴板机制限制）
- 不支持 iOS、纯血鸿蒙
- WiFi 延迟受路由器影响，看视频够用，打游戏不行
- 部分 App（微信、淘宝等）APK 资源混淆，取不到图标 → 回退为首字母头像
- 无数字签名，SmartScreen / 杀软可能提示
- USB 协作使用本机回环 TCP 和已授权 ADB，认证密钥 Windows 侧由 DPAPI 保护；不防御已控制当前用户或手机 Root/ADB 的程序
- APK 当前为本地 debug 构建；系统杀死或强行停止后，可能需要重新打开应用并启动协作

## 第三方组件与许可

| 组件 | 版本 | 许可 | 用途 |
|---|---|---|---|
| [scrcpy](https://github.com/Genymobile/scrcpy) | 4.1 | **Apache-2.0** | 画面镜像与音频转发核心 |
| [Android platform-tools (adb)](https://developer.android.com/tools/releases/platform-tools) | 随包 | **Apache-2.0** | 设备通信 |

`传声.exe` 只是 scrcpy 的图形外壳与附加功能（托盘、音量、文件、进程、通知）。投屏和音频能力来自 scrcpy，功劳属于它。

**分发注意**：本项目的 Release 附件中包含 scrcpy 与 adb 的二进制，按 Apache-2.0 要求同时附带其许可文本；二次分发时请保留 `LICENSE-scrcpy.txt` 与来源说明。

## 免责声明

本项目为个人工具，按现状提供，不保证适用于任何特定用途。通过 adb 对设备进行的操作（删除文件、强停应用等）由使用者自行承担后果。

## 许可

本仓库代码采用 **MIT** 许可，详见 [LICENSE](LICENSE)。
