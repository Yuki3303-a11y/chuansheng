package io.github.chuansheng.companion

import org.json.JSONObject
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.util.Base64
import java.util.UUID
import java.util.concurrent.CompletableFuture
import java.util.concurrent.Executor
import java.util.concurrent.TimeUnit
import java.util.concurrent.TimeoutException

internal data class FileState(
    val offer: FileMeta?, val status: String, val busy: Boolean,
    val name: String?, val bytes: Long, val size: Long?
)

internal data class PickedFile(val name: String, val size: Long, val input: InputStream)
internal class UnknownFileSize : IOException()
internal class DestinationNotNew : IOException()
internal class NewFile(val open: () -> OutputStream?, val delete: () -> Boolean)

internal class UsbFileSession(
    private val worker: Executor,
    private val queue: (() -> Unit) -> Unit,
    private val send: (JSONObject, () -> Boolean) -> Boolean
) {
    private enum class Phase { PREPARING, ACK, SENDING, RESULT, BEGIN, RECEIVING }
    private sealed class Transfer(val id: String, var meta: FileMeta?) {
        var phase = Phase.PREPARING
        var bytes = 0L
    }
    private class Upload(id: String) : Transfer(id, null) {
        val ack = CompletableFuture<Boolean>()
        val result = CompletableFuture<Boolean>()
    }
    private class Download(val offer: FileMeta, val destination: NewFile) : Transfer(offer.id, offer) {
        val ioLock = Any()
        var output: OutputStream? = null // Accessed under ioLock, never on the UI thread.
        var lastFrame = System.nanoTime()
    }

    private val guard = Any()
    private var closed = false
    private var offer: FileMeta? = null
    private var status = "选择手机文件发送，或接收电脑分享的文件。"
    private var active: Transfer? = null

    fun state(): FileState = synchronized(guard) {
        val transfer = active
        FileState(offer, status, transfer != null, transfer?.meta?.name, transfer?.bytes ?: 0L, transfer?.meta?.size)
    }

    fun refresh() {
        synchronized(guard) {
            if (closed || active != null) return
            status = "正在查询电脑分享的文件…"
        }
        queue { send(JSONObject().put("type", "file_query"), ::isOpen) }
    }

    fun upload(open: () -> PickedFile): Boolean = synchronized(guard) {
        if (closed || active != null) return false
        val transfer = Upload(UUID.randomUUID().toString().replace("-", ""))
        active = transfer
        status = "正在打开手机文件…"
        worker.execute { upload(transfer, open) }
        true
    }

    fun download(selected: FileMeta, destination: NewFile): Boolean = synchronized(guard) {
        if (closed || active != null || offer != selected) return false
        val transfer = Download(selected, destination)
        active = transfer
        status = "正在打开手机保存位置…"
        worker.execute { requestDownload(transfer) }
        true
    }

    fun cancel() {
        synchronized(guard) { active }?.let { abort(it, "已取消传输") }
    }

    fun close() = synchronized(guard) {
        closed = true
        offer = null
        active?.let { finish(it, "USB 文件连接已断开") }
    }

    fun expireDownload() {
        val expired = synchronized(guard) {
            (active as? Download)?.takeIf {
                it.phase != Phase.PREPARING && System.nanoTime() - it.lastFrame >= TimeUnit.SECONDS.toNanos(30)
            }
        }
        if (expired != null) abort(expired, "等待电脑发送文件超时，请重新刷新后接收")
    }

    fun receive(type: String, frame: JSONObject) {
        if (type == "file_offer") {
            val received = FileMeta.parse(frame)
            synchronized(guard) {
                if (closed) return
                offer = received
                if (status == "正在查询电脑分享的文件…") status = if (received == null) "电脑当前没有分享文件" else "可以接收电脑分享的文件"
            }
            return
        }
        val transfer = synchronized(guard) { active?.takeIf { it.id == frame.opt("id") } } ?: return
        when (type) {
            "file_cancel" -> finish(transfer, "电脑已取消传输")
            "file_ack" -> if (transfer is Upload && inPhase(transfer, Phase.ACK)) {
                transfer.ack.complete(frame.opt("ok") == true)
            }
            "file_result" -> when (transfer) {
                is Upload -> when (frame.opt("ok")) {
                    true -> if (inPhase(transfer, Phase.RESULT)) transfer.result.complete(true)
                    false -> if (!inPhase(transfer, Phase.PREPARING)) finish(transfer, "电脑未接受文件，请检查接收设置和保存空间")
                }
                is Download -> if (frame.opt("ok") == false && !inPhase(transfer, Phase.PREPARING)) {
                    finish(transfer, "电脑无法发送文件，请检查电脑上的分享并刷新")
                }
            }
            "file_begin" -> if (transfer is Download && inPhase(transfer, Phase.BEGIN)) beginDownload(transfer, frame)
            "file_chunk" -> if (transfer is Download && inPhase(transfer, Phase.RECEIVING)) receiveChunk(transfer, frame)
            "file_end" -> if (transfer is Download && inPhase(transfer, Phase.RECEIVING)) endDownload(transfer)
        }
    }

    private fun isOpen() = synchronized(guard) { !closed }
    private fun isActive(transfer: Transfer) = synchronized(guard) { active === transfer }
    private fun inPhase(transfer: Transfer, phase: Phase) = synchronized(guard) {
        active === transfer && transfer.phase == phase
    }

    private fun advance(transfer: Transfer, phase: Phase, message: String): Boolean = synchronized(guard) {
        if (active !== transfer) return false
        transfer.phase = phase
        status = message
        true
    }

    private fun sendFor(transfer: Transfer, frame: JSONObject) = send(frame) { isActive(transfer) }

    private fun upload(transfer: Upload, open: () -> PickedFile) {
        try {
            if (!isActive(transfer)) return
            val file = open()
            file.input.use { input ->
                if (!validFileName(file.name)) {
                    finish(transfer, "文件名无效，请重命名后重试")
                    return
                }
                if (file.size < 0) throw UnknownFileSize()
                val meta = FileMeta(transfer.id, file.name, file.size)
                synchronized(guard) { transfer.meta = meta }
                if (!advance(transfer, Phase.ACK, "等待电脑接收…") || !sendFor(transfer, meta.frame("file_begin"))) return
                if (!transfer.ack.get(12, TimeUnit.SECONDS)) {
                    finish(transfer, "电脑未接受文件，请检查文件名、接收设置和保存空间")
                    return
                }
                if (!advance(transfer, Phase.SENDING, "正在发送到电脑…")) return
                val buffer = ByteArray(FILE_CHUNK_BYTES)
                var sent = 0L
                while (isActive(transfer)) {
                    val count = input.read(buffer)
                    if (count < 0) break
                    if (!meta.acceptsChunk(sent, count)) throw IOException("File size changed")
                    val data = Base64.getEncoder().encodeToString(if (count == buffer.size) buffer else buffer.copyOf(count))
                    if (!sendFor(transfer, fileMessage("file_chunk", transfer.id).put("data", data))) return
                    sent += count
                    synchronized(guard) { transfer.bytes = sent }
                }
                if (!isActive(transfer)) return
                if (sent != meta.size) throw IOException("File size changed")
            }
            if (!advance(transfer, Phase.RESULT, "等待电脑确认保存…") ||
                !sendFor(transfer, fileMessage("file_end", transfer.id))) return
            val saved = transfer.result.get(15, TimeUnit.SECONDS)
            finish(transfer, if (saved) "文件已发送到电脑" else "电脑未能保存文件")
        } catch (_: UnknownFileSize) {
            finish(transfer, "无法读取文件大小，请先将文件保存到手机本地再重试")
        } catch (_: TimeoutException) {
            abort(transfer, "等待电脑确认超时，请检查电脑上的接收状态")
        } catch (_: Exception) {
            abort(transfer, "无法读取完整文件，请检查手机文件后重试")
        }
    }

    private fun requestDownload(transfer: Download) {
        try {
            if (!isActive(transfer)) return
            synchronized(transfer.ioLock) {
                transfer.output = transfer.destination.open() ?: throw IOException("Cannot open document")
            }
            synchronized(guard) { transfer.lastFrame = System.nanoTime() }
            if (advance(transfer, Phase.BEGIN, "等待电脑发送文件…")) {
                sendFor(transfer, fileMessage("file_get", transfer.id))
            }
        } catch (_: DestinationNotNew) {
            abort(transfer, "请新建文件并选择手机本地目录，避免覆盖已有文件")
        } catch (_: Exception) {
            abort(transfer, "无法写入选定的位置，请重新选择保存位置")
        }
    }

    private fun beginDownload(transfer: Download, frame: JSONObject) {
        if (FileMeta.parse(frame) != transfer.offer) {
            abort(transfer, "电脑分享的文件已变化，请重新刷新后接收")
            return
        }
        synchronized(guard) { transfer.lastFrame = System.nanoTime() }
        advance(transfer, Phase.RECEIVING, "正在接收电脑文件…")
    }

    private fun receiveChunk(transfer: Download, frame: JSONObject) {
        val bytes = decodeFileChunk(frame.opt("data"))
        if (bytes == null || !transfer.offer.acceptsChunk(synchronized(guard) { transfer.bytes }, bytes.size)) {
            abort(transfer, "文件数据或长度无效，已停止接收")
            return
        }
        try {
            synchronized(transfer.ioLock) {
                if (!isActive(transfer)) return
                val output = transfer.output ?: throw IOException("File is closed")
                synchronized(guard) { transfer.lastFrame = System.nanoTime() }
                output.write(bytes)
            }
            synchronized(guard) {
                transfer.bytes += bytes.size
                transfer.lastFrame = System.nanoTime()
            }
        } catch (_: Exception) {
            abort(transfer, "无法写入选定的位置，请检查手机存储空间")
        }
    }

    private fun endDownload(transfer: Download) {
        val exact = synchronized(guard) { transfer.bytes == transfer.offer.size }
        val saved = try {
            synchronized(transfer.ioLock) {
                if (!isActive(transfer)) return
                transfer.output?.close()
                transfer.output = null
            }
            exact
        } catch (_: Exception) {
            false
        }
        val message = when {
            saved -> "文件已保存到手机"
            exact -> "无法保存文件，请检查手机存储空间"
            else -> "收到的文件长度不符"
        }
        if (!advance(transfer, Phase.RESULT, message)) return
        sendFor(transfer, fileMessage("file_result", transfer.id).put("ok", saved).put("message", message))
        finish(transfer, message, saved)
    }

    private fun abort(transfer: Transfer, message: String) {
        if (finish(transfer, message)) queue { send(fileMessage("file_cancel", transfer.id), ::isOpen) }
    }

    private fun finish(transfer: Transfer, message: String, keepFile: Boolean = false): Boolean = synchronized(guard) {
        if (active !== transfer) return false
        active = null
        status = message
        when (transfer) {
            is Upload -> { transfer.ack.complete(false); transfer.result.complete(false) }
            is Download -> {
                if (offer == transfer.offer) offer = null
                if (!keepFile) worker.execute { discard(transfer, message) }
            }
        }
        true
    }

    private fun discard(transfer: Download, message: String) {
        val removed = synchronized(transfer.ioLock) {
            runCatching { transfer.output?.close() }
            transfer.output = null
            runCatching { transfer.destination.delete() }.getOrDefault(false)
        }
        if (!removed) synchronized(guard) {
            if (status == message) status = "$message。未完成的文件可能仍在选定位置。"
        }
    }
}
