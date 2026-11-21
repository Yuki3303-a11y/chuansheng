# 传声 Android 配套程序

Kotlin 原生界面，Android 8+；目标 Android 16。通知与协作均不需要 Root。仅连接手机回环地址，经已授权 USB ADB reverse 到 Windows，不使用云账号。

构建需 JDK17、Android API36/Build Tools36.0.0：

```powershell
./gradlew.bat testDebugUnitTest assembleDebug
```

产物 `app/build/outputs/apk/debug/app-debug.apk` 是本地调试签名 APK，可通过 `adb -d install -r` 安装。不要将调试签名当作正式发行签名。固定的 Gradle Wrapper 校验发行包；完整工具准备见 [构建说明](../docs/ANDROID-BUILD.md)。

安装后在电脑的「USB 双向协作」点击配对。手机接受后，点击开始协作，按系统流程授权运行通知和通知访问；再在 Windows 勾选允许通知同步。配对凭据不是手机系统权限，两个步骤必须分别完成。

默认隐藏通知标题和正文。手机可设置黑名单、白名单、强制隐藏应用和额外敏感词；黑名单优先。验证码规则是保守启发式，不能保证识别所有敏感内容；隐私要求高时保留全部隐藏。Android 自己隐藏的敏感内容不会被绕过。

手机需要保留协作前台服务。HyperOS 可按需要手动允许自启动、将省电策略设为不限制；系统强停后应重新打开应用。程序不会自行修改这些系统设置。

解除配对在手机端删除密钥；电脑端也可独立撤销。通知只保留在 Windows 内存及系统通知中心，断线或撤销同步时清理本程序所属通知组；不写通知内容日志。手机收到别的应用通知并不保证它提供快捷回复。
