package io.github.chuansheng.companion

import org.junit.Assert.*
import org.junit.Test
import java.io.*

class SafetyTest {
    @Test fun frameRejectsOversizeBeforeReadingBody() {
        assertThrows(IOException::class.java) { Wire.read(ByteArrayInputStream(byteArrayOf(0,1,0,1))) }
    }
    @Test fun frameRejectsMalformedUtf8AndDeepJson() {
        assertThrows(IOException::class.java) { Wire.read(ByteArrayInputStream(byteArrayOf(0,0,0,2,0xc3.toByte(),0x28))) }
        assertThrows(IOException::class.java) { Wire.encode("{\"a\":" + "[".repeat(17) + "0" + "]".repeat(17) + "}") }
    }
    @Test fun frameRoundTrip() {
        assertEquals("ping", Wire.read(ByteArrayInputStream(Wire.encode("{\"type\":\"ping\"}"))).getString("type"))
    }
    @Test fun authenticationHasKnownVectorAndRoleSeparation() {
        assertEquals("8423ca5d4d1ee918d073e0fbbca0be8b0366ebe4b8d79fc2c948100cf6866d31", Wire.proof("00".repeat(32), "phone", "11".repeat(32), "22".repeat(32)))
        assertNotEquals(Wire.proof("00".repeat(32), "phone", "11".repeat(32), "22".repeat(32)), Wire.proof("00".repeat(32), "pc", "11".repeat(32), "22".repeat(32)))
    }
    @Test fun privacyDefaultsHideAndBlacklistWins() {
        assertEquals("内容已隐藏", Privacy().content("app", "Title", "body").first)
        assertFalse(Privacy(blacklist=setOf("app"), whitelist=setOf("app")).allows("app"))
        assertFalse(Privacy(whitelist=setOf("other")).allows("app"))
        assertEquals("内容已隐藏", Privacy(hideAll=false).content("app", "OTP", "code 123456").first)
        assertEquals("hello", Privacy(hideAll=false).content("app", "hello", "world").first)
        assertEquals("内容已隐藏", Privacy(hideAll=false, hidden=setOf("app")).content("app", "hello", "world").first)
    }
    @Test fun whitelistModePreservesUpgradeAndAllowsAnExplicitEmptySelection() {
        assertTrue(Privacy().allows("other"))
        assertFalse(Privacy(whitelist=setOf("chat")).allows("other"))
        assertTrue(Privacy(whitelist=setOf("chat"), onlySelected=false).allows("other"))
        assertFalse(Privacy(onlySelected=true).allows("other"))
        assertTrue(Privacy(whitelist=setOf("chat"), onlySelected=true).allows("chat"))
        assertFalse(Privacy(whitelist=setOf("chat"), blacklist=setOf("chat"), onlySelected=true).allows("chat"))
    }
}
