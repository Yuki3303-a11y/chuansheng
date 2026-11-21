package io.github.chuansheng.companion

import android.content.Context

object Settings {
    fun prefs(c: Context) = c.getSharedPreferences("private_pairing", Context.MODE_PRIVATE)
    fun list(c: Context, key: String): Set<String> = prefs(c).getString(key, "")!!.split(',', '\n').map { it.trim() }.filter { it.isNotEmpty() }.toSet()
    fun privacy(c: Context) = Privacy(prefs(c).getBoolean("hide", true), list(c,"black"), list(c,"white"), list(c,"hidden"), list(c,"words"))
}
