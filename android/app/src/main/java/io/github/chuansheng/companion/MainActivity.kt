package io.github.chuansheng.companion

import android.app.*
import android.content.*
import android.os.*
import android.Manifest
import android.content.pm.PackageManager
import android.net.Uri
import android.provider.Settings as SystemSettings
import android.view.inputmethod.InputMethodManager
import android.widget.*

class MainActivity : Activity() {
    private lateinit var screen: CompanionLayout
    private lateinit var details: TextView
    private lateinit var start: Button
    private lateinit var stop: Button
    private lateinit var forget: Button
    private var listenerGranted = false
    private lateinit var controlPanel: ControlPanel
    private lateinit var filePanel: FilePanel
    private var selectedTab = 0
    private val handler = Handler(Looper.getMainLooper())
    private val refresh = object : Runnable {
        override fun run() { refreshState(); handler.postDelayed(this, 1000) }
    }
    private fun refreshState() {
        val prefs = Settings.prefs(this)
        val paired = !prefs.getString("token", null).isNullOrEmpty()
        val enabled = UsbBackground.enabled(this)
        val link = UsbService.status
        if (screen.status.text.toString() != link) screen.status.text = link
        if (selectedTab == 0) {
            val name = prefs.getString("name", null) ?: "未配对"
            val access = when {
                NotificationBridge.current != null -> "已连接"
                listenerGranted -> "已授权，等待系统连接"
                else -> "未授权"
            }
            val lines = "配对电脑　$name\n通知访问　$access"
            if (details.text.toString() != lines) details.text = lines
            start.isEnabled = paired && (!enabled || UsbService.current == null)
            stop.isEnabled = enabled
            forget.isEnabled = paired
        }
        if (selectedTab == 1) controlPanel.refresh()
        if (selectedTab == 3) filePanel.refresh()
    }
    override fun onCreate(state: Bundle?) {
        super.onCreate(state)
        screen = CompanionLayout(this)
        setContentView(screen)
        val sections = screen.pages
        var section = sections[0]
        fun label(t: String) {
            section.addView(TextView(this).apply {
                text = t
                textSize = 15f
                setTextColor(getColor(R.color.muted))
                setPadding(dp(2), dp(6), dp(2), dp(10))
            })
        }
        fun button(t: String, action: () -> Unit): Button = Button(this).apply {
            text = t
            setOnClickListener { action(); refreshState() }
            section.addView(this)
        }
        section.heading("设备连接")
        details = TextView(this).apply {
            textSize = 16f
            setTextColor(getColor(R.color.ink))
            background = rounded(R.color.soft, 16)
            setLineSpacing(dp(4).toFloat(), 1f)
            setPadding(dp(16), dp(14), dp(16), dp(14))
        }
        section.addView(details)
        label("首次连接时，在电脑端点击「配对 USB 手机」，再在这里确认并开始协作。")
        start = button("开始 USB 协作") {
            if (Settings.prefs(this).getString("token",null) == null) Toast.makeText(this,"请先在电脑端发起配对",Toast.LENGTH_LONG).show()
            else {
                if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS),1)
                UsbService.authorizationGate.change { Settings.prefs(this).edit().putBoolean("enabled",true).commit() }; startForegroundService(Intent(this,UsbService::class.java))
            }
        }
        start.primaryAction()
        stop = button("停止 USB 协作") { UsbService.authorizationGate.change { Settings.prefs(this).edit().putBoolean("enabled",false).commit() }; stopService(Intent(this,UsbService::class.java)) }
        section.heading("后台与电池")
        button("熄屏通知 · 电池设置") {
            val details = Intent(SystemSettings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", packageName, null))
            if (UsbBackground.batteryExempt(this)) {
                startActivity(details)
            } else {
                val allow = Intent(SystemSettings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, details.data)
                try { startActivity(allow) } catch (_: ActivityNotFoundException) { startActivity(details) }
            }
        }
        label("如熄屏后收不到通知，请允许传声在后台运行。HyperOS 如仍中断，可在传声的系统应用设置中开启「后台自启动」，并将省电策略设为「无限制」。")
        section=sections[2]
        section.heading("通知访问")
        label("通知仅同步到已配对的 USB 电脑。点击电脑上的通知即可进入投屏，在手机应用中回复。")
        button("打开系统通知访问设置") { startActivity(Intent(SystemSettings.ACTION_NOTIFICATION_LISTENER_SETTINGS)) }
        controlPanel=ControlPanel(this); sections[1].addView(controlPanel)
        filePanel = FilePanel(this, lastNonConfigurationInstance as? FileSelection)
        sections[3].addView(filePanel)
        section.heading("内容与应用")
        val hide = CheckBox(this).apply { text="隐藏所有通知标题和正文（推荐）"; isChecked=Settings.prefs(this@MainActivity).getBoolean("hide",true) }
        section.addView(hide)
        hide.setOnCheckedChangeListener { _, checked ->
            if (!checked) AlertDialog.Builder(this).setTitle("允许发送通知内容？").setMessage("通知标题和正文将发送到已配对电脑。验证码和自定义敏感词仍会隐藏，但规则不能识别所有敏感内容。").setNegativeButton("取消") { _,_ -> hide.isChecked=true }.setPositiveButton("允许") { _,_ -> UsbService.authorizationGate.change { Settings.prefs(this).edit().putBoolean("hide",false).apply() }; UsbService.current?.resync() }.setOnCancelListener { hide.isChecked=true }.show()
            else { UsbService.authorizationGate.change { Settings.prefs(this).edit().putBoolean("hide",true).apply() }; UsbService.current?.resync() }
        }
        fun ruleButton(key: String, title: String) {
            val entry = Button(this)
            fun refreshLabel() {
                val privacy = Settings.privacy(this)
                val count = Settings.list(this, key).size
                val scope = when {
                    key == "white" && !privacy.onlySelected -> "全部应用"
                    key == "white" && count == 0 -> "未选应用"
                    else -> "$count 个"
                }
                entry.text = "$title · $scope"
            }
            refreshLabel()
            entry.setOnClickListener {
                pickNoticeApps(title, Settings.list(this, key), Settings.privacy(this).onlySelected.takeIf { key == "white" }) { apps, onlySelected ->
                    UsbService.authorizationGate.change {
                        val edit = Settings.prefs(this).edit().putString(key, apps.sorted().joinToString(","))
                        if (onlySelected != null) edit.putBoolean("white_only", onlySelected)
                        edit.apply()
                    }
                    UsbService.current?.resync()
                    refreshLabel()
                }
            }
            section.addView(entry)
        }
        ruleButton("white", "允许通知的应用")
        ruleButton("black", "禁止同步的应用")
        ruleButton("hidden", "隐藏正文的应用")
        label("禁止同步优先于允许列表。")
        section.heading("敏感词")
        val words = EditText(this).apply {
            hint = "额外敏感词，用逗号或换行分隔"
            setText(Settings.prefs(this@MainActivity).getString("words", ""))
            maxLines = 5
            section.addView(this)
        }
        button("保存敏感词") {
            UsbService.authorizationGate.change {
                Settings.prefs(this).edit().putString("words", words.text.toString().take(16000)).apply()
            }
            UsbService.current?.resync()
            Toast.makeText(this,"已保存",Toast.LENGTH_SHORT).show()
        }
        section=sections[0]
        section.heading("配对管理")
        label("通知仅在 USB 连接中同步，默认隐藏标题和正文。仅接受你从电脑发起的配对。")
        forget = button("解除配对") { AlertDialog.Builder(this).setMessage("停止连接并删除手机上的配对密钥？").setNegativeButton("取消",null).setPositiveButton("解除") { _,_ -> UsbService.authorizationGate.change { Settings.prefs(this).edit().putBoolean("enabled",false).commit() }; stopService(Intent(this,UsbService::class.java)); UsbService.authorizationGate.change { Settings.prefs(this).edit().remove("token").remove("name").apply() } }.show() }
        selectedTab = state?.getInt("tab")?.coerceIn(sections.indices) ?: 0
        screen.show(selectedTab)
        screen.onTab = { index ->
            if (index != selectedTab) {
                currentFocus?.let {
                    getSystemService(InputMethodManager::class.java).hideSoftInputFromWindow(it.windowToken, 0)
                    it.clearFocus()
                }
                selectedTab = index
                screen.show(index)
                refreshState()
            }
        }
        acceptPair(intent)
    }
    override fun onSaveInstanceState(state: Bundle) {
        state.putInt("tab", selectedTab)
        super.onSaveInstanceState(state)
    }
    @Deprecated("Retains the in-memory picker session across configuration changes")
    override fun onRetainNonConfigurationInstance(): Any? = filePanel.pending
    @Deprecated("Used for returning Android system document selections")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        if (!filePanel.result(requestCode, resultCode, data)) super.onActivityResult(requestCode, resultCode, data)
    }
    override fun onNewIntent(intent: Intent) { super.onNewIntent(intent); setIntent(intent); acceptPair(intent) }
    private fun acceptPair(source: Intent) {
        val token=source.getStringExtra("pair_token") ?: return
        source.removeExtra("pair_token")
        if (!Wire.hexValid(token)) { Toast.makeText(this,"配对请求无效",Toast.LENGTH_SHORT).show(); return }
        val name=source.getStringExtra("pair_name")?.take(128) ?: "USB 电脑"
        AlertDialog.Builder(this).setTitle("接受 USB 配对？").setMessage("电脑名称：$name\n\n仅在你刚从传声电脑端发起配对时接受。接受会替换现有配对；不会自动开启通知访问或协作。").setNegativeButton("拒绝",null).setPositiveButton("接受") { _,_ ->
            UsbService.authorizationGate.change { Settings.prefs(this).edit().putBoolean("enabled",false).commit() }; stopService(Intent(this,UsbService::class.java))
            UsbService.authorizationGate.change { Settings.prefs(this).edit().putString("token",token).putString("name",name).commit() }
        }.show()
    }
    override fun onResume() { super.onResume(); listenerGranted = NotificationBridge.accessGranted(this); UsbBackground.restore(this); handler.post(refresh) }
    override fun onPause() { handler.removeCallbacks(refresh); super.onPause() }
}
