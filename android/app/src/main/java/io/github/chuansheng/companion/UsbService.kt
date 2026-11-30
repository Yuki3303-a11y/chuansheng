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
    companion object { val authorizationGate=AuthorizationGate(); @Volatile var current: UsbService? = null; private set; @Volatile var status="已停止"; private set }
    @Volatile private var running=false
    @Volatile private var socket: Socket?=null
    @Volatile private var authenticated=false
    @Volatile private var notifications=false
    @Volatile private var control=false
    @Volatile private var lock=false
    @Volatile private var reply=false
    @Volatile var controlResult=""; private set
    private val pending=ConcurrentHashMap<String,Long>()
    val canControl get() = running && authenticated && control && Settings.prefs(this).getBoolean("enabled",false)
    val canLock get() = canControl && lock
    val canReply get() = running && authenticated && notifications && reply && Settings.prefs(this).getBoolean("enabled",false)
    private val screenReceiver=object: BroadcastReceiver() { override fun onReceive(context: Context?, intent: Intent?) { resync() } }
    private var screenReceiverRegistered=false
    fun controlGeneration(): Long = authorizationGate.generation()
    private var reader: Thread?=null
    private val writer=ThreadPoolExecutor(1,1,0L,TimeUnit.MILLISECONDS,ArrayBlockingQueue<Runnable>(256))
    private val timer=Executors.newSingleThreadScheduledExecutor()
    private val notificationWakeLock by lazy {
        getSystemService(PowerManager::class.java)
            .newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "TransmitUsb:notifications")
            .apply { setReferenceCounted(false) }
    }
    private val fileWorker = Executors.newSingleThreadExecutor()
    private val fileSessionLock = Any()
    @Volatile internal var fileSession: UsbFileSession? = null; private set
    private val writeLock=Any()
    private val writerSession=ThreadLocal<Socket>()
    override fun onBind(intent: Intent?) = null
    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (running) return START_STICKY
        if (!UsbBackground.enabled(this)) { stopSelf(); return START_NOT_STICKY }
        val manager=getSystemService(NotificationManager::class.java)
        manager.createNotificationChannel(NotificationChannel("usb","USB 协作连接",NotificationManager.IMPORTANCE_LOW))
        val open=PendingIntent.getActivity(this,0,Intent(this,MainActivity::class.java),PendingIntent.FLAG_IMMUTABLE)
        startForeground(1,Notification.Builder(this,"usb").setSmallIcon(android.R.drawable.stat_notify_sync).setContentTitle("传声 USB 协作运行中").setContentText("连接断开时自动等待 USB；打开应用可停止").setContentIntent(open).setOngoing(true).build())
        running=true; current=this
        val screenFilter=IntentFilter().apply { addAction(Intent.ACTION_SCREEN_OFF); addAction(Intent.ACTION_SCREEN_ON); addAction(Intent.ACTION_USER_PRESENT) }
        if (Build.VERSION.SDK_INT>=33) registerReceiver(screenReceiver,screenFilter,RECEIVER_NOT_EXPORTED) else registerReceiver(screenReceiver,screenFilter)
        screenReceiverRegistered=true
        reader=Thread({ connectLoop() },"usb-transport").also { it.start() }
        var maintenanceTick = false
        timer.scheduleWithFixedDelay({
            if (authenticated) {
                enqueue { send(JSONObject().put("type","ping")) }
                fileSession?.expireDownload()
                maintenanceTick = !maintenanceTick
                if (maintenanceTick) updateNotificationWakeLock(renew = true)
                if (maintenanceTick && notifications && NotificationBridge.current == null && UsbBackground.enabled(this)) {
                    NotificationBridge.requestRebindIfGranted(this)
                }
            }
        },15,15,TimeUnit.SECONDS)
        return START_STICKY
    }

    @Synchronized private fun updateNotificationWakeLock(renew: Boolean = false) {
        val needed = running && authenticated && notifications && NotificationBridge.current != null &&
            !getSystemService(PowerManager::class.java).isInteractive &&
            UsbBackground.enabled(this) && UsbBackground.batteryExempt(this)
        if (needed) {
            // Renew while connected. Android releases it if the watchdog stops running.
            if (renew || !notificationWakeLock.isHeld) notificationWakeLock.acquire(90000L)
        } else if (notificationWakeLock.isHeld) {
            notificationWakeLock.release()
        }
    }
    private fun enqueue(action: () -> Unit) {
        if (!running) return
        val session=socket
        try { writer.execute { if (running && authenticated && socket === session) try { writerSession.set(session); action() } catch (_: Exception) { if (socket === session) disconnect() } finally { writerSession.remove() } } }
        catch (_: RejectedExecutionException) { disconnect() } // Bounded queue: reconnect and resnapshot instead of retaining notification history.
    }
    private fun send(message: JSONObject) {
        synchronized(writeLock) { val active=socket ?: throw IOException("Disconnected"); if (writerSession.get() != null && writerSession.get() !== active) throw IOException("Stale session"); writeFrame(active, message.toString()) }
    }
    private fun writeFrame(connection: Socket, json: String) {
        connection.getOutputStream().apply { write(Wire.encode(json)); flush() }
    }
    private fun sendFile(connection: Socket, session: UsbFileSession, message: JSONObject, allowed: () -> Boolean): Boolean {
        val json = message.toString()
        // Android's JSON writer escapes '/', which can double the length of a Base64 chunk.
        val payload = if (message.opt("type") == "file_chunk") json.replace("\\/", "/") else json
        return try {
            synchronized(writeLock) {
                if (!running || !authenticated || socket !== connection || fileSession !== session || !allowed()) return false
                writeFrame(connection, payload)
            }
            true
        } catch (_: IOException) {
            runCatching { connection.close() }
            false
        }
    }
    private fun filePermission(connection: Socket, allowed: Boolean) {
        synchronized(fileSessionLock) {
            if (!allowed || !running || !authenticated || socket !== connection || connection.isClosed) {
                fileSession.also { fileSession = null }?.close()
            } else if (fileSession == null) {
                lateinit var session: UsbFileSession
                session = UsbFileSession(fileWorker, ::enqueue) { message, active -> sendFile(connection, session, message, active) }
                fileSession = session
            }
        }
    }
    private fun disconnect() {
        authorizationGate.change { authenticated=false; notifications=false; control=false; lock=false; reply=false; pending.clear(); controlResult="" }
        updateNotificationWakeLock()
        try { socket?.close() } catch (_: Exception) {}
        synchronized(fileSessionLock) { fileSession.also { fileSession = null }?.close() }
        writer.queue.clear()
    }
    private fun permissions(message: JSONObject) { authorizationGate.change {
        control=message.optBoolean("control",false); lock=message.optBoolean("lock",false)
        notifications=message.optBoolean("notifications",false)
        reply=message.optBoolean("reply",false)
        pending.clear(); controlResult=""
    } }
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
    private fun receiveReply(message: JSONObject, connection: Socket, ids: ReplyIds) {
        val id=message.opt("id") as? String ?: throw IOException("Invalid request ID")
        if (id.length !in 1..64 || id.any { Character.isISOControl(it) }) throw IOException("Invalid request ID")
        val request=ReplyRequest.parse(message)
        val unique=ids.accept(id)
        val generation=authorizationGate.generation()
        val created=SystemClock.elapsedRealtime()
        val allowedAtReceipt=canReply
        enqueue {
            fun authorized() = allowedAtReceipt && canReply && socket === connection && !connection.isClosed && authorizationGate.generation()==generation && SystemClock.elapsedRealtime()-created<=2000
            val result=when {
                !unique -> false to "重复请求或本连接回复次数达到上限，请勿重试旧请求"
                request == null -> false to "回复格式或长度无效"
                !authorized() -> false to "回复权限、连接或请求已失效"
                else -> authorizationGate.commit(generation,::authorized) { NotificationBridge.current?.reply(request,::authorized) ?: (false to "通知访问尚未连接") } ?: (false to "回复权限或连接已失效")
            }
            send(JSONObject().put("type","result").put("id",id).put("ok",result.first).put("message",result.second))
        }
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
                val challenge=Wire.read(connection,5000)
                val server=challenge.optString("nonce")
                if (challenge.optString("type") != "challenge" || challenge.optInt("version") != 1 || !Wire.hexValid(server)) throw IOException("Handshake rejected")
                val client=Wire.nonce()
                send(JSONObject().put("type","auth").put("version",1).put("nonce",client).put("proof",Wire.proof(token,"phone",server,client)).put("files",true))
                val ready=Wire.read(connection,5000)
                if (ready.optString("type") != "ready" || !Wire.verify(Wire.proof(token,"pc",server,client),ready.optString("proof"))) throw IOException("Authentication failed")
                permissions(ready); authorizationGate.change { authenticated=true }; connection.soTimeout=45000
                filePermission(connection, ready.opt("files") == true)
                status="USB 已连接 · ${if (notifications) "通知同步开启" else "电脑未开启通知同步"}"; failures=0
                resync()
                val replyIds=ReplyIds()
                while (running && !connection.isClosed) {
                    val msg=Wire.read(connection,45000)
                    when (msg.optString("type")) {
                        "pong" -> Unit
                        "permissions" -> { permissions(msg); filePermission(connection, msg.opt("files") == true); status="USB 已连接 · ${if (notifications) "通知同步开启" else "电脑未开启通知同步"}"; resync() }
                        "result" -> { if (pending.remove(msg.optString("id")) != null) controlResult=if(msg.optBoolean("ok",false)) "电脑已接受请求" else "电脑拒绝请求（权限、锁屏或输入限制）" }
                        "reply" -> receiveReply(msg,connection,replyIds)
                        "file_offer", "file_ack", "file_begin", "file_chunk", "file_end", "file_result", "file_cancel" -> fileSession?.receive(msg.optString("type"), msg)
                        else -> throw IOException("Unexpected message")
                    }
                }
            } catch (_: Exception) { if (running) status="连接断开，等待 USB 重连" }
            finally { disconnect(); socket=null }
            if (running) try { Thread.sleep(longArrayOf(1000,2000,4000,8000,15000)[failures.coerceAtMost(4)]); failures++ } catch (_: InterruptedException) { break }
        }
    }
    fun listenerLost() { authorizationGate.change {}; updateNotificationWakeLock(); enqueue { send(JSONObject().put("type","listener").put("enabled",false)) } }
    fun resync() { authorizationGate.change {}; updateNotificationWakeLock(); enqueue {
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
        authorizationGate.change { running=false; if (current === this) current=null }
        if (screenReceiverRegistered) { unregisterReceiver(screenReceiver); screenReceiverRegistered=false }
        disconnect(); reader?.interrupt(); timer.shutdownNow(); writer.shutdownNow(); fileWorker.shutdown(); status="已停止"
        stopForeground(STOP_FOREGROUND_REMOVE); super.onDestroy()
    }
}
