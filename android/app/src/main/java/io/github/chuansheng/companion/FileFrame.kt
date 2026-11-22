package io.github.chuansheng.companion

import org.json.JSONObject
import java.util.Base64

internal const val FILE_CHUNK_BYTES = 32 * 1024
private const val MAX_ENCODED_CHUNK = ((FILE_CHUNK_BYTES + 2) / 3) * 4
private val fileIdPattern = Regex("[0-9a-f]{32}")

internal fun validFileName(name: String) = name.length in 1..255 && name.isNotBlank() &&
    name != "." && name != ".." && name.none { it == '/' || it == '\\' || Character.isISOControl(it) }

internal fun fileMessage(type: String, id: String) = JSONObject().put("type", type).put("id", id)

internal data class FileMeta(val id: String, val name: String, val size: Long) {
    fun frame(type: String) = fileMessage(type, id).put("name", name).put("size", size)

    fun acceptsChunk(offset: Long, length: Int) = offset in 0..size && length in 1..FILE_CHUNK_BYTES &&
        length <= size - offset

    companion object {
        fun parse(frame: JSONObject): FileMeta? {
            val id = frame.opt("id") as? String ?: return null
            val name = frame.opt("name") as? String ?: return null
            val size = when (val number = frame.opt("size")) {
                is Int -> number.toLong()
                is Long -> number
                else -> return null
            }
            return if (fileIdPattern.matches(id) && validFileName(name) && size >= 0) FileMeta(id, name, size) else null
        }
    }
}

internal fun decodeFileChunk(value: Any?): ByteArray? {
    if (value !is String || value.length !in 4..MAX_ENCODED_CHUNK || value.length % 4 != 0) return null
    return try {
        Base64.getDecoder().decode(value).takeIf { it.size in 1..FILE_CHUNK_BYTES }
    } catch (_: IllegalArgumentException) {
        null
    }
}
