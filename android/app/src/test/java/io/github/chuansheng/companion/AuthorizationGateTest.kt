package io.github.chuansheng.companion
import org.junit.Assert.*
import org.junit.Test
import java.util.concurrent.*

class AuthorizationGateTest {
    @Test fun stopDisablesEvenARequestCapturedAfterTheGenerationChange() {
        val gate=AuthorizationGate()
        var enabled=true
        gate.change { enabled=false }
        val newlyCaptured=gate.generation()
        assertNull(gate.commit(newlyCaptured,{enabled}) { fail("Stopped request submitted"); true })
    }
    @Test fun revokeWaitsForSubmissionAndRejectsOldGenerationAfterReturning() {
        val gate=AuthorizationGate(); val generation=gate.generation()
        val entered=CountDownLatch(1); val release=CountDownLatch(1); val revoking=CountDownLatch(1); val revoked=CountDownLatch(1)
        val pool=Executors.newFixedThreadPool(2)
        try {
            val submission=pool.submit<Boolean?> { gate.commit(generation,{true}) { entered.countDown(); assertTrue(release.await(2,TimeUnit.SECONDS)); true } }
            assertTrue(entered.await(2,TimeUnit.SECONDS))
            val revoke=pool.submit { revoking.countDown(); gate.change {}; revoked.countDown() }
            assertTrue(revoking.await(2,TimeUnit.SECONDS)); assertFalse(revoked.await(100,TimeUnit.MILLISECONDS))
            release.countDown(); assertEquals(true,submission.get(2,TimeUnit.SECONDS)); revoke.get(2,TimeUnit.SECONDS)
            assertNull(gate.commit(generation,{true}) { fail("Revoked generation executed"); true })
            assertNull(gate.commit(gate.generation(),{false}) { fail("Unauthorized executed"); true })
        } finally { release.countDown(); pool.shutdownNow() }
    }
}
