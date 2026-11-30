# 传声 2.0 本地开发计划

基线：506f43d（1.1.5）。仅本地开发、测试和提交，不推送、不发布。保留现有便携版。

## 架构决定

Windows 保留 .NET Framework / WinForms 托盘与 scrcpy 4.1，同一 scrcpy 进程提供音视频，独立麦克风逻辑不变。
熄屏必须走 scrcpy 的显示电源控制及设备端清理，不使用 Android POWER/SLEEP 键代替。
通知和反向控制需要 Kotlin 原生配套 APK；普通 API 优先，不申请 Root、不改系统分区。
USB 通信采用 ADB reverse 到 Windows 回环 TCP，长度受限的 JSON 消息、配对凭据与逐项权限；不提供任意命令执行。

## 顺序与验收

- [x] 阶段 1 代码：屏幕启动参数、运行中菜单切换、退出恢复；回归测试、便携构建、真机可观测检查（详见记录；未完成的人工验收不视为通过）。
- [x] 阶段 2：APK、认证通道、NotificationListenerService、通知增删改、过滤与隐私处理。
- [x] 阶段 3：触摸板、Unicode 输入、音量/媒体、确认锁屏、固定快捷键与受限自定义组合（代码和自动化验证，实际操作待验收）。
- [x] 阶段 4 代码与自动化验证：RemoteInput、断线恢复、权限撤销、界面分区和通知刷新。剩余真机项目见下方记录。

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

第二阶段实现：UsbProtocol / Cooperation / PhoneNotifications 与 android/ 原生 Kotlin 工程。Windows 回环 TCP、ADB reverse、双向 HMAC、DPAPI 配对密钥；当前一个 USB 配对。协议帧与快照有总量上限，撤销授权与通知写入共用锁；无 Root、无云端。手机确认配对、启动并由用户手动授予通知访问。

第二阶段验证：APK 初次构建及5项 Kotlin 单元测试通过，安装到 Android16 成功。双方真实USB认证成功；手机通知快照12条、新合成通知后13条，Windows通知中心对应13条，同key更新没有增加条目。测试只输出计数，不记录个人通知正文。Windows 31项协作检查覆盖认证向量、真实回环socket、慢速帧截止、撤权竞态、去重/撤销/快照与500条容量。物理拔插仍需验收；测试窗口关闭/reverse规则撤销后的软件重连已观察成功。

通知撤销真机检查：对唯一合成 shell 通知执行60秒 snooze，Windows 镜像及系统通知中心均从13回到12，证明真实 removed 事件的链路；此测试通知会在延后结束后恢复，可在手机划去。未触碰其他通知。

第三阶段：新增 RemoteControl.cs、Android Control/ControlPanel，电脑独立授权控制和锁屏。SendInput 使用有限动作与成对按键，限制字符、数值、速率和组合长度；不通过剪贴板注入。Android 队列绑定socket和授权代数，500ms失效。独立审查修复暂停后已读取控制帧仍可能执行的问题；执行前在同一锁中重查认证、启用状态、当前连接和取消标记。控制检查24项、协作检查33项、Android测试7项。未自动执行真实锁屏、音量改变或用户应用输入，保留为人工验收。

第四阶段：增加协作窗口快捷回复，绑定原通知时间及当前连接，撤权与最终提交使用同一授权锁。修复异常退出遗留的 reverse 映射，只回收本工具可确认归属的端口。Android 拆分连接、电脑控制和通知隐私界面，Windows 使用通知版本刷新列表，回归覆盖二十条各四千字符的通知。此前在配对手机上验证了 APK 升级后自动恢复、通知同步，以及模拟 Windows 协作进程崩溃后重新认证。在独立 Windows 测试窗口实测 Unicode 输入、快捷键、滚轮和左键。

通知横幅修订：Android 11 及以上补读当前会话通知正文，Windows 用同一原生通知显示来源、标题和可用正文。复用通知键的新内容可以再次请求横幅。通过 Windows 完整默认回归（协作 62 项）、便携包校验、Android 13 项单元测试及 lint。合成消息经生产 WinRT 桥写入实际 Windows 通知中心，核对了来源、标题、Unicode 正文和同键替换，随后删除合成条目。本次构建时没有已连接的 ADB 设备，真实聊天应用到新版横幅的验收仍待进行。另待验收第三方回复、媒体键、锁屏、物理拔插和长时功耗。

