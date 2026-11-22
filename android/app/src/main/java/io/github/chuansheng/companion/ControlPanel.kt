package io.github.chuansheng.companion

import android.app.AlertDialog
import android.content.Context
import android.graphics.Color
import android.graphics.drawable.GradientDrawable
import android.os.SystemClock
import android.text.InputFilter
import android.view.*
import android.view.inputmethod.EditorInfo
import android.widget.*
import java.util.UUID

class ControlPanel(context: Context) : LinearLayout(context) {
    private val controls=mutableListOf<View>()
    private val state=TextView(context)
    private val lockButton: Button
    private val runMacro: Button
    private val keyLabels = listOf("复制", "粘贴", "剪切", "撤销", "全选", "切换窗口", "回车", "退格", "Esc")
    private val macro = Settings.prefs(context).getString("macro", "").orEmpty()
        .split(',').filter { it in Control.keys }.take(8).toMutableList()
    private val macroLabel = TextView(context)
    private fun send(action: String, dx: Int=0, dy: Int=0, delta: Int=0, name: String="", text: String="", button: String="", keys: List<String> = emptyList()) {
        val frame=Control.frame(action,UUID.randomUUID().toString(),dx,dy,delta,name,text,button,keys)
        if(frame == null || UsbService.current?.sendControl(frame) != true) Toast.makeText(context,"未发送：请检查连接、电脑授权和输入长度",Toast.LENGTH_SHORT).show()
    }
    private fun actionButton(label: String, requiresControl: Boolean = true, action: () -> Unit) = Button(context).apply {
        text = label
        minWidth = 0
        minHeight = context.dp(48)
        if (requiresControl) controls.add(this)
        setOnClickListener { action() }
    }
    private fun row(vararg buttons: Button) = LinearLayout(context).apply {
        buttons.forEach { addView(it, LayoutParams(0, LayoutParams.WRAP_CONTENT, 1f)) }
    }
    private fun surface(color: Int) = GradientDrawable().apply {
        setColor(color)
        cornerRadius = context.dp(12).toFloat()
    }
    init {
        orientation = VERTICAL
        state.setPadding(0, context.dp(6), 0, context.dp(8))
        addView(state)
        val nav = LinearLayout(context)
        addView(nav)
        val panes = List(4) {
            LinearLayout(context).apply {
                orientation = VERTICAL
                setPadding(0, context.dp(8), 0, 0)
                visibility = GONE
            }.also { pane -> addView(pane) }
        }
        val tabs = listOf("鼠标", "输入", "媒体", "快捷").map { label ->
            Button(context, null, android.R.attr.borderlessButtonStyle).apply {
                text = label
                minWidth = 0
                minHeight = context.dp(48)
                setPadding(context.dp(6), 0, context.dp(6), 0)
                nav.addView(this, LayoutParams(0, LayoutParams.WRAP_CONTENT, 1f))
            }
        }
        fun select(index: Int) {
            panes.forEachIndexed { i, pane -> pane.visibility = if (i == index) VISIBLE else GONE }
            tabs.forEachIndexed { i, tab ->
                tab.isSelected = i == index
                tab.setTextColor(Color.rgb(28, 48, 79))
                tab.backgroundTintList = null
                tab.background = surface(if (i == index) Color.rgb(220, 233, 255) else Color.TRANSPARENT)
            }
        }
        tabs.forEachIndexed { i, tab -> tab.setOnClickListener { select(i) } }
        select(0)

        buildPointer(panes[0])
        buildInput(panes[1])
        buildMedia(panes[2])
        val shortcuts = panes[3]
        keyLabels.indices.chunked(3).forEach { indices ->
            shortcuts.addView(row(*indices.map { i ->
                actionButton(keyLabels[i]) { send("key", name = Control.keys[i]) }
            }.toTypedArray()))
        }
        macroLabel.setPadding(context.dp(4), context.dp(12), context.dp(4), context.dp(4))
        shortcuts.addView(macroLabel)
        runMacro = actionButton("运行组合", requiresControl = false) { send("macro", keys = macro.toList()) }
        shortcuts.addView(row(actionButton("编辑组合", requiresControl = false) { editMacro() }, runMacro))
        lockButton = actionButton("锁定电脑…", requiresControl = false) { confirmLock() }
        shortcuts.addView(lockButton)
        macroLabel.text = macroText(macro)
        refresh()
    }

