package io.github.chuansheng.companion

import android.service.notification.*
import android.app.Notification
import org.json.JSONObject

class NotificationBridge : NotificationListenerService() {
    companion object { @Volatile var current: NotificationBridge? = null; private set }
    override fun onListenerConnected() { current=this; UsbService.current?.resync() }
    override fun onListenerDisconnected() { current=null; UsbService.current?.listenerLost() }
    override fun onDestroy() { if (current === this) { current=null; UsbService.current?.listenerLost() }; super.onDestroy() }
    override fun onNotificationPosted(sbn: StatusBarNotification) { UsbService.current?.posted(sbn) }
    override fun onNotificationRemoved(sbn: StatusBarNotification) { UsbService.current?.removed(sbn.key) }
    fun frame(sbn: StatusBarNotification): JSONObject? {
        if (sbn.packageName == packageName || sbn.key.length > 1024) return null
        val privacy=Settings.privacy(this)
        if (!privacy.allows(sbn.packageName)) return null
        val extras=sbn.notification.extras
        val title=extras.getCharSequence(Notification.EXTRA_TITLE)?.toString().orEmpty()
        val text=extras.getCharSequence(Notification.EXTRA_BIG_TEXT)?.toString() ?: extras.getCharSequence(Notification.EXTRA_TEXT)?.toString().orEmpty()
        val content=privacy.content(sbn.packageName,title.replace("\u0000", "").take(4096),text.replace("\u0000", "").take(16000))
        val app=try { packageManager.getApplicationLabel(packageManager.getApplicationInfo(sbn.packageName,0)).toString() } catch (_: Exception) { sbn.packageName }
        if (sbn.key.contains('\u0000')) return null
        return JSONObject().put("type","notification").put("key",sbn.key).put("package",sbn.packageName.take(256)).put("app",app.replace("\u0000", "").take(256)).put("title",content.first).put("text",content.second).put("time",sbn.postTime).put("reply",false)
    }
}
