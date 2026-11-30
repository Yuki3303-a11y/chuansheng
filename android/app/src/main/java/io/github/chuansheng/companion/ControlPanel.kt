package io.github.chuansheng.companion

import android.app.AlertDialog
import android.content.Context
import android.text.TextWatcher
import android.text.Editable
import android.text.SpannableString
import android.text.Spanned
import android.text.style.StyleSpan
import android.text.style.RelativeSizeSpan
import android.graphics.Typeface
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
    private lateinit var textInput: EditText
    private lateinit var submit: Button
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
    init {
        orientation = VERTICAL
        heading("电脑触控板")
        state.setPadding(0, context.dp(6), 0, context.dp(8))
        addView(state)
        buildPointer(this)
        buildInput(this)
        heading("媒体与音量")
        buildMedia(this)
        heading("快捷操作")
        val shortcuts = this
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
            val title = "触控板"
            text = SpannableString("$title\n轻点左键  ·  长按右键\n单指移动  ·  双指滚动").apply {
                setSpan(StyleSpan(Typeface.BOLD), 0, title.length, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE)
                setSpan(RelativeSizeSpan(1.5f), 0, title.length, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE)
            }
            textSize = 15f
            setLineSpacing(context.dp(4).toFloat(), 1f)
            gravity = Gravity.CENTER
            setTextColor(context.getColor(R.color.accent))
            background = context.rounded(R.color.soft, 18)
            contentDescription = "电脑触控板，轻点左键，长按右键，单指移动，双指滚动"
        }
        val height = (resources.configuration.screenHeightDp * 0.32).toInt().coerceIn(160, 275)
        pane.addView(pad, LayoutParams(LayoutParams.MATCH_PARENT, context.dp(height)))
        controls.add(pad)
        var x=0f; var y=0f; var fingers=0; var last=0L
        var startX = 0f
        var startY = 0f
        var moving = false
        var longPressed = false
        var owner: UsbService? = null
        var generation = -1L
        val slop = ViewConfiguration.get(context).scaledTouchSlop
        fun currentGesture() = owner != null && UsbService.current === owner &&
            owner?.canControl == true && owner?.controlGeneration() == generation &&
            pad.isShown && pad.hasWindowFocus()
        pad.setOnClickListener { send("click", button = "left") }
        pad.setOnLongClickListener {
            send("click", button = "right")
            true
        }
        val gestures = GestureDetector(context, object : GestureDetector.SimpleOnGestureListener() {
            override fun onDown(e: MotionEvent) = true
            override fun onSingleTapUp(e: MotionEvent): Boolean =
                !moving && currentGesture() && pad.performClick()
            override fun onLongPress(e: MotionEvent) {
                if (!moving && currentGesture()) {
                    longPressed = true
                    pad.performLongClick()
                }
            }
        })
        pad.setOnTouchListener { view,event ->
            if (event.actionMasked == MotionEvent.ACTION_DOWN) {
                owner = UsbService.current
                generation = owner?.controlGeneration() ?: -1
                startX = event.x
                startY = event.y
                moving = false
                longPressed = false
            }
            if (event.pointerCount > 1 || kotlin.math.hypot(event.x - startX, event.y - startY) > slop) moving = true
            gestures.onTouchEvent(event)
            if (!view.isEnabled || !currentGesture()) {
                owner = null
                view.parent.requestDisallowInterceptTouchEvent(false)
                false
            } else {
                val cx=(0 until event.pointerCount).sumOf { event.getX(it).toDouble() }.toFloat()/event.pointerCount
                val cy=(0 until event.pointerCount).sumOf { event.getY(it).toDouble() }.toFloat()/event.pointerCount
                when(event.actionMasked) {
                    MotionEvent.ACTION_DOWN, MotionEvent.ACTION_POINTER_DOWN, MotionEvent.ACTION_POINTER_UP -> { x=cx; y=cy; fingers=event.pointerCount; parent.requestDisallowInterceptTouchEvent(true) }
                    MotionEvent.ACTION_MOVE -> {
                        if(fingers!=event.pointerCount) { x=cx; y=cy; fingers=event.pointerCount }
                        val now=SystemClock.elapsedRealtime()
                        if(moving && !longPressed && now-last>=17) {
                            if(fingers==1) { val dx=(cx-x).toInt().coerceIn(-200,200); val dy=(cy-y).toInt().coerceIn(-200,200); if(dx!=0 || dy!=0) { send("move",dx=dx,dy=dy); x=cx; y=cy; last=now } }
                            else if(fingers==2) { val delta=((y-cy)/(24*resources.displayMetrics.density)).toInt().coerceIn(-10,10); if(delta!=0) { send("scroll",delta=delta); x=cx; y=cy; last=now } }
                        }
                    }
                    MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> { fingers=0; parent.requestDisallowInterceptTouchEvent(false); owner=null }
                }; true
            }
        }
    }

    private fun buildInput(pane: LinearLayout) {
        val input = EditText(context).apply {
            hint = "输入要发给电脑的文字"
            isSingleLine = true
            filters = arrayOf(InputFilter.LengthFilter(2000))
            isSaveEnabled = false
            imeOptions = EditorInfo.IME_ACTION_SEND
        }
        textInput = input
        val sendText = { if (input.text.isNotEmpty()) send("text", text = input.text.toString()) }
        submit = actionButton("发送文字", requiresControl = false, action = sendText)
        input.addTextChangedListener(object : TextWatcher {
            override fun beforeTextChanged(s: CharSequence?, start: Int, count: Int, after: Int) {}
            override fun onTextChanged(s: CharSequence?, start: Int, before: Int, count: Int) {
                submit.isEnabled = !s.isNullOrEmpty() && UsbService.current?.canControl == true
            }
            override fun afterTextChanged(s: Editable?) {}
        })
        input.setOnEditorActionListener { _, action, _ ->
            if (action == EditorInfo.IME_ACTION_SEND) { sendText(); true } else false
        }
        pane.addView(input)
        controls.add(input)
        pane.addView(row(
            submit,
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
        submit.isEnabled = enabled && textInput.text.isNotEmpty()
        lockButton.isEnabled=service?.canLock==true
        runMacro.isEnabled = enabled && macro.isNotEmpty()
        val message = if (enabled) service.controlResult.ifBlank { "已授权控制" }
            else "连接 USB 后，在电脑端允许手机控制"
        if (state.text.toString() != message) state.text = message
    }
}
