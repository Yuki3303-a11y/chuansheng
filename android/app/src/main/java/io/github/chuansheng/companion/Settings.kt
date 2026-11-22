package io.github.chuansheng.companion

import android.content.Context

object Settings {
    fun prefs(c: Context) = c.getSharedPreferences("private_pairing", Context.MODE_PRIVATE)
    fun list(c: Context, key: String): Set<String> = prefs(c).getString(key, "")!!.split(',', '\n').map { it.trim() }.filter { it.isNotEmpty() }.toSet()
    fun privacy(c: Context): Privacy {
        val prefs = prefs(c)
        val allowed = list(c, "white")
        return Privacy(
            hideAll = prefs.getBoolean("hide", true),
            blacklist = list(c, "black"),
            whitelist = allowed,
            hidden = list(c, "hidden"),
            words = list(c, "words"),
            // Older installs used an empty whitelist to mean "all".
            onlySelected = prefs.getBoolean("white_only", allowed.isNotEmpty())
        )
    }
}
