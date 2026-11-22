# USB 协作协议 v1（实现约定）

## 传输和信任边界

Windows 为当前一台已配对 USB 设备使用一个 IPv4 loopback TcpListener，随机主机端口；`adb -s SERIAL reverse --no-rebind tcp:39871 tcp:HOSTPORT`。不绑定 0.0.0.0，不连接互联网。Android 仅连接 127.0.0.1:39871。未经配对不会创建通道；停止协作时关闭 socket 并移除本程序创建的 reverse 映射。创建前持久记录本次主机端口，崩溃后只回收与记录完全相符的旧映射；遇到未知映射保留并报告冲突，不重启 ADB 服务。

配对由 Windows UI 发起，生成 32 字节随机密钥，使用明确组件 `am start -n io.github.chuansheng.companion/.MainActivity` 传递 `pair_token`（64 位小写十六进制）、`pair_name`。Android 必须显示确认对话框，用户同意前不保存新密钥、不替换旧配对。密钥 Windows 使用当前用户 DPAPI，Android 使用不备份的私有存储。密钥及通知正文不写日志。

本方案依赖已授权 ADB 与两端本机访问边界，不声称防御已控制当前 Windows 用户、Root 手机或 ADB 调试权限的攻击者。不申请 Root。配对参数不向外网传输；有权观察本机进程命令行的程序属于本机信任边界。

## 帧和认证

每帧：4 字节无符号大端长度 + UTF-8 JSON 对象。长度 1..65536，严格 UTF-8，JSON 深度不超过 16；先验证长度再分配内存。连接/握手超时 5 秒，活动连接读取超时 45 秒；手机每 15 秒发送 ping，电脑回应 pong。断线使用 1/2/4/8/15 秒退避，只恢复已授权功能。旧连接关闭后不重放控制或回复。

1. Windows → `{"type":"challenge","version":1,"nonce":"64hex"}`。
2. Android → `{"type":"auth","version":1,"nonce":"64hex","proof":"64hex"}`。
   proof = HMAC-SHA256(rawToken, UTF8("phone:" + serverNonce + ":" + clientNonce))。
3. Windows → `{"type":"ready","proof":"64hex","notifications":true,"control":false,"reply":false,"lock":false}`。
   proof = HMAC-SHA256(rawToken, UTF8("pc:" + serverNonce + ":" + clientNonce))。

失败立即断开，固定时间比较 proof。手机验证 ready 后才发送数据。nonce 每次重新生成，认证不能重放。帧正文不另行加密，限本机回环和已授权 USB ADB 通道。权限变化发送 `permissions`（同 ready 权限字段），关闭通知应清除 Windows 当前镜像和通知中心记录。

## 通知

- `snapshot_begin` / 多条 `notification` / `snapshot_end`：首次与重连同步当前通知，完成后删除旧会话中已不存在的通知。快照不逐条弹横幅。
- `notification`：`key`（系统通知 key，最多1024字符）、`package`、`app`、`title`、`text`、`time`（Unix 毫秒）、`reply`（布尔），可选 `quiet`（常驻通知或群组摘要）。字段均限制长度。相同 key 的实时更新复用 Windows Toast 标识。发布时间和标题或正文均更新时，可以再次请求横幅。快照和 `quiet` 项始终静默。
- `removed`：`key`，移除列表和 Windows 通知中心对应条目。
- `listener`：`enabled` 布尔，手机撤销通知权限时立即报告 false 并清空镜像。
- `reply`（电脑→手机）：`id`、`key`、`time`（用户选中通知的原始 postTime）、`text`；仅用户明确点击发送、权限启用、对应实时 RemoteInput 仍存在且时间戳一致时执行一次。文字最多2000字符，不能含 NUL 或损坏的 UTF-16。手机锁屏时统一拒绝；隐私规则隐藏的通知也拒绝。当前只接受单一、明确支持自由文本的回复 action。
- `result`：`id`、`ok`、`message`。成功表示 Android PendingIntent 已提交，不等同于第三方服务端送达。

Windows 同时最多等待4个回复结果，15秒无确认则报告结果未知，断线/撤权清除等待，不自动重发。Android 回复排队最多2秒；每连接最多256个不同 ID，重复或超限拒绝。最终权限检查与提交共用授权锁，撤权完成后旧代请求不能提交。第三方应用若复用同 key 和完全相同 postTime 更新内容，时间戳无法区分；提交前还会重新核对当前 action，但不声称事务化锁定第三方通知生命周期。

过滤策略由 Android 在发送前实施。禁止名单优先；选择「只同步勾选的应用」时，仅允许名单内应用，零项时不转发通知。隐私模式、敏感词规则及指定隐藏内容的应用会隐藏标题和正文。不存持久通知历史。

## 手机端文件传输

Android 的 `auth.files` 表示客户端支持文件传输，Windows 的 `ready.files` / `permissions.files` 表示电脑已授权。旧端可以忽略新增字段。文件会话属于当前认证 socket，断开或取消权限时释放资源。

- 电脑共享单个文件。手机用 `file_query` 获取 `file_offer`，其中只有不透明的 `id`、文件名 `name` 和大小 `size`。空 ID 表示无共享。手机选好位置，再用 `file_get` 领取当前共享。
- 双向都用 `file_begin`、若干 `file_chunk`、`file_end`。手机上传先等待电脑的 `file_ack`。接收端核对完整长度并回应 `file_result`。任一端可发送 `file_cancel`。
- 每块最多 32768 原始字节，Base64 封装到已有 JSON 帧。大小使用非负 64 位字节数。传输不接收手机提供的 Windows 路径或电脑提供的 Android 路径。
- 同时仅一项传输。电脑待领文件最长十分钟且只能消费一次。接收端失败会丢弃临时文件，Android 文件提供方拒绝删除时会提示。

## 电脑控制（阶段3）

`control` 包含 `id`、`action` 和按动作定义的参数。所有控制需 Windows 显式启用 control；锁屏另外需要 lock，手机每次确认。

- `move`：`dx`、`dy`，每次 -200..200，限 120 次/秒；不回复高频移动。
- `click`：`button` left/right；`scroll`：`delta` -10..10。
- `text`：`text` 最多2000字符，Unicode SendInput，不执行脚本，不通过剪贴板转存。
- `key`：`name` 固定白名单 copy/paste/cut/undo/selectAll/switchWindow/enter/backspace/escape。
- `media`：`name` playPause/previous/next/volumeUp/volumeDown/mute。
- `lock`：锁定 Windows，不解锁。
- 自定义操作仅允许组合上述有限快捷键，最多8步，不接收文件路径、命令行或可执行代码。

拒绝未知动作、非法字段和超限请求。Windows 锁屏/安全桌面不接收输入，不要求管理员权限，不绕过 UIPI。低频动作返回 result，断线取消排队动作，防止重连后补执行。
