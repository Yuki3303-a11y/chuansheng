# 回归检查

2.0 第一阶段新增 `ScreenPowerRegression`（16 项），包含启动参数、默认偏好、无窗口拒绝、多路拒绝、不重启及退出清理。

`ScreenPowerDeviceCheck.cs` 是显式启用的真机检查入口，不在自动回归中执行：用与其余测试相同的源码和引用编译，`/main:PhoneAudioTray.ScreenPowerDeviceCheck`，运行时传入 scrcpy 目录与设备序列号。会临时唤醒手机、打开独立的无音频低帧率投屏、等待测试者聚焦窗口、检查 SurfaceFlinger 的实体电源状态和退出恢复。不会录制画面；原本休眠的设备在 finally 中恢复休眠。它不验证音画连续性、实际触控或物理 USB 拔线。

需要 Windows、.NET Framework 4.x 和 PowerShell，无 NuGet 依赖。

```powershell
./tests/Run-LocalRegression.ps1
./tests/Run-LocalRegression.ps1 -Desktop
./tests/Verify-Portable.ps1 -Executable ./Transmit-v2.0.0-phase4.1.exe
```

默认使用测试进程模拟 ADB，覆盖失败退出码、超时、取消、预览缓存、任务管理器解析和两万条目录的界面响应。`-Desktop` 额外验证托盘左键和自启动开关，会暂时修改当前用户的自启动项并在 finally 中恢复原值。

`Verify-Portable.ps1` 在独立临时目录检查发布包内嵌资源、解压和截断运行文件修复，不会启动程序或覆盖当前安装。

真机传输检查必须显式指定设备：

```powershell
./tests/Run-TransferRegression.ps1 -Runtime '<scrcpy/adb 所在目录>' -Serial '<adb devices 中的序列号>' -Remote '/sdcard/Download/Transmit-regression'
```

该检查会生成并传输合成文件，远端目录请使用专门的测试目录，不要指向已有个人文件目录。真实设备测试数据不会提交到仓库。

## USB 协作和桌面输入

`CooperationRegression` 使用合成通知、可注入 sink 和本机测试 socket，验证帧边界、认证、去重/更新/撤销、快照、权限撤销和会话取消。不会连接手机、操作实际通知中心或写入真实配对配置。

`RemoteControlRegression` 验证白名单、Unicode/数值边界、按键序列、锁屏权限及限速，使用假的输入 sink，不操作电脑。

`CooperationDeviceCheck.cs` 是显式真机入口，编译时指定 `/main:PhoneAudioTray.CooperationDeviceCheck`；参数为 scrcpy 运行时目录，可选 `--notifications` 仅在用户已授权通知访问后使用。它运行真实协作窗口、读取现有本机配对配置并可配对手机；不在默认回归中执行，只输出状态及通知条数。已有音视频进程不受影响。

`RemoteControlDeviceCheck.cs` 是显式桌面输入入口（`/main:PhoneAudioTray.RemoteControlDeviceCheck`），必须传 `--execute-synthetic-input`。聚焦它的合成测试窗口后，在自己的文本框/按钮内检查 Unicode 输入、全选替换、退格、滚轮和左键；每次操作前确认窗口仍在前台。它不验证手机传输、媒体键、锁屏或其他应用兼容性，不加入默认回归。测试结束恢复鼠标位置。

以上 C# 入口与 `src/*.cs` 一起编译，引用与 `Run-LocalRegression.ps1` 相同。Android 测试命令和工具链见 [Android 构建](../docs/ANDROID-BUILD.md)。自动化通过不等同于全部真机验收；明确记录见 [开发记录](../docs/TRANSMIT-2.0.md)。
