package io.github.chuansheng.companion

import android.app.Activity
import android.content.ActivityNotFoundException
import android.content.ContentResolver
import android.content.Intent
import android.database.Cursor
import android.net.Uri
import android.provider.DocumentsContract
import android.provider.OpenableColumns
import android.text.format.Formatter
import android.view.View
import android.widget.Button
import android.widget.LinearLayout
import android.widget.ProgressBar
import android.widget.TextView
import android.widget.Toast
import java.io.IOException

internal data class FileSelection(val session: UsbFileSession, val offer: FileMeta?, val startedAt: Long)

internal class FilePanel(private val activity: Activity, selection: FileSelection?) : LinearLayout(activity) {
    private val status = TextView(activity)
    private val offered = TextView(activity)
    private val progressText = TextView(activity)
    private val progress = ProgressBar(activity, null, android.R.attr.progressBarStyleHorizontal).apply { max = 100 }
    private val sendButton = Button(activity).apply { text = "选择手机文件并发送"; primaryAction() }
    private val refreshButton = Button(activity).apply { text = "刷新电脑分享" }
    private val receiveButton = Button(activity).apply { text = "选择保存位置并接收"; primaryAction() }
    private val cancelButton = Button(activity).apply { text = "取消传输" }
    var pending = selection; private set

    init {
        orientation = VERTICAL
        heading("发送到电脑")
        addView(status)
        addView(sendButton)
        heading("从电脑接收")
        listOf(offered, refreshButton, receiveButton, progressText, progress, cancelButton).forEach { addView(it) }
        sendButton.setOnClickListener { pick(false) }
        receiveButton.setOnClickListener { pick(true) }
        refreshButton.setOnClickListener { UsbService.current?.fileSession?.refresh(); refresh() }
        cancelButton.setOnClickListener { UsbService.current?.fileSession?.cancel(); refresh() }
        refresh()
    }

    fun refresh() {
        val state = UsbService.current?.fileSession?.state()
        val offer = state?.offer
        status.text = state?.status ?: "请连接 USB，并在支持文件传输的电脑端开启文件传输。"
        offered.text = if (offer == null) "电脑当前没有可接收的文件" else
            "电脑分享：${offer.name}（${sizeText(offer.size)}）"
        val ready = state != null && !state.busy && pending == null
        sendButton.isEnabled = ready
        refreshButton.isEnabled = ready
        receiveButton.isEnabled = ready && offer != null
        cancelButton.visibility = if (state?.busy == true) View.VISIBLE else View.GONE
        val size = state?.size
        val showProgress = state?.busy == true && size != null
        progress.visibility = if (showProgress) View.VISIBLE else View.GONE
        progressText.visibility = progress.visibility
        if (showProgress) {
            progress.progress = if (size == 0L) 0 else (state.bytes.toDouble() / size * 100).toInt()
            progressText.text = "${state.name}\n${sizeText(state.bytes)} / ${sizeText(size)}"
        }
    }

    private fun sizeText(bytes: Long) = Formatter.formatFileSize(activity, bytes)

    @Suppress("DEPRECATION")
    private fun pick(receive: Boolean) {
        val session = UsbService.current?.fileSession ?: return
        val state = session.state()
        if (state.busy || pending != null) return
        val offer = if (receive) state.offer ?: return else null
        val intent = Intent(if (receive) Intent.ACTION_CREATE_DOCUMENT else Intent.ACTION_OPEN_DOCUMENT).apply {
            addCategory(Intent.CATEGORY_OPENABLE)
            type = if (receive) "application/octet-stream" else "*/*"
            if (offer != null) putExtra(Intent.EXTRA_TITLE, offer.name)
        }
        pending = FileSelection(session, offer, System.currentTimeMillis())
        try {
            activity.startActivityForResult(intent, if (receive) RECEIVE else SEND)
        } catch (_: ActivityNotFoundException) {
            pending = null
            notice("系统文件选择器不可用")
        }
        refresh()
    }

