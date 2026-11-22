package io.github.chuansheng.companion

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.os.PowerManager
import android.util.Log

internal object UsbBackground {
    fun enabled(context: Context): Boolean = Settings.prefs(context).let {
        it.getBoolean("enabled", false) && !it.getString("token", null).isNullOrEmpty()
    }

    fun batteryExempt(context: Context): Boolean =
        context.getSystemService(PowerManager::class.java).isIgnoringBatteryOptimizations(context.packageName)

    fun restore(context: Context) {
        if (!enabled(context) || UsbService.current != null) return
        try {
            context.startForegroundService(Intent(context, UsbService::class.java))
        } catch (error: IllegalStateException) {
            Log.i("TransmitUsb", "系统暂不允许后台恢复协作", error)
        } catch (error: SecurityException) {
            Log.i("TransmitUsb", "后台恢复协作受系统权限限制", error)
        }
    }
}

class UsbRestartReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action == Intent.ACTION_BOOT_COMPLETED || intent.action == Intent.ACTION_MY_PACKAGE_REPLACED) {
            UsbBackground.restore(context)
        }
    }
}
