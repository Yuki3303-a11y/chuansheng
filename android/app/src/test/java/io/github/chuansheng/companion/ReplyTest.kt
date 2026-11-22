package io.github.chuansheng.companion

import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class ReplyTest {
    private fun request(id: Any="abc", key: String="live", text: String="你好") = JSONObject().put("type","reply").put("id",id).put("key",key).put("text",text).put("time",123456789L)
    @Test fun validatesTypesAndLimitsWithoutCoercion() {
        assertNotNull(ReplyRequest.parse(request()))
        assertNull(ReplyRequest.parse(request(id=123)))
        assertNull(ReplyRequest.parse(request(id="a".repeat(65))))
        assertNull(ReplyRequest.parse(request(key="x".repeat(1025))))
        assertNull(ReplyRequest.parse(request(text="x".repeat(2001))))
        assertNull(ReplyRequest.parse(request(text="")))
        assertNull(ReplyRequest.parse(request(text="secret\u0000")))
        assertNotNull(ReplyRequest.parse(request(text="多行\n回复")))
        assertNull(ReplyRequest.parse(request().apply { remove("time") }))
        assertNull(ReplyRequest.parse(request().put("time","123456789")))
        assertNull(ReplyRequest.parse(request().put("time",1.5)))
        assertNull(ReplyRequest.parse(request().put("time",-1)))
        assertNull(ReplyRequest.parse(request().put("time",253402300800000L)))
    }
    @Test fun duplicateIdsAreNotEvictedToMakeRoom() {
        val ids=ReplyIds(2)
        assertTrue(ids.accept("a")); assertFalse(ids.accept("a"))
        assertTrue(ids.accept("b")); assertFalse(ids.accept("c"))
        assertFalse(ids.accept("a"))
    }
    @Test fun privacyCannotAdvertiseReplyForHiddenOrOtpContent() {
        assertTrue(Privacy().redacts("chat","Hello","world"))
        assertTrue(Privacy(hideAll=false).redacts("chat","message","OTP 123456"))
        assertTrue(Privacy(hideAll=false,hidden=setOf("chat")).redacts("chat","hello","world"))
        assertFalse(Privacy(hideAll=false).redacts("chat","hello","world"))
    }
}
