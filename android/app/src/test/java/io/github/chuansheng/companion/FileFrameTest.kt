package io.github.chuansheng.companion

import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import java.util.Base64

class FileFrameTest {
    private val id = "0123456789abcdef".repeat(2)
    private fun meta(name: String = "测试 😃.txt", size: Any = 0L, fileId: String = id) =
        JSONObject().put("id", fileId).put("name", name).put("size", size)

    @Test fun acceptsOnlyLeafNamesAndNonnegativeIntegerSizes() {
        assertEquals(FileMeta(id, "测试 😃.txt", 0), FileMeta.parse(meta()))
        assertNotNull(FileMeta.parse(meta(size = Long.MAX_VALUE)))
        listOf("", "../a.txt", "C:\\a.txt", "a\nb.txt", "x".repeat(256)).forEach {
            assertNull(FileMeta.parse(meta(name = it)))
        }
        listOf(-1L, 0.0, "0", true).forEach { assertNull(FileMeta.parse(meta(size = it))) }
        assertNull(FileMeta.parse(meta(fileId = id.uppercase())))
        assertNull(FileMeta.parse(meta(fileId = "")))
    }

    @Test fun decodesOnlyBoundedNonemptyChunks() {
        val bytes = ByteArray(32768) { (it and 0xff).toByte() }
        val encoded = Base64.getEncoder().encodeToString(bytes)
        assertArrayEquals(bytes, decodeFileChunk(encoded))
        assertNull(decodeFileChunk(encoded.dropLast(3)))
        assertNull(decodeFileChunk("YQ==\n"))
        assertNull(decodeFileChunk(""))
        assertNull(decodeFileChunk(Base64.getEncoder().encodeToString(ByteArray(32769))))
    }

    @Test fun chunkMustFitRemainingLengthWithoutOverflow() {
        val file = FileMeta(id, "x", Long.MAX_VALUE)
        assertTrue(file.acceptsChunk(Long.MAX_VALUE - 1, 1))
        assertFalse(file.acceptsChunk(Long.MAX_VALUE - 1, 2))
        assertFalse(file.acceptsChunk(Long.MAX_VALUE, 1))
        assertFalse(file.acceptsChunk(0, 32769))
        assertFalse(file.acceptsChunk(0, 0))
        assertFalse(file.acceptsChunk(-1, 1))
    }
}
