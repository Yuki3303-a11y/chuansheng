package io.github.chuansheng.companion

import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.util.Base64
import java.util.concurrent.Executor
import java.util.concurrent.Executors
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit

class UsbFileSessionTest {
    private val offer = FileMeta("f".repeat(32), "手机测试.bin", 2)

    private fun receive(session: UsbFileSession, frame: JSONObject) = session.receive(frame.getString("type"), frame)

    private fun chunk(file: FileMeta, vararg bytes: Byte) = fileMessage("file_chunk", file.id)
        .put("data", Base64.getEncoder().encodeToString(bytes))

    @Test fun writesOnlyAfterSelectingDestinationForMatchingOffer() {
        val sent = mutableListOf<JSONObject>()
        val session = UsbFileSession(Executor(Runnable::run), { it() }) { frame, allowed ->
            allowed().also { if (it) sent.add(frame) }
        }
        val output = ByteArrayOutputStream()
        var removed = false
        var opened = false
        val target = NewFile({ opened = true; output }, { removed = true; true })
        receive(session, offer.frame("file_offer"))
        receive(session, offer.frame("file_begin"))
        receive(session, chunk(offer, 1, 2))
        assertFalse(opened)
        assertTrue(sent.isEmpty())
        assertFalse(session.download(offer.copy(id = "a".repeat(32)), target))
        assertFalse(opened)

        assertTrue(session.download(offer, target))
        assertEquals("file_get", sent.single().getString("type"))
        assertFalse(session.download(offer, target))
        receive(session, offer.frame("file_begin"))
        receive(session, chunk(offer.copy(id = "a".repeat(32)), 9, 9))
        receive(session, chunk(offer, 1, 2))
        receive(session, fileMessage("file_end", offer.id))
        assertArrayEquals(byteArrayOf(1, 2), output.toByteArray())
        assertFalse(removed)
        assertTrue(sent.last().getBoolean("ok"))
        assertFalse(session.state().busy)
    }

    @Test fun removesNewDestinationOnShortFileAndOnHostRejection() {
        val sent = mutableListOf<JSONObject>()
        val session = UsbFileSession(Executor(Runnable::run), { it() }) { frame, allowed ->
            allowed().also { if (it) sent.add(frame) }
        }
        var deletions = 0
        val target = NewFile({ ByteArrayOutputStream() }, { deletions++; true })
        receive(session, offer.frame("file_offer"))
        assertTrue(session.download(offer, target))
        receive(session, offer.frame("file_begin"))
        receive(session, chunk(offer, 1))
        receive(session, fileMessage("file_end", offer.id))
        assertEquals(1, deletions)
        assertEquals("file_result", sent.last().getString("type"))
        assertFalse(sent.last().getBoolean("ok"))

        receive(session, offer.frame("file_offer"))
        assertTrue(session.download(offer, target))
        receive(session, fileMessage("file_result", offer.id).put("ok", false).put("message", "arbitrary host text"))
        assertEquals(2, deletions)
        assertFalse(session.state().busy)
        assertFalse(session.state().status.contains("arbitrary host text"))
    }

    @Test fun closedSessionDiscardsPartialAndRejectsStalePicker() {
        val session = UsbFileSession(Executor(Runnable::run), { it() }) { _, allowed -> allowed() }
        var deleted = false
        val target = NewFile({ ByteArrayOutputStream() }, { deleted = true; true })
        receive(session, offer.frame("file_offer"))
        assertTrue(session.download(offer, target))
        receive(session, offer.frame("file_begin"))
        receive(session, chunk(offer, 1))
        session.close()
        assertTrue(deleted)
        assertFalse(session.state().busy)
        receive(session, offer.frame("file_offer"))
        assertFalse(session.download(offer, target))
        assertFalse(session.upload { error("Closed session must not open files") })
    }

    @Test fun uploadsInChunksOnlyAfterAckAndWaitsForSaveResult() {
        val worker = Executors.newSingleThreadExecutor()
        try {
            val frames = LinkedBlockingQueue<JSONObject>()
            val session = UsbFileSession(worker, { it() }) { frame, allowed ->
                allowed().also { if (it) frames.add(frame) }
            }
            val file = ByteArray(FILE_CHUNK_BYTES + 1) { 0xff.toByte() }
            assertTrue(session.upload { PickedFile("test.bin", file.size.toLong(), ByteArrayInputStream(file)) })
            val begin = frames.poll(2, TimeUnit.SECONDS) ?: error("Missing file_begin")
            assertEquals("file_begin", begin.getString("type"))
            val id = begin.getString("id")
            assertNull(frames.poll(100, TimeUnit.MILLISECONDS))
            receive(session, fileMessage("file_ack", id).put("ok", true))
            val first = frames.poll(2, TimeUnit.SECONDS) ?: error("Missing first chunk")
            val second = frames.poll(2, TimeUnit.SECONDS) ?: error("Missing second chunk")
            val end = frames.poll(2, TimeUnit.SECONDS) ?: error("Missing file_end")
            assertArrayEquals(file, decodeFileChunk(first.getString("data"))!! + decodeFileChunk(second.getString("data"))!!)
            assertEquals("file_end", end.getString("type"))
            assertTrue(session.state().busy)
            receive(session, fileMessage("file_result", id).put("ok", true))
            worker.submit {}.get(2, TimeUnit.SECONDS)
            assertEquals("文件已发送到电脑", session.state().status)
            assertFalse(session.state().busy)
        } finally {
            worker.shutdownNow()
        }
    }
}
