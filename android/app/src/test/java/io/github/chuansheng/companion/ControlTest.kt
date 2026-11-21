package io.github.chuansheng.companion

import org.junit.Assert.*
import org.junit.Test

class ControlTest {
    @Test fun rejectCommandsAndUnboundedInput() {
        assertNull(Control.frame("shell", "id"))
        assertNull(Control.frame("key", "id", name="cmd"))
        assertNull(Control.frame("text", "id", text="x".repeat(2001)))
        assertNull(Control.frame("text", "id", text="hello\n"))
        assertNull(Control.frame("text", "id", text="hello\t"))
        assertNull(Control.frame("move", "id", dx=201))
        assertNull(Control.frame("scroll", "id", delta=-11))
        assertNull(Control.frame("macro", "id", keys=List(9) { "copy" }))
        assertNull(Control.frame("macro", "id", keys=listOf("copy","launch")))
    }
    @Test fun validUnicodeAndFiniteMacro() {
        assertEquals("中文", Control.frame("text", "id", text="中文")!!.getString("text"))
        assertEquals(2, Control.frame("macro", "id", keys=listOf("selectAll","copy"))!!.getJSONArray("keys").length())
        assertEquals(-200, Control.frame("move", "id", dx=-200)!!.getInt("dx"))
    }
}
