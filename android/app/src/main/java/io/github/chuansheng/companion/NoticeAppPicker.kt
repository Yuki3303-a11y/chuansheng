package io.github.chuansheng.companion

import android.app.Activity
import android.app.AlertDialog
import android.content.Context
import android.content.Intent
import android.text.SpannableString
import android.text.Spanned
import android.text.style.RelativeSizeSpan
import android.view.View
import android.view.ViewGroup
import android.view.WindowManager
import android.widget.ArrayAdapter
import android.widget.CheckedTextView
import android.widget.LinearLayout
import android.widget.ListView
import android.widget.SearchView
import android.widget.Switch
import android.widget.TextView
import java.text.Collator

internal fun Context.dp(value: Int) = (resources.displayMetrics.density * value + 0.5f).toInt()

private data class NoticeApp(val pkg: String, val label: String)

/** The picker keeps its draft independent of the currently applied rules. */
internal fun Activity.pickNoticeApps(
    title: String,
    checked: Set<String>,
    onlySelected: Boolean? = null,
    onSave: (Set<String>, Boolean?) -> Unit
) {
    val selected = checked.toMutableSet()
    val layout = LinearLayout(this).apply {
        orientation = LinearLayout.VERTICAL
        setPadding(dp(20), dp(4), dp(20), 0)
        isFocusableInTouchMode = true
    }
    val mode = onlySelected?.let { initial ->
        Switch(this).apply {
            text = "只同步勾选的应用"
            isChecked = initial
            minHeight = dp(48)
            layout.addView(this)
        }
    }
    val summary = TextView(this).apply {
        setPadding(0, dp(6), 0, dp(4))
        layout.addView(this)
    }
    val search = SearchView(this).apply {
        queryHint = "搜索应用名或包名"
        isIconifiedByDefault = false
        layout.addView(this)
    }
    val list = ListView(this).apply {
        layout.addView(this, ViewGroup.LayoutParams.MATCH_PARENT,
            dp((resources.configuration.screenHeightDp * 0.38).toInt().coerceIn(125, 330)))
    }
    val adapter = object : ArrayAdapter<NoticeApp>(this, android.R.layout.simple_list_item_multiple_choice) {
        override fun getView(position: Int, convertView: View?, parent: ViewGroup): View {
            val row = super.getView(position, convertView, parent) as CheckedTextView
            val app = getItem(position)!!
            row.text = if (app.label == app.pkg) app.pkg else SpannableString("${app.label}\n${app.pkg}").apply {
                setSpan(RelativeSizeSpan(0.75f), app.label.length + 1, length, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE)
            }
            row.isChecked = app.pkg in selected
            return row
        }
    }.apply { setNotifyOnChange(false) }
    list.adapter = adapter
    var apps = emptyList<NoticeApp>()
    var loaded = false
    fun render(filter: Boolean = true) {
        if (filter) {
            val query = search.query.toString().trim()
            adapter.setNotifyOnChange(false)
            adapter.clear()
            adapter.addAll(apps.filter { it.label.contains(query, true) || it.pkg.contains(query, true) })
        }
        val count = when {
            mode?.isChecked == false -> "同步范围：全部应用"
            mode?.isChecked == true && selected.isEmpty() -> "同步范围：未选应用，暂停转发"
            else -> "已勾选 ${selected.size} 个应用"
        }
        val status = when {
            !loaded -> "正在读取应用…"
            adapter.count == 0 -> "没有匹配的应用"
            else -> ""
        }
        summary.text = listOf(count, status).filter { it.isNotEmpty() }.joinToString("  ·  ")
        adapter.notifyDataSetChanged()
    }
    mode?.setOnCheckedChangeListener { _, _ -> render(false) }
    list.setOnItemClickListener { _, _, position, _ ->
        val id = adapter.getItem(position)!!.pkg
        if (!selected.add(id)) selected.remove(id)
        mode?.isChecked = true
        render(false)
    }
    search.setOnQueryTextListener(object : SearchView.OnQueryTextListener {
        override fun onQueryTextSubmit(query: String?) = false
        override fun onQueryTextChange(newText: String?): Boolean { render(); return true }
    })
    render()
    val dialog = AlertDialog.Builder(this)
        .setTitle(title)
        .setView(layout)
        .setNegativeButton("取消", null)
        .setPositiveButton("保存") { _, _ -> onSave(selected.toSet(), mode?.isChecked) }
        .show()
    dialog.window?.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_STATE_ALWAYS_HIDDEN)
    layout.requestFocus()

    val appContext = applicationContext
    val saved = Settings.privacy(appContext).let { it.whitelist + it.blacklist + it.hidden } + checked
    Thread({
        val choices = discoverNoticeApps(appContext, saved)
        runOnUiThread {
            if (!isDestroyed && dialog.isShowing) {
                apps = choices
                loaded = true
                render()
            }
        }
    }, "notice-app-picker").start()
}

@Suppress("DEPRECATION") // Keep the PackageManager overload available on Android 8–12.
private fun discoverNoticeApps(context: Context, saved: Set<String>): List<NoticeApp> {
    val manager = context.packageManager
    val launcher = Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER)
    val launchable = manager.queryIntentActivities(launcher, 0).map { it.activityInfo.packageName }
    val active = try {
        NotificationBridge.current?.activeNotifications.orEmpty().map { it.packageName }
    } catch (_: SecurityException) { emptyList() }
    val collator = Collator.getInstance()
    return (launchable + active + saved).toSet().filter { it != context.packageName }.map { pkg ->
        val label = try {
            manager.getApplicationLabel(manager.getApplicationInfo(pkg, 0)).toString()
        } catch (_: android.content.pm.PackageManager.NameNotFoundException) { pkg }
        NoticeApp(pkg, label.ifBlank { pkg })
    }.sortedWith { left, right ->
        collator.compare(left.label, right.label).takeIf { it != 0 } ?: left.pkg.compareTo(right.pkg)
    }
}