    private fun buildPointer(pane: LinearLayout) {
        val pad = TextView(context).apply {
            text = "触控板\n单指移动  ·  双指滚动"
            textSize = 17f
            gravity = Gravity.CENTER
            setTextColor(Color.rgb(28, 48, 79))
            background = surface(Color.rgb(231, 239, 252))
            contentDescription = "电脑触控板，单指移动鼠标，双指纵向滚动"
        }
        val height = (resources.configuration.screenHeightDp * 0.40).toInt().coerceIn(190, 355)
        pane.addView(pad, LayoutParams(LayoutParams.MATCH_PARENT, context.dp(height)))
        controls.add(pad)
        var x=0f; var y=0f; var fingers=0; var last=0L
        pad.setOnTouchListener { view,event ->
            if(!view.isEnabled || UsbService.current?.canControl != true) false else {
                val cx=(0 until event.pointerCount).sumOf { event.getX(it).toDouble() }.toFloat()/event.pointerCount
                val cy=(0 until event.pointerCount).sumOf { event.getY(it).toDouble() }.toFloat()/event.pointerCount
                when(event.actionMasked) {
                    MotionEvent.ACTION_DOWN, MotionEvent.ACTION_POINTER_DOWN, MotionEvent.ACTION_POINTER_UP -> { x=cx; y=cy; fingers=event.pointerCount; parent.requestDisallowInterceptTouchEvent(true) }
                    MotionEvent.ACTION_MOVE -> {
                        if(fingers!=event.pointerCount) { x=cx; y=cy; fingers=event.pointerCount }
                        val now=SystemClock.elapsedRealtime()
                        if(now-last>=17) {
                            if(fingers==1) { val dx=(cx-x).toInt().coerceIn(-200,200); val dy=(cy-y).toInt().coerceIn(-200,200); if(dx!=0 || dy!=0) { send("move",dx=dx,dy=dy); x=cx; y=cy; last=now } }
                            else if(fingers==2) { val delta=((y-cy)/(24*resources.displayMetrics.density)).toInt().coerceIn(-10,10); if(delta!=0) { send("scroll",delta=delta); x=cx; y=cy; last=now } }
                        }
                    }
                    MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> { fingers=0; parent.requestDisallowInterceptTouchEvent(false); if(event.actionMasked==MotionEvent.ACTION_UP) view.performClick() }
                }; true
            }
        }
        pane.addView(row(
            actionButton("鼠标左键") { send("click", button = "left") },
            actionButton("鼠标右键") { send("click", button = "right") }
        ))
    }

    private fun buildInput(pane: LinearLayout) {
        val input = EditText(context).apply {
            hint = "输入要发给电脑的文字"
            isSingleLine = true
            filters = arrayOf(InputFilter.LengthFilter(2000))
            isSaveEnabled = false
            imeOptions = EditorInfo.IME_ACTION_SEND
        }
        val sendText = { send("text", text = input.text.toString()) }
        input.setOnEditorActionListener { _, action, _ ->
            if (action == EditorInfo.IME_ACTION_SEND) { sendText(); true } else false
        }
        pane.addView(input)
        controls.add(input)
        pane.addView(row(
            actionButton("发送文字", action = sendText),
            actionButton("电脑回车") { send("key", name = "enter") }
        ))
    }

    private fun buildMedia(pane: LinearLayout) {
        pane.addView(row(
            actionButton("上一首") { send("media", name = "previous") },
            actionButton("播放/暂停") { send("media", name = "playPause") },
            actionButton("下一首") { send("media", name = "next") }
        ))
        pane.addView(row(
            actionButton("音量 −") { send("media", name = "volumeDown") },
            actionButton("静音") { send("media", name = "mute") },
            actionButton("音量 +") { send("media", name = "volumeUp") }
        ))
    }

    private fun macroText(steps: List<String>) =
        if (steps.isEmpty()) "尚未添加组合" else steps.joinToString(" → ") { keyLabels[Control.keys.indexOf(it)] }

    private fun editMacro() {
        val draft = macro.toMutableList()
        val body = LinearLayout(context).apply {
            orientation = VERTICAL
            setPadding(context.dp(20), context.dp(10), context.dp(20), 0)
        }
        val sequence = TextView(context)
        val choice = Spinner(context).apply {
            adapter = ArrayAdapter(context, android.R.layout.simple_spinner_dropdown_item, keyLabels)
        }
        fun update() { sequence.text = "${draft.size}/8　${macroText(draft)}" }
        body.addView(sequence)
        body.addView(choice)
        body.addView(row(
            actionButton("添加一步", requiresControl = false) {
                if (draft.size < 8) draft.add(Control.keys[choice.selectedItemPosition])
                update()
            },
            actionButton("移除末步", requiresControl = false) {
                if (draft.isNotEmpty()) draft.removeAt(draft.lastIndex)
                update()
            }
        ))
        update()
        AlertDialog.Builder(context)
            .setTitle("编辑按键组合")
            .setView(body)
            .setNegativeButton("取消", null)
            .setNeutralButton("清空", null)
            .setPositiveButton("保存") { _, _ ->
                macro.clear()
                macro.addAll(draft)
                Settings.prefs(context).edit().putString("macro", macro.joinToString(",")).apply()
                macroLabel.text = macroText(macro)
                refresh()
            }
            .show().also { dialog ->
                dialog.getButton(AlertDialog.BUTTON_NEUTRAL).setOnClickListener { draft.clear(); update() }
            }
    }

    private fun confirmLock() {
        val service = UsbService.current ?: return
        if (!service.canLock) return
        val generation = service.controlGeneration()
        AlertDialog.Builder(context).setTitle("锁定 Windows？").setMessage("电脑将立即锁屏。手机不能远程解锁。")
            .setNegativeButton("取消", null)
            .setPositiveButton("锁定") { _, _ ->
                if (UsbService.current === service) {
                    service.sendControl(Control.frame("lock", UUID.randomUUID().toString())!!, generation)
                }
            }.show()
    }
    fun refresh() {
        val service=UsbService.current
        val enabled=service?.canControl==true
        controls.forEach { it.isEnabled=enabled }
        lockButton.isEnabled=service?.canLock==true
        runMacro.isEnabled = enabled && macro.isNotEmpty()
        state.text = if (enabled) service.controlResult.ifBlank { "已授权控制" }
            else "连接 USB 后，在电脑端允许手机控制"
    }
}
