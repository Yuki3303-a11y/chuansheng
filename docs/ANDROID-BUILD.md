# Android 16 本地构建工具链

准备日期：2026-11-21。所有工具、下载与缓存位于已被 Git 忽略的 `tools/android-build/`，没有修改系统 PATH，也没有安装 Android Studio、模拟器或 NDK。

## 固定版本

| 项目 | 版本 |
| --- | --- |
| JDK | Eclipse Temurin 17.0.21.1+2，Windows x64 |
| Gradle | 8.13 |
| Android Gradle Plugin | 8.13.2 |
| Kotlin Android Gradle Plugin | 2.3.10 |
| compileSdk / targetSdk | 36（Android 16） |
| SDK Build Tools | 36.0.0；项目显式设置 `buildToolsVersion = "36.0.0"` |
| SDK Command-line Tools | 19.0（下载编号 13114758） |
| Platform Tools | 37.0.3 |

AGP 8.13 支持 API 36.1，要求 Gradle 8.13 和 JDK 17。AGP 8.13.2 支持 Kotlin 2.3；Kotlin 2.3.10 的官方兼容范围包含上述 Gradle 和 AGP。Gradle `--version` 中显示的内嵌 Kotlin 2.0.21 是构建脚本运行时，与应用 Kotlin 插件版本不同。

## 本机调用

在仓库根目录运行：

```powershell
. ./tools/android-build/env.ps1
java -version
gradle --version
& "$env:ANDROID_HOME/cmdline-tools/19.0/bin/sdkmanager.bat" --sdk_root="$env:ANDROID_HOME" --list_installed
```

`env.ps1` 只修改当前 PowerShell 进程；它同时将 Android 用户目录和 Gradle 缓存指向工具目录。SDK 根目录为 `tools/android-build/sdk`。`android/` 工程已包含 Gradle Wrapper，固定 8.13 并填写下面的 distributionSha256Sum。

```powershell
. ./tools/android-build/env.ps1
./android/gradlew.bat -p android testDebugUnitTest assembleDebug --console=plain --no-daemon
```

本机 Wrapper 首次下载 Gradle 遇到网络超时，已用同版本、校验通过的便携 Gradle 完成构建：`gradle -p android testDebugUnitTest assembleDebug --console=plain --no-daemon`。这不是跳过测试。APK 输出为 `android/app/build/outputs/apk/debug/app-debug.apk`；debug 签名仅用于本地测试，正式分发须使用妥善保管的发布签名。

## 重新准备

从官方地址下载并验证，再解压：

- [Temurin JDK 官方发布](https://github.com/adoptium/temurin17-binaries/releases/tag/jdk-17.0.21.1%2B2)：`OpenJDK17U-jdk_x64_windows_hotspot_17.0.21.1_2.zip`，解压到 `tools/android-build/jdk/`。
- [Gradle 8.13 binary ZIP](https://downloads.gradle.org/distributions/gradle-8.13-bin.zip)：解压到 `tools/android-build/`。
- [Android command-line tools](https://dl.google.com/android/repository/commandlinetools-win-13114758_latest.zip)：将包内 `cmdline-tools` 目录放到 `tools/android-build/sdk/cmdline-tools/19.0/`。

| 文件 | 校验类型 | 官方校验值 |
| --- | --- | --- |
| JDK ZIP | SHA-256 | `eafba0944f777abdc74d5aad16049c9b5a1275b6ce99e2939ba9f7f3e6f08c87` |
| Gradle ZIP | SHA-256 | `20f1b1176237254a6fc204d8434196fa11a4cfb387567519c61556e8710aed78` |
| commandlinetools-win-13114758_latest.zip | SHA-1 | `54a582f3bf73e04253602f2d1c80bd5868aac115` |
| platform-36_r02.zip | SHA-1 | `2c1a80dd4d9f7d0e6dd336ec603d9b5c55a6f576` |
| build-tools_r36_windows.zip | SHA-1 | `f16ccffd34de8790dede813a6c7d8e2c11a27b50` |
| platform-tools_r37.0.3-win.zip | SHA-1 | `7fea85bc18d0480bc81d3603952d666f49496e5a` |

Android 包的校验值来自 Google HTTPS SDK repository XML；保留了本机快照 `tools/android-build/repository.xml`。SHA-1 用于匹配 Google 提供的包完整性记录，不作为独立的发布者身份认证。安装官方包的一般命令：

```powershell
& "$env:ANDROID_HOME/cmdline-tools/19.0/bin/sdkmanager.bat" --sdk_root="$env:ANDROID_HOME" --licenses
& "$env:ANDROID_HOME/cmdline-tools/19.0/bin/sdkmanager.bat" --sdk_root="$env:ANDROID_HOME" 'platforms;android-36' 'build-tools;36.0.0' 'platform-tools'
```

首次准备需要接受 Android SDK license。本机已通过 SDK Manager 19.0 完成许可接受。若网络中断，重试下载并核对完整校验值；本机通过 HTTPS Range 分段下载解决了完整 ZIP 连接提前断开的问题，不关闭 TLS 校验，也不使用非官方镜像。

## 官方依据

- [AGP 8.13 release notes](https://developer.android.com/build/releases/agp-8-13-0-release-notes)
- [Kotlin Gradle compatibility](https://kotlinlang.org/docs/gradle-configure-project.html)
- [SDK Manager](https://developer.android.com/tools/sdkmanager)
- [Google SDK package repository](https://dl.google.com/android/repository/repository2-1.xml)
- [Gradle 8.13 checksum](https://services.gradle.org/distributions/gradle-8.13-bin.zip.sha256)
- [Adoptium release API](https://api.adoptium.net/v3/assets/latest/17/hotspot?architecture=x64&image_type=jdk&os=windows&vendor=eclipse)

固定 Command-line Tools 19.0 是为了使用传统 SDK Manager。23.0 的 sdkmanager 已改为 Android CLI 下载入口，在本机网络条件下启动时下载失败；未将它作为可用管理工具。

## 验证记录

2026-11-21 本机执行：JDK `-version`、Gradle `--version`、SDK Manager 19.0 `--version` 和 `--list_installed` 均成功。安装清单显示 API 36 revision 2、Build Tools 36.0.0、Platform Tools 37.0.3。`aapt2 version` 成功；`android.jar` 存在。`--licenses` 最终报告全部 SDK package licenses 已接受；旧管理器查询部分无关系统镜像索引时出现 404，不影响以上本地包识别。本记录仅覆盖工具链，应用构建结果由实际 Android 工程单独验证。

在新检出中重新创建本地 `tools/android-build/env.ps1`：

```powershell
$env:JAVA_HOME = Join-Path $PSScriptRoot 'jdk/jdk-17.0.21.1+2'
$env:ANDROID_HOME = Join-Path $PSScriptRoot 'sdk'
$env:ANDROID_SDK_ROOT = $env:ANDROID_HOME
$env:ANDROID_USER_HOME = Join-Path $PSScriptRoot 'android-user'
$env:GRADLE_USER_HOME = Join-Path $PSScriptRoot 'gradle-user-home'
$env:Path = "$env:JAVA_HOME\bin;$PSScriptRoot\gradle-8.13\bin;$env:Path"
```
