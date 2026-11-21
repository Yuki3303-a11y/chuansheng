package io.github.chuansheng.companion

import android.app.AlertDialog
import android.content.Context
import android.graphics.Color
import android.os.SystemClock
import android.text.InputFilter
import android.view.*
import android.widget.*
import java.util.UUID

class ControlPanel(context: Context) : LinearLayout(context) {
    private val controls=mutableListOf<View>()
    private val state=TextView(context)
    private val lockButton: Button
    private fun send(action: String, dx: Int=0, dy: Int=0, delta: Int=0, name: String="", text: String="", button: String="", keys: List<String> = emptyList()) {
        val frame=Control.frame(action,UUID.randomUUID().toString(),dx,dy,delta,name,text,button,keys)
        if(frame == null || UsbService.current?.sendControl(frame) != true) Toast.makeText(context,"未发送：请检查连接、电脑授权和输入长度",Toast.LENGTH_SHORT).show()
    }
    private fun row(items: List<Pair<String,()->Unit>>) {
        val row=LinearLayout(context)
        items.forEach { (label,action) -> row.addView(Button(context).apply { text=label; controls.add(this); setOnClickListener { action() } },LayoutParams(0,LayoutParams.WRAP_CONTENT,1f)) }
        addView(row)
    }
    init {
        orientation=VERTICAL
        addView(TextView(context).apply { text="电脑控制"; textSize=21f }); addView(state)
        val pad=TextView(context).apply { text="触控板\n单指移动 · 双指滚动\n点击请使用下方左右键"; gravity=Gravity.CENTER; setBackgroundColor(Color.rgb(225,235,239)); contentDescription="电脑触控板，单指移动鼠标，双指纵向滚动" }
        addView(pad,LayoutParams(LayoutParams.MATCH_PARENT,(180*resources.displayMetrics.density).toInt())); controls.add(pad)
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
        row(listOf("左键" to { send("click",button="left") },"右键" to { send("click",button="right") }))
        val textInput=EditText(context).apply { hint="发送文字（最多2000字符）"; isSingleLine=true; filters=arrayOf(InputFilter.LengthFilter(2000)); isSaveEnabled=false }
        addView(textInput); controls.add(textInput)
        row(listOf("发送文字" to { send("text",text=textInput.text.toString()) }, "回车" to { send("key",name="enter") }))
        val labels=listOf("复制","粘贴","剪切","撤销","全选","切换窗口","回车","退格","Esc")
        Control.keys.indices.chunked(3).forEach { indices -> row(indices.map { labels[it] to { send("key",name=Control.keys[it]) } }) }
        val mediaLabels=listOf("播放/暂停","上一首","下一首","音量+","音量−","静音")
        Control.media.indices.chunked(3).forEach { indices -> row(indices.map { mediaLabels[it] to { send("media",name=Control.media[it]) } }) }
        addView(TextView(context).apply { text="自定义快捷操作：按顺序组合下列按键，最多8步" })
        val macro=Settings.prefs(context).getString("macro","")!!.split(',').filter { it in Control.keys }.take(8).toMutableList()
        val macroLabel=TextView(context)
        fun updateMacro() { macroLabel.text=if(macro.isEmpty()) "尚未添加步骤" else macro.joinToString(" → "); Settings.prefs(context).edit().putString("macro",macro.joinToString(",")).apply() }
        val choice=Spinner(context).apply { adapter=ArrayAdapter(context,android.R.layout.simple_spinner_dropdown_item,Control.keys) }
        addView(choice); controls.add(choice); addView(macroLabel); updateMacro()
        row(listOf("添加步骤" to { if(macro.size<8) { macro.add(choice.selectedItem.toString()); updateMacro() } },"清空" to { macro.clear(); updateMacro() },"执行" to { send("macro",keys=macro.toList()) }))
        lockButton=Button(context).apply { text="锁定电脑…"; setOnClickListener {
            val service=UsbService.current ?: return@setOnClickListener
            val generation=service.controlGeneration()
            if(service.canLock) AlertDialog.Builder(context).setTitle("锁定 Windows？").setMessage("电脑将立即锁屏。手机不能远程解锁。").setNegativeButton("取消",null).setPositiveButton("锁定") { _,_ ->
                if(UsbService.current === service) service.sendControl(Control.frame("lock",UUID.randomUUID().toString())!!,generation)
            }.show()
        } }
        addView(lockButton); refresh()
    }
    fun refresh() {
        val service=UsbService.current
        val enabled=service?.canControl==true
        controls.forEach { it.isEnabled=enabled }
        lockButton.isEnabled=service?.canLock==true
        state.text=if(enabled) "已授权控制 · ${service.controlResult}" else "控制未启用：连接 USB 后在电脑端勾选允许控制"
    }
}
