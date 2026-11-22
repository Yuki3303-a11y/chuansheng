package io.github.chuansheng.companion

import android.service.notification.*
import android.app.*
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.Bundle
import android.provider.Settings as SystemSettings
import org.json.JSONObject

class NotificationBridge : NotificationListenerService() {
    companion object {
        @Volatile var current: NotificationBridge? = null; private set

        internal fun requestRebindIfGranted(context: Context) {
            if (current != null) return
            val component = ComponentName(context, NotificationBridge::class.java)
            val granted = if (Build.VERSION.SDK_INT >= 27) {
                context.getSystemService(NotificationManager::class.java).isNotificationListenerAccessGranted(component)
            } else {
                SystemSettings.Secure.getString(context.contentResolver, "enabled_notification_listeners")
                    ?.split(':')?.any { ComponentName.unflattenFromString(it) == component } == true
            }
            if (granted) {
                try { requestRebind(component) } catch (_: SecurityException) { /* Access revoked concurrently. */ }
            }
        }
    }

    override fun onListenerConnected() {
        UsbService.authorizationGate.change { current=this }
        val service = UsbService.current
        if (service != null) service.resync()
        else if (UsbBackground.batteryExempt(this)) UsbBackground.restore(this)
    }

    private fun listenerEnded() {
        var wasCurrent = false
        UsbService.authorizationGate.change {
            wasCurrent = current === this
            if (wasCurrent) current = null
        }
        if (wasCurrent) UsbService.current?.listenerLost()
    }

    override fun onListenerDisconnected() { listenerEnded() }
    override fun onDestroy() { listenerEnded(); super.onDestroy() }
    override fun onNotificationPosted(sbn: StatusBarNotification) { UsbService.current?.posted(sbn) }
    override fun onNotificationRemoved(sbn: StatusBarNotification) { UsbService.current?.removed(sbn.key) }

    @Suppress("DEPRECATION") // getParcelableArray(String) also supports Android 11 and 12.
    private fun preview(notification: Notification): Pair<String, String> {
        val extras = notification.extras
        fun String?.visible() = this?.replace("\u0000", "")?.takeUnless { it.isBlank() }
        val message = if (Build.VERSION.SDK_INT >= 30) {
            // Read only the current message published by the notifier, never EXTRA_HISTORIC_MESSAGES.
            try {
                Notification.MessagingStyle.Message.getMessagesFromBundleArray(
                    extras.getParcelableArray(Notification.EXTRA_MESSAGES)
                ).lastOrNull()
            } catch (_: RuntimeException) { null }
        } else null
        val title = extras.getCharSequence(Notification.EXTRA_TITLE)?.toString().visible()
            ?: if (Build.VERSION.SDK_INT >= 30) message?.senderPerson?.name?.toString().visible().orEmpty() else ""
        val body = message?.text?.toString().visible()
            ?: extras.getCharSequence(Notification.EXTRA_BIG_TEXT)?.toString().visible()
            ?: extras.getCharSequenceArray(Notification.EXTRA_TEXT_LINES)?.lastOrNull()?.toString().visible()
            ?: extras.getCharSequence(Notification.EXTRA_TEXT)?.toString().visible().orEmpty()
        return title to body
    }

    private fun replyAction(sbn: StatusBarNotification): Notification.Action? {
        if (current !== this || sbn.packageName == packageName) return null
        val privacy=Settings.privacy(this)
        val (title, text) = preview(sbn.notification)
        if (!privacy.allows(sbn.packageName) || privacy.redacts(sbn.packageName,title,text)) return null
        val keyguard=getSystemService(KeyguardManager::class.java)
        if (keyguard.isDeviceLocked || keyguard.isKeyguardLocked) return null
        val actions=sbn.notification.actions.orEmpty().filter { action ->
            val pending=action.actionIntent
            pending != null && pending.creatorPackage==sbn.packageName &&
                !(Build.VERSION.SDK_INT>=31 && pending.isImmutable) &&
                action.remoteInputs.orEmpty().count { it.allowFreeFormInput } == 1 &&
                (Build.VERSION.SDK_INT<28 || action.semanticAction==Notification.Action.SEMANTIC_ACTION_REPLY || action.semanticAction==Notification.Action.SEMANTIC_ACTION_NONE)
        }
        return actions.singleOrNull()
    }
    fun reply(request: ReplyRequest, authorized: () -> Boolean): Pair<Boolean,String> {
        if (!authorized() || current !== this) return false to "回复权限或连接已失效"
        return try {
            // Query the system again; never cache a PendingIntent from an earlier notification snapshot.
            val live=getActiveNotifications(arrayOf(request.key)).singleOrNull() ?: return false to "通知已撤回或不存在"
            if (live.postTime!=request.time) return false to "通知已更新，请刷新后回复"
            val action=replyAction(live) ?: return false to "当前通知不支持回复或被隐私策略阻止"
            val input=action.remoteInputs.single { it.allowFreeFormInput }
            val fill=Intent()
            RemoteInput.addResultsToIntent(arrayOf(input),fill,Bundle().apply { putCharSequence(input.resultKey,request.text) })
            if (Build.VERSION.SDK_INT>=28) RemoteInput.setResultsSource(fill,RemoteInput.SOURCE_FREE_FORM_INPUT)
            val keyguard=getSystemService(KeyguardManager::class.java)
            // No keyguard dismissal or authentication bypass, even for actions without authenticationRequired.
            if (keyguard.isDeviceLocked || keyguard.isKeyguardLocked || (Build.VERSION.SDK_INT>=31 && action.isAuthenticationRequired && keyguard.isDeviceLocked)) return false to "请先在手机解锁后回复"
            val latest=getActiveNotifications(arrayOf(request.key)).singleOrNull() ?: return false to "通知已撤回或不存在"
            if (latest.postTime!=request.time) return false to "通知已更新，请刷新后回复"
            val latestAction=replyAction(latest) ?: return false to "回复操作已失效或被隐私策略阻止"
            if (latestAction.actionIntent != action.actionIntent || latestAction.remoteInputs.none { it.allowFreeFormInput && it.resultKey==input.resultKey }) return false to "通知回复操作已变化，请刷新后重试"
            if (!authorized() || current !== this) return false to "回复权限或连接已失效"
            action.actionIntent.send(this,0,fill)
            true to "手机已提交回复请求，不代表消息已送达"
        } catch (_: PendingIntent.CanceledException) { false to "回复操作已失效" }
        catch (_: SecurityException) { false to "系统拒绝回复或通知权限已撤销" }
        catch (_: Exception) { false to "回复未提交" }
    }
    fun frame(sbn: StatusBarNotification): JSONObject? {
        if (sbn.packageName == packageName || sbn.key.length > 1024) return null
        val privacy=Settings.privacy(this)
        if (!privacy.allows(sbn.packageName)) return null
        val (title, text) = preview(sbn.notification)
        val content=privacy.content(sbn.packageName,title,text)
        val app=try { packageManager.getApplicationLabel(packageManager.getApplicationInfo(sbn.packageName,0)).toString() } catch (_: Exception) { sbn.packageName }
        if (sbn.key.contains('\u0000')) return null
        val quiet = sbn.notification.flags and (Notification.FLAG_ONGOING_EVENT or Notification.FLAG_GROUP_SUMMARY) != 0
        return JSONObject().put("type","notification").put("key",sbn.key).put("package",sbn.packageName.take(256)).put("app",app.replace("\u0000", "").take(256)).put("title",content.first).put("text",content.second).put("time",sbn.postTime).put("quiet",quiet).put("reply",UsbService.current?.canReply==true && replyAction(sbn)!=null)
    }
}
