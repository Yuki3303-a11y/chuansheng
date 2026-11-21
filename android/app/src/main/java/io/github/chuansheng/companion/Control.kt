package io.github.chuansheng.companion

import org.json.JSONArray
import org.json.JSONObject

object Control {
    val keys = listOf("copy","paste","cut","undo","selectAll","switchWindow","enter","backspace","escape")
    val media = listOf("playPause","previous","next","volumeUp","volumeDown","mute")
    fun frame(action: String, id: String, dx: Int=0, dy: Int=0, delta: Int=0, name: String="", text: String="", button: String="", keys: List<String> = emptyList()): JSONObject? {
        val result=JSONObject().put("type","control").put("id",id).put("action",action)
        when(action) {
            "move" -> { if(dx !in -200..200 || dy !in -200..200) return null; result.put("dx",dx).put("dy",dy) }
            "scroll" -> { if(delta !in -10..10) return null; result.put("delta",delta) }
            "click" -> { if(button !in listOf("left","right")) return null; result.put("button",button) }
            "text" -> { if(text.isEmpty() || text.length>2000 || text.any { Character.isISOControl(it) }) return null; result.put("text",text) }
            "key" -> { if(name !in this.keys) return null; result.put("name",name) }
            "media" -> { if(name !in media) return null; result.put("name",name) }
            "macro" -> { if(keys.isEmpty() || keys.size>8 || keys.any { it !in this.keys }) return null; result.put("keys",JSONArray(keys)) }
            "lock" -> Unit
            else -> return null
        }
        return result
    }
}
