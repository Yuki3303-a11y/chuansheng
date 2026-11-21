package io.github.chuansheng.companion

import android.app.*
import android.content.*
import android.os.*
import android.service.notification.StatusBarNotification
import org.json.JSONObject
import java.io.IOException
import java.net.*
import java.util.concurrent.*

class UsbService : Service() {
    companion object { @Volatile var current: UsbService? = null; private set; @Volatile var status="已停止"; private set }
    @Volatile private var running=false
    @Volatile private var socket: Socket?=null
    @Volatile private var authenticated=false
    @Volatile private var notifications=false
    @Volatile private var control=false
    @Volatile private var lock=false
    @Volatile var controlResult=""; private set
    private val permissionGeneration=java.util.concurrent.atomic.AtomicLong()
    private val pending=ConcurrentHashMap<String,Long>()
    val canControl get() = running && authenticated && control
    val canLock get() = canControl && lock
    fun controlGeneration(): Long = permissionGeneration.get()
    private var reader: Thread?=null
    private val writer=ThreadPoolExecutor(1,1,0L,TimeUnit.MILLISECONDS,ArrayBlockingQueue<Runnable>(256))
    private val timer=Executors.newSingleThreadScheduledExecutor()
    private val writeLock=Any()
    private val writerSession=ThreadLocal<Socket>()
    override fun onBind(intent: Intent?) = null
    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (running) return START_STICKY
        if (!Settings.prefs(this).getBoolean("enabled",false) || Settings.prefs(this).getString("token",null) == null) { stopSelf(); return START_NOT_STICKY }
        val manager=getSystemService(NotificationManager::class.java)
        manager.createNotificationChannel(NotificationChannel("usb","USB 协作连接",NotificationManager.IMPORTANCE_LOW))
        val open=PendingIntent.getActivity(this,0,Intent(this,MainActivity::class.java),PendingIntent.FLAG_IMMUTABLE)
        startForeground(1,Notification.Builder(this,"usb").setSmallIcon(android.R.drawable.stat_notify_sync).setContentTitle("传声 USB 协作运行中").setContentText("连接断开时自动等待 USB；打开应用可停止").setContentIntent(open).setOngoing(true).build())
        running=true; current=this
        reader=Thread({ connectLoop() },"usb-transport").also { it.start() }
        timer.scheduleAtFixedRate({ if (authenticated) enqueue { send(JSONObject().put("type","ping")) } },15,15,TimeUnit.SECONDS)
        return START_STICKY
    }
    private fun enqueue(action: () -> Unit) {
        if (!running) return
        val session=socket
        try { writer.execute { if (running && authenticated && socket === session) try { writerSession.set(session); action() } catch (_: Exception) { if (socket === session) disconnect() } finally { writerSession.remove() } } }
        catch (_: RejectedExecutionException) { disconnect() } // Bounded queue: reconnect and resnapshot instead of retaining notification history.
    }
    private fun send(message: JSONObject) {
        synchronized(writeLock) { val active=socket ?: throw IOException("Disconnected"); if (writerSession.get() != null && writerSession.get() !== active) throw IOException("Stale session"); active.getOutputStream().apply { write(Wire.encode(message.toString())); flush() } }
    }
    private fun disconnect() { authenticated=false; notifications=false; control=false; lock=false; permissionGeneration.incrementAndGet(); pending.clear(); controlResult=""; try { socket?.close() } catch (_: Exception) {}; writer.queue.clear() }
    private fun permissions(message: JSONObject) {
        permissionGeneration.incrementAndGet()
        control=message.optBoolean("control",false); lock=message.optBoolean("lock",false)
        notifications=message.optBoolean("notifications",false)
        pending.clear(); controlResult=""
    }
    fun sendControl(message: JSONObject, expectedGeneration: Long=controlGeneration()): Boolean {
        if (!canControl || expectedGeneration != controlGeneration() || (message.optString("action")=="lock" && !canLock)) return false
        val created=SystemClock.elapsedRealtime()
        enqueue {
            if (canControl && expectedGeneration==controlGeneration() && SystemClock.elapsedRealtime()-created<=500 && (message.optString("action")!="lock" || canLock)) {
                if (message.optString("action")!="move") {
                    pending.entries.removeIf { SystemClock.elapsedRealtime()-it.value>10000 }
                    if (pending.size>=64) return@enqueue
                    pending[message.getString("id")]=SystemClock.elapsedRealtime()
                    controlResult="已发送，等待电脑确认"
                }
                send(message)
            }
        }
        return true
    }
    private fun connectLoop() {
        var failures=0
        while (running) {
            try {
                status="等待 USB 电脑连接"
                val connection=Socket(); socket=connection
                if (!running) { connection.close(); break }
                connection.connect(InetSocketAddress("127.0.0.1",39871),5000); connection.soTimeout=5000; connection.tcpNoDelay=true
                val token=Settings.prefs(this).getString("token",null) ?: break
                val challenge=Wire.read(connection.getInputStream())
                val server=challenge.optString("nonce")
                if (challenge.optString("type") != "challenge" || challenge.optInt("version") != 1 || !Wire.hexValid(server)) throw IOException("Handshake rejected")
                val client=Wire.nonce()
                send(JSONObject().put("type","auth").put("version",1).put("nonce",client).put("proof",Wire.proof(token,"phone",server,client)))
                val ready=Wire.read(connection.getInputStream())
                if (ready.optString("type") != "ready" || !Wire.verify(Wire.proof(token,"pc",server,client),ready.optString("proof"))) throw IOException("Authentication failed")
                permissions(ready); authenticated=true; connection.soTimeout=45000
                status="USB 已连接 · ${if (notifications) "通知同步开启" else "电脑未开启通知同步"}"; failures=0
                resync()
                while (running && !connection.isClosed) {
                    val msg=Wire.read(connection.getInputStream())
                    when (msg.optString("type")) {
                        "pong" -> Unit
                        "permissions" -> { permissions(msg); status="USB 已连接 · ${if (notifications) "通知同步开启" else "电脑未开启通知同步"}"; resync() }
                        "result" -> { if (pending.remove(msg.optString("id")) != null) controlResult=if(msg.optBoolean("ok",false)) "电脑已执行" else "电脑拒绝执行（权限、锁屏或输入限制）" }
                        else -> throw IOException("Unexpected message")
                    }
                }
            } catch (_: Exception) { if (running) status="连接断开，等待 USB 重连" }
            finally { disconnect(); socket=null }
            if (running) try { Thread.sleep(longArrayOf(1000,2000,4000,8000,15000)[failures.coerceAtMost(4)]); failures++ } catch (_: InterruptedException) { break }
        }
    }
    fun listenerLost() { enqueue { send(JSONObject().put("type","listener").put("enabled",false)) } }
    fun resync() { enqueue {
        val listener=NotificationBridge.current
        var available=listener != null
        val active=if (notifications && listener != null) try { listener.activeNotifications.orEmpty() } catch (_: SecurityException) { available=false; emptyArray() } else emptyArray()
        send(JSONObject().put("type","listener").put("enabled",available))
        send(JSONObject().put("type","snapshot_begin"))
        if (notifications && listener != null) {
            active.sortedByDescending { it.postTime }.asSequence().mapNotNull { listener.frame(it) }.take(500).forEach { if (notifications && NotificationBridge.current === listener) send(it) }
        }
        send(JSONObject().put("type","snapshot_end"))
    } }
    fun posted(sbn: StatusBarNotification) { if (sbn.key.length > 1024 || sbn.key.contains('\u0000')) return; enqueue {
        if (notifications) { val frame=NotificationBridge.current?.frame(sbn); if (frame != null) send(frame) else send(JSONObject().put("type","removed").put("key",sbn.key)) }
    } }
    fun removed(key: String) { if (key.length <= 1024 && !key.contains('\u0000')) enqueue { if (notifications) send(JSONObject().put("type","removed").put("key",key)) } }
    override fun onDestroy() {
        running=false; if (current === this) current=null
        disconnect(); reader?.interrupt(); timer.shutdownNow(); writer.shutdownNow(); status="已停止"
        stopForeground(STOP_FOREGROUND_REMOVE); super.onDestroy()
    }
}
