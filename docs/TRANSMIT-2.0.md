# 传声 2.0 本地开发计划

基线：506f43d（1.1.5）。仅本地开发、测试和提交，不推送、不发布。保留现有便携版。

## 架构决定

Windows 保留 .NET Framework / WinForms 托盘与 scrcpy 4.1，同一 scrcpy 进程提供音视频，独立麦克风逻辑不变。
熄屏必须走 scrcpy 的显示电源控制及设备端清理，不使用 Android POWER/SLEEP 键代替。
通知和反向控制需要 Kotlin 原生配套 APK；普通 API 优先，不申请 Root、不改系统分区。
USB 通信采用 ADB reverse 到 Windows 回环 TCP，长度受限的 JSON 消息、配对凭据与逐项权限；不提供任意命令执行。

## 顺序与验收

- [x] 阶段 1 代码：屏幕启动参数、运行中菜单切换、退出恢复；回归测试、便携构建、真机可观测检查（详见记录；未完成的人工验收不视为通过）。
- [ ] 阶段 2：APK、认证通道、NotificationListenerService、通知增删改、过滤与隐私处理。
- [ ] 阶段 3：触摸板、Unicode 输入、音量/媒体、确认锁屏、固定快捷键与受限自定义组合。
- [ ] 阶段 4：RemoteInput、断线恢复、权限撤销、UI、性能与整体回归。

每阶段更新 README、CHANGELOG、手册和实际测试记录后提交。未经验证的系统行为明确标为待实机验收。

## 第一阶段边界

复用 `--turn-screen-off`、`--stay-awake` 与 scrcpy 自身清理进程。运行中切换优先沿用 scrcpy 控制能力，失败不虚报完成。关闭实体显示面板与系统休眠不同；不绕过锁屏。恢复指恢复被本工具关闭的显示输出，不保证绕过厂商后台限制或断电。
自动测试覆盖音频模式隔离、启动参数、错误路径和会话清理。实机验证不得把系统状态探测等同于肉眼观察、音画同步或实际键鼠操作。

## 研究依据

- https://github.com/Genymobile/scrcpy/blob/v4.1/doc/device.md
- https://github.com/Genymobile/scrcpy/blob/v4.1/server/src/main/java/com/genymobile/scrcpy/CleanUp.java
- https://developer.android.com/reference/android/service/notification/NotificationListenerService

## 验证记录

2026-11-21：工作区基线干净；ADB 当前可见 USB 设备。尚未完成新增代码验证。

第一阶段：新增 ScreenPower.cs，整合 Program/Cli，更新版本、构建入口与屏幕测试。独立审查后保留 scrcpy 原有 lalt,lsuper 快捷键，并拒绝多路画面自动注入，避免焦点竞争。运行中仅发送请求，失败不更改启动偏好。

真机：小米 HyperOS 3 / Android 16，经 USB 运行独立低帧率无音频投屏，未停止用户既有1.1.5音频会话。确认实体 powerMode=Off 时 Android Awake；聚焦后亮屏/熄屏成功，scrcpy PID 不变；正常关闭后实体输出恢复、stay_on_while_plugged_in 恢复原值。检查最初错误地读取逻辑 DisplayManager 状态，已改用 SurfaceFlinger；后台窗口聚焦拒绝路径也实测返回错误。scrcpy 提示旧运行时缺少可选 scrcpy.png，不影响渲染与验证。

待人工验收：键鼠完整操作、音画连续性、物理拔线恢复、长时功耗/温度；多路自动运行时切换暂不提供。不能由上述状态探测推断这些项目通过。
