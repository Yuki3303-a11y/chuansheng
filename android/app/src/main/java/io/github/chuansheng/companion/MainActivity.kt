package io.github.chuansheng.companion

import android.app.*
import android.content.*
import android.os.*
import android.Manifest
import android.content.pm.PackageManager
import android.net.Uri
import android.provider.Settings as SystemSettings
import android.text.TextUtils
import android.widget.*
import android.view.View

class MainActivity : Activity() {
    private lateinit var status: TextView
    private lateinit var controlPanel: ControlPanel
    private lateinit var filePanel: FilePanel
    private var selectedTab = 0
    private val handler = Handler(Looper.getMainLooper())
    private val refresh = object : Runnable { override fun run() { status.text = "配对：${Settings.prefs(this@MainActivity).getString("name", "未配对")}\n${UsbService.status}\n通知访问：${if (NotificationBridge.current != null) "已连接" else "未授权或尚未连接"}"; if (selectedTab == 1) controlPanel.refresh(); if (selectedTab == 3) filePanel.refresh(); handler.postDelayed(this,1000) } }
    override fun onCreate(state: Bundle?) {
        super.onCreate(state)
        val layout = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(24,40,24,24) }
        // Android 15+ enforces edge-to-edge; use actual system insets rather than fixed status-bar assumptions.
        layout.setOnApplyWindowInsetsListener { view, insets -> view.setPadding(24, insets.systemWindowInsetTop + 16, 24, insets.systemWindowInsetBottom + 16); insets }
        setContentView(ScrollView(this).apply { addView(layout) })
        var section=layout
        fun label(t: String) { section.addView(TextView(this).apply { text=t; textSize=17f; setPadding(0,12,0,12) }) }
        fun button(t: String, action: () -> Unit) { section.addView(Button(this).apply { text=t; setOnClickListener { action() } }) }
        label("传声 · USB 协作")
        status = TextView(this); layout.addView(status)
        val tabs=LinearLayout(this); layout.addView(tabs)
        val sections=List(4) { LinearLayout(this).apply { orientation=LinearLayout.VERTICAL; visibility=View.GONE; layout.addView(this) } }
        fun showTab(index: Int) {
            selectedTab = index
            sections.forEachIndexed { position, view -> view.visibility = if (position == index) View.VISIBLE else View.GONE }
        }
        listOf("连接","电脑控制","通知与隐私","文件").forEachIndexed { index,title ->
            tabs.addView(Button(this).apply {
                text = title
                textSize = 14f
                setSingleLine(true)
                ellipsize = TextUtils.TruncateAt.END
                minWidth = 0
                minimumWidth = 0
                setPadding(2, paddingTop, 2, paddingBottom)
                setOnClickListener { showTab(index); if (index == 1) controlPanel.refresh(); if (index == 3) filePanel.refresh() }
            }, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
        }
        showTab(state?.getInt("tab")?.coerceIn(sections.indices) ?: 0)
        section=sections[0]
        label("仅通过 USB ADB 回环通道连接电脑。默认隐藏所有标题和正文，不保存通知历史。请只接受你刚在电脑端发起的配对。")
        button("开始 USB 协作") {
            if (Settings.prefs(this).getString("token",null) == null) Toast.makeText(this,"请先在电脑端发起配对",Toast.LENGTH_LONG).show()
            else {
                if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS),1)
                UsbService.authorizationGate.change { Settings.prefs(this).edit().putBoolean("enabled",true).commit() }; startForegroundService(Intent(this,UsbService::class.java))
            }
        }
        button("停止 USB 协作") { UsbService.authorizationGate.change { Settings.prefs(this).edit().putBoolean("enabled",false).commit() }; stopService(Intent(this,UsbService::class.java)) }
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
        label("通知仅同步到已配对的 USB 电脑。回复还需要电脑端单独授权；隐私隐藏内容或手机锁屏时禁止回复。")
        button("打开系统通知访问设置") { startActivity(Intent(SystemSettings.ACTION_NOTIFICATION_LISTENER_SETTINGS)) }
        controlPanel=ControlPanel(this); sections[1].addView(controlPanel)
        filePanel = FilePanel(this, lastNonConfigurationInstance as? FileSelection)
        sections[3].addView(filePanel)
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
        button("解除配对") { AlertDialog.Builder(this).setMessage("停止连接并删除手机上的配对密钥？").setNegativeButton("取消",null).setPositiveButton("解除") { _,_ -> UsbService.authorizationGate.change { Settings.prefs(this).edit().putBoolean("enabled",false).commit() }; stopService(Intent(this,UsbService::class.java)); UsbService.authorizationGate.change { Settings.prefs(this).edit().remove("token").remove("name").apply() } }.show() }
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
    override fun onResume() { super.onResume(); UsbBackground.restore(this); handler.post(refresh) }
    override fun onPause() { handler.removeCallbacks(refresh); super.onPause() }
}
