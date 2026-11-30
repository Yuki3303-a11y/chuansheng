# scrcpy 4.1 中文输入组件

`ime-server.jar` 是从 Genymobile/scrcpy 的 v4.1（提交 `2926c06c5dc3064ae6d8db706f1a98a37cfcf3f0`）构建的 Android 服务端。上游遵循 Apache-2.0，见本目录 LICENSE。传声在 `ime.patch` 中修改文本注入，仅在投屏时为子进程设置 SCRCPY_SERVER_PATH。仅音频连接沿用原始服务端。

稍有不同的第三方 scrcpy 客户端与此组件可能不兼容，构建便携版请使用 scrcpy 4.1。日常构建可直接使用随源码提供的 jar。要重新生成它，先准备 Git、tar、JDK 17、Android SDK Platform 36 和 Build Tools 36.0.0，并设置 JAVA_HOME、ANDROID_HOME 和 PATH。在 PowerShell 执行：

```powershell
git clone --branch v4.1 --depth 1 https://github.com/Genymobile/scrcpy.git tools/scrcpy-v4.1
./vendor/scrcpy/build-ime.ps1 -Source (Resolve-Path tools/scrcpy-v4.1).Path
./build.ps1 -Portable
```