    fun result(requestCode: Int, resultCode: Int, data: Intent?): Boolean {
        if (requestCode != SEND && requestCode != RECEIVE) return false
        val selection = pending
        pending = null
        val uri = data?.data?.takeIf { it.scheme == ContentResolver.SCHEME_CONTENT }
        if (resultCode == Activity.RESULT_OK && uri != null) {
            val resolver = activity.contentResolver
            val valid = selection != null && UsbService.current?.fileSession === selection.session
            if (requestCode == SEND) {
                if (!valid || selection.offer != null ||
                    !selection.session.upload { openPickedFile(resolver, uri) }) notice("文件连接已变化，请重新选择要发送的文件")
            } else if (data.flags and Intent.FLAG_GRANT_WRITE_URI_PERMISSION != 0) {
                val target = newDestination(resolver, uri, selection?.startedAt)
                if (!valid || selection.offer == null || !selection.session.download(selection.offer, target)) {
                    notice("电脑分享或连接已变化，请刷新后重新选择保存位置")
                    Thread({
                        if (!runCatching { target.delete() }.getOrDefault(false)) {
                            activity.runOnUiThread { notice("未完成的文件可能仍在选定位置") }
                        }
                    }, "usb-document-cleanup").start()
                }
            } else notice("未获得保存位置的写入权限，请重新选择")
        } else if (resultCode == Activity.RESULT_OK) notice("无法打开系统文件，请重新选择")
        refresh()
        return true
    }

    private fun notice(message: String) = Toast.makeText(activity, message, Toast.LENGTH_LONG).show()

    companion object {
        private const val SEND = 100
        private const val RECEIVE = 101
    }
}

private fun newDestination(resolver: ContentResolver, uri: Uri, startedAt: Long?): NewFile {
    var checked = false
    var fresh = false
    fun isNewDocument(): Boolean {
        if (!checked) {
            checked = true
            if (startedAt != null) {
                // DocumentsUI can also return an existing file after confirming replacement.
                // Preserve any document whose metadata does not identify a fresh, empty file.
                val modified = DocumentsContract.Document.COLUMN_LAST_MODIFIED
                resolver.query(uri, arrayOf(OpenableColumns.SIZE, modified), null, null, null)?.use { cursor ->
                    val sizeColumn = cursor.getColumnIndex(OpenableColumns.SIZE)
                    val modifiedColumn = cursor.getColumnIndex(modified)
                    fresh = cursor.moveToFirst() && sizeColumn >= 0 && modifiedColumn >= 0 &&
                        cursor.getType(sizeColumn) == Cursor.FIELD_TYPE_INTEGER && cursor.getLong(sizeColumn) == 0L &&
                        cursor.getType(modifiedColumn) == Cursor.FIELD_TYPE_INTEGER && cursor.getLong(modifiedColumn) >= startedAt
                }
            }
        }
        return fresh
    }
    return NewFile(
        open = {
            if (!isNewDocument()) throw DestinationNotNew()
            resolver.openOutputStream(uri, "wt")
        },
        delete = { !isNewDocument() || DocumentsContract.deleteDocument(resolver, uri) }
    )
}

private fun openPickedFile(resolver: ContentResolver, uri: Uri): PickedFile {
    var name: String? = null
    var size: Long? = null
    resolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { cursor ->
        if (cursor.moveToFirst()) {
            val nameColumn = cursor.getColumnIndex(OpenableColumns.DISPLAY_NAME)
            val sizeColumn = cursor.getColumnIndex(OpenableColumns.SIZE)
            if (nameColumn >= 0) name = cursor.getString(nameColumn)
            if (sizeColumn >= 0 && cursor.getType(sizeColumn) == Cursor.FIELD_TYPE_INTEGER) {
                size = cursor.getLong(sizeColumn).takeIf { it >= 0 }
            }
        }
    }
    val displayName = name ?: throw IOException("Missing file name")
    val descriptor = resolver.openAssetFileDescriptor(uri, "r") ?: throw IOException("Cannot open document")
    return try {
        val length = size ?: descriptor.length
        if (length < 0) throw UnknownFileSize()
        PickedFile(displayName, length, descriptor.createInputStream())
    } catch (error: Exception) {
        runCatching { descriptor.close() }
        throw error
    }
}
