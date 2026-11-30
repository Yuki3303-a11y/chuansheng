package io.github.chuansheng.companion

import org.junit.Assert.*
import org.junit.Test

class NotificationPrivacyTest {
    @Test fun redactsHiddenOrOtpContent() {
        assertTrue(Privacy().redacts("chat","Hello","world"))
        assertTrue(Privacy(hideAll=false).redacts("chat","message","OTP 123456"))
        assertTrue(Privacy(hideAll=false,hidden=setOf("chat")).redacts("chat","hello","world"))
        assertFalse(Privacy(hideAll=false).redacts("chat","hello","world"))
    }
}
