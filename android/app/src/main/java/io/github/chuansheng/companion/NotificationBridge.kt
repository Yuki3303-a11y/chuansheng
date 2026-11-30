package io.github.chuansheng.companion

import android.service.notification.*
import android.app.*
import android.content.ComponentName
import android.content.Context
import android.os.Build
import android.provider.Settings as SystemSettings
import org.json.JSONObject

class NotificationBridge : NotificationListenerService() {
    companion object {
        @Volatile var current: NotificationBridge? = null; private set

        internal fun accessGranted(context: Context): Boolean {
            val component = ComponentName(context, NotificationBridge::class.java)
            return if (Build.VERSION.SDK_INT >= 27) {
                context.getSystemService(NotificationManager::class.java).isNotificationListenerAccessGranted(component)
            } else {
                SystemSettings.Secure.getString(context.contentResolver, "enabled_notification_listeners")
                    ?.split(':')?.any { ComponentName.unflattenFromString(it) == component } == true
            }
        }
        internal fun requestRebindIfGranted(context: Context) {
            if (current == null && accessGranted(context)) {
                val component = ComponentName(context, NotificationBridge::class.java)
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

    fun frame(sbn: StatusBarNotification): JSONObject? {
        if (sbn.packageName == packageName || sbn.key.length > 1024) return null
        val privacy=Settings.privacy(this)
        if (!privacy.allows(sbn.packageName)) return null
        val (title, text) = preview(sbn.notification)
        val content=privacy.content(sbn.packageName,title,text)
        val app=try { packageManager.getApplicationLabel(packageManager.getApplicationInfo(sbn.packageName,0)).toString() } catch (_: Exception) { sbn.packageName }
        if (sbn.key.contains('\u0000')) return null
        val quiet = sbn.notification.flags and (Notification.FLAG_ONGOING_EVENT or Notification.FLAG_GROUP_SUMMARY) != 0
        return JSONObject().put("type","notification").put("key",sbn.key).put("package",sbn.packageName.take(256)).put("app",app.replace("\u0000", "").take(256)).put("title",content.first).put("text",content.second).put("time",sbn.postTime).put("quiet",quiet)
    }
}
