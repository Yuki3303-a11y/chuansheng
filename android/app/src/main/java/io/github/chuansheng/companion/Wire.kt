package io.github.chuansheng.companion

import org.json.JSONObject
import java.io.*
import java.nio.ByteBuffer
import java.nio.charset.CodingErrorAction
import java.security.MessageDigest
import java.security.SecureRandom
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

object Wire {
    fun read(input: InputStream): JSONObject {
        val stream = DataInputStream(input)
        val size = stream.readInt()
        if (size !in 1..65536) throw IOException("Invalid frame length")
        val bytes = ByteArray(size)
        stream.readFully(bytes)
        val raw = try { Charsets.UTF_8.newDecoder().onMalformedInput(CodingErrorAction.REPORT).onUnmappableCharacter(CodingErrorAction.REPORT).decode(ByteBuffer.wrap(bytes)).toString() } catch (_: Exception) { throw IOException("Invalid UTF-8") }
        return validate(raw)
    }
    private fun validate(raw: String): JSONObject {
        var depth = 0; var quoted = false; var escape = false
        for (c in raw) {
            if (quoted) { if (escape) escape = false else if (c == '\\') escape = true else if (c == '"') quoted = false }
            else when (c) { '"' -> quoted = true; '{', '[' -> { depth++; if (depth > 16) throw IOException("JSON too deep") }; '}', ']' -> depth-- }
        }
        if (depth != 0 || quoted || !raw.trim().startsWith('{') || !raw.trim().endsWith('}')) throw IOException("Invalid JSON")
        return try { JSONObject(raw) } catch (_: Exception) { throw IOException("Invalid JSON") }
    }
    fun encode(raw: String): ByteArray {
        validate(raw)
        val bytes = raw.toByteArray(Charsets.UTF_8)
        if (bytes.size !in 1..65536) throw IOException("Invalid frame length")
        return ByteArrayOutputStream().also { DataOutputStream(it).apply { writeInt(bytes.size); write(bytes) } }.toByteArray()
    }
    fun nonce(): String = ByteArray(32).also { SecureRandom().nextBytes(it) }.joinToString("") { "%02x".format(it) }
    fun hexValid(value: String) = Regex("[0-9a-f]{64}").matches(value)
    fun proof(token: String, role: String, server: String, client: String): String {
        require(hexValid(token) && hexValid(server) && hexValid(client))
        val key = token.chunked(2).map { it.toInt(16).toByte() }.toByteArray()
        return Mac.getInstance("HmacSHA256").apply { init(SecretKeySpec(key, "HmacSHA256")) }.doFinal("$role:$server:$client".toByteArray(Charsets.UTF_8)).joinToString("") { "%02x".format(it) }
    }
    fun verify(expected: String, actual: String) = hexValid(actual) && MessageDigest.isEqual(expected.toByteArray(Charsets.US_ASCII), actual.toByteArray(Charsets.US_ASCII))
}

data class Privacy(val hideAll: Boolean = true, val blacklist: Set<String> = emptySet(), val whitelist: Set<String> = emptySet(), val hidden: Set<String> = emptySet(), val words: Set<String> = emptySet()) {
    fun allows(pkg: String) = pkg !in blacklist && (whitelist.isEmpty() || pkg in whitelist)
    fun content(pkg: String, title: String, text: String): Pair<String,String> {
        val combined = "$title\n$text"
        val sensitive = Regex("(?i)(验证码|校验码|动态码|密码|一次性|verification|passcode|password|\\botp\\b|\\b\\d{4,8}\\b)").containsMatchIn(combined) || words.any { it.isNotBlank() && combined.contains(it, ignoreCase=true) }
        return if (hideAll || pkg in hidden || sensitive) "内容已隐藏" to "" else title.take(512) to text.take(4000)
    }
}
