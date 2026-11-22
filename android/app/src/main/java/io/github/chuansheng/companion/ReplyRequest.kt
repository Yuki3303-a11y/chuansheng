package io.github.chuansheng.companion

import org.json.JSONObject

data class ReplyRequest(val id: String, val key: String, val text: String, val time: Long) {
    companion object {
        fun parse(message: JSONObject): ReplyRequest? {
            if (message.opt("type") != "reply") return null
            val id=message.opt("id") as? String ?: return null
            val key=message.opt("key") as? String ?: return null
            val text=message.opt("text") as? String ?: return null
            val rawTime=message.opt("time")
            val time=when(rawTime) { is Long -> rawTime; is Int -> rawTime.toLong(); else -> return null }
            if (time !in 0..253402300799999L) return null
            if (id.length !in 1..64 || id.any { Character.isISOControl(it) } || key.length !in 1..1024 || key.contains('\u0000') || text.length !in 1..2000 || text.isBlank() || text.any { Character.isISOControl(it) && it != '\n' && it != '\r' && it != '\t' }) return null
            return ReplyRequest(id,key,text,time)
        }
    }
}

// No eviction: an old ID must never become executable again within the same connection.
class ReplyIds(private val capacity: Int=256) {
    private val seen=HashSet<String>()
    @Synchronized fun accept(id: String): Boolean = seen.size < capacity && seen.add(id)
}