2.0.0-phase4.2 修复 Windows 横幅时间戳。实机 USB 合成通知在旧版 Windows 通知中心存有正确标题和正文，但 `displayTimestamp` 使用七位小数，符合 Windows 通知渲染已知的通用文案回退问题。新版只在 Toast XML 使用整秒 UTC，协议时间仍保留毫秒。将真实 USB 合成通知仅替换时间格式后重新提交给 WinRT，核对原应用、标题、正文和整秒时间均在。Windows 完整默认回归（协作 63 项）及便携包校验通过。参考 [Windows Community Toolkit 的兼容性记录](https://github.com/CommunityToolkit/WindowsCommunityToolkit/issues/1073)。

Android 0.4.2-local 增加应用选择器和分组控制界面。首次安装测试发现控制页视图被误加为自己的子视图，导致启动栈溢出，已修复。修正版覆盖安装并冷启动成功，实机验证四个控制页切换、组合编辑入口、应用列表加载、勾选、搜索，以及取消后配置一致。Android 14 项单元测试、lint 和 APK 签名校验通过。本轮界面测试没有发送桌面控制指令。

2.0.0-phase5 / Android 0.5.0-local。HyperOS 3 真机运行成品 USB 网络共享命令，Android 报告 `rndis0` 已共享，Windows 列出状态为 Up 的 Remote NDIS 网卡。验证范围是网卡和手机共享状态，未探测公网。关闭共享后恢复了 ADB 和原音频连接。实测保持同一 USB 设备在线时移除协作的 reverse 规则，空闲侦测会自动创建新规则，手机重新连接，音频进程仍运行。双向文件实机使用手机系统选择器和隔离电脑目录，各用合成二进制文件做 SHA-256 校验，结果一致。已核对真实资源管理器注册项，调用同一入口成功推送带中文、空格、& 和 % 的文件并核对哈希。Windows 回归（含桌面检查）、便携包校验、Android 21 项单元测试及 lint 通过。

2.0.0-phase6 / Android 0.6.0-local。用真机和同一套 Windows 源码的测试入口，从「USB 双向协作」按钮开启共享。原 scrcpy 纯音频进程随 USB 重新枚举退出，程序自动为同一手机启动新的音频进程。Android 确认 `rndis0` 已共享，Windows 确认 Remote NDIS 网卡已连接。Windows 全量回归、便携包校验、Android 21 项单元测试、lint 和 APK 签名校验通过。

Android 16 真机覆盖安装时，HyperOS 曾在通知访问仍获授权的情况下拒绝后台绑定。放行传声的后台自启动后，再次覆盖安装可在未打开应用界面时恢复前台服务和通知监听。在此设备上，标准电池优化豁免与应用详情页的省电设置仍不足以阻止 Greeze 冻结传声。调试中核对固件中的 `MILLET_NO_RESTRICT_APP`，只追加传声包名作为设备专用豁免。这项固件设置由本机调试配置，应用本身使用标准 Android 权限与前台服务。

设置设备豁免后，实测手机持续锁屏 132 秒，应用界面处于后台，CPU 唤醒锁仍有效。随后发布合成通知，2 秒内在 Windows 通知中心读到完整标题和正文，系统通知的横幅抑制标记为关闭。随后恢复原应用筛选名单，确认协作服务及通知监听恢复。长时间功耗、整夜运行和手机重启尚未实测。

2.0.0-phase7 / Android 0.7.0-local。小米真机通过 USB 操作独立 Windows 测试窗口，轻点和长按依次收到一次 Left 和一次 Right。Windows 原生通知测试确认辅助进程空闲退出，重启后成功更新一条通知、保留另一条并完成撤回。Windows 回归和便携包校验、Android 21 项单元测试、lint 与签名校验通过。

本机 USB 音频与通知连接、手机应用退到后台时采样 30 秒。新版 Windows 主进程工作集 61.3 MiB，CPU 按整机折算并四舍五入为 0.00%。Android 配套进程 PSS 约 59.6 MiB，平均占单个 CPU 核心 0.23%。原 Windows 通知辅助进程约占 77.5 MiB，新版在通知空闲一分钟后释放。已确认手机亮屏时没有持有传声的通知唤醒锁，尚未测量整夜电耗。

## 2026-11-30 · 投屏中文输入与通知点击

Windows 2.0.0-phase8 配合原有 Android 0.7.0-local。Windows 输入法提交文字后，scrcpy 4.1 的服务端补丁会将无法映射到按键的整次提交写入手机剪贴板，并向当前输入框发送粘贴键。测试者在小米 Android 16 真机输入框中确认「你好传声」完整上屏。构建脚本、补丁和许可证见 `vendor/scrcpy`。

Windows 为传声注册桌面 Toast 的 COM 激活回调。通知携带当前条目的随机标识，只有对应 USB 会话仍通过认证且通知仍在列表中时，才能定位来源应用。传声解析该 Android 用户的桌面入口，并开启或还原对应设备的画面。桌面回归和便携包校验通过；实机验证从 Windows 的 COM 回调进入投屏并启动 QQ。

## 2026-11-30 · 通知正文点击与熄屏打开

Windows 2.0.0-phase8.1 使用 Windows 自带的 WinRT 通知接口在托盘进程中发布手机通知，接收活跃卡片点击并保留 COM 激活。每条通知可从正文或「熄屏打开」进入投屏。在 Windows 11 通知中心点击卡片正文后，测试者在小米真机上确认电脑出现投屏、手机保持黑屏。自动化覆盖打开动作、仅对支持回复的通知显示快捷回复，以及通知授权和失效检查。

从通知打开画面时会请求 Android 正常唤醒并关闭实体屏幕；系统可直接解除滑动或已受信任的锁屏。若 Android 要求 PIN、图案或生物识别，仍须验证。手机端沿用 0.7.0-local 的回复权限与锁屏策略，未实测向第三方联系人发送消息。
