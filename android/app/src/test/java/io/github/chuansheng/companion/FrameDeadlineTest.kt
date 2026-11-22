package io.github.chuansheng.companion
import org.junit.Assert.*
import org.junit.Test
import java.net.*
import java.util.concurrent.*

class FrameDeadlineTest {
    @Test fun slowDripCannotExtendWholeFrameDeadline() {
        ServerSocket(0,1,InetAddress.getByName("127.0.0.1")).use { server ->
            val worker=Executors.newSingleThreadExecutor()
            try {
                val sent=worker.submit { server.accept().use { peer -> try { for (b in Wire.encode("{\"type\":\"pong\"}")) { peer.getOutputStream().write(b.toInt()); peer.getOutputStream().flush(); Thread.sleep(70) } } catch (_: Exception) {} } }
                Socket("127.0.0.1",server.localPort).use { client ->
                    val began=System.nanoTime()
                    assertThrows(SocketTimeoutException::class.java) { Wire.read(client,180) }
                    assertTrue("Slow drip exceeded total deadline", (System.nanoTime()-began)/1000000<700)
                }
                sent.get(2,TimeUnit.SECONDS)
            } finally { worker.shutdownNow() }
        }
    }
}
