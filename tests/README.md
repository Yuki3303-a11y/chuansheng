# 回归检查

2.0 第一阶段新增 `ScreenPowerRegression`（16 项），包含启动参数、默认偏好、无窗口拒绝、多路拒绝、不重启及退出清理。

`ScreenPowerDeviceCheck.cs` 是显式启用的真机检查入口，不在自动回归中执行：用与其余测试相同的源码和引用编译，`/main:PhoneAudioTray.ScreenPowerDeviceCheck`，运行时传入 scrcpy 目录与设备序列号。会临时唤醒手机、打开独立的无音频低帧率投屏、等待测试者聚焦窗口、检查 SurfaceFlinger 的实体电源状态和退出恢复。不会录制画面；原本休眠的设备在 finally 中恢复休眠。它不验证音画连续性、实际触控或物理 USB 拔线。

需要 Windows、.NET Framework 4.x 和 PowerShell，无 NuGet 依赖。

```powershell
./tests/Run-LocalRegression.ps1
./tests/Run-LocalRegression.ps1 -Desktop
./tests/Verify-Portable.ps1 -Executable ./Transmit-v1.1.5.exe
```

默认使用测试进程模拟 ADB，覆盖失败退出码、超时、取消、预览缓存、任务管理器解析和两万条目录的界面响应。`-Desktop` 额外验证托盘左键和自启动开关，会暂时修改当前用户的自启动项并在 finally 中恢复原值。

`Verify-Portable.ps1` 在独立临时目录检查发布包内嵌资源、解压和截断运行文件修复，不会启动程序或覆盖当前安装。

真机传输检查必须显式指定设备：

```powershell
./tests/Run-TransferRegression.ps1 -Runtime '<scrcpy/adb 所在目录>' -Serial '<adb devices 中的序列号>' -Remote '/sdcard/Download/Transmit-regression'
```

该检查会生成并传输合成文件，远端目录请使用专门的测试目录，不要指向已有个人文件目录。真实设备测试数据不会提交到仓库。
