package io.github.chuansheng.companion

import android.content.Context
import android.content.res.ColorStateList
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.os.Build
import android.view.Gravity
import android.view.View
import android.view.WindowInsets
import android.widget.*

internal fun Context.rounded(color: Int, radius: Int) = GradientDrawable().apply {
    setColor(getColor(color))
    cornerRadius = dp(radius).toFloat()
}

internal fun Button.primaryAction() {
    setBackgroundResource(R.drawable.primary_action)
    setTextColor(context.getColorStateList(R.color.primary_action_text))
}

internal fun LinearLayout.heading(title: String) {
    addView(TextView(context).apply {
        text = title
        textSize = 20f
        setTextColor(context.getColor(R.color.ink))
        setTypeface(typeface, Typeface.BOLD)
        setPadding(0, context.dp(14), 0, context.dp(8))
        if (Build.VERSION.SDK_INT >= 28) isAccessibilityHeading = true
    })
}

internal class CompanionLayout(context: Context) : LinearLayout(context) {
    private val titles = listOf("连接", "电脑控制", "通知与隐私", "文件")
    val pages = titles.map { LinearLayout(context).apply {
        orientation = VERTICAL
        isFocusableInTouchMode = true
        setPadding(context.dp(18), 0, context.dp(18), context.dp(22))
    } }
    private val body = FrameLayout(context)
    private val scrolls = pages.map { page ->
        ScrollView(context).apply { isFillViewport = true; addView(page); body.addView(this) }
    }
    private val items = mutableListOf<TextView>()
    val status = TextView(context)
    var onTab: (Int) -> Unit = {}

    init {
        orientation = VERTICAL
        setBackgroundColor(context.getColor(R.color.canvas))
        setOnApplyWindowInsetsListener { v, insets ->
            if (Build.VERSION.SDK_INT >= 30) {
                val bars = insets.getInsets(WindowInsets.Type.systemBars() or WindowInsets.Type.displayCutout() or WindowInsets.Type.ime())
                v.setPadding(bars.left, bars.top, bars.right, bars.bottom)
            } else {
                @Suppress("DEPRECATION")
                v.setPadding(insets.systemWindowInsetLeft, insets.systemWindowInsetTop, insets.systemWindowInsetRight, insets.systemWindowInsetBottom)
            }
            insets
        }
        val brand = LinearLayout(context).apply {
            gravity = Gravity.CENTER_VERTICAL
            setPadding(context.dp(18), context.dp(8), context.dp(18), context.dp(8))
        }
        brand.addView(ImageView(context).apply { setImageResource(R.mipmap.ic_launcher) }, context.dp(44), context.dp(44))
        val names = LinearLayout(context).apply {
            orientation = VERTICAL
            setPadding(context.dp(10), 0, 0, 0)
        }
        names.addView(TextView(context).apply {
            setText(R.string.cooperation_title)
            textSize = 20f
            setTextColor(context.getColor(R.color.ink))
            setTypeface(typeface, Typeface.BOLD)
        })
        status.textSize = 13f
        status.setTextColor(context.getColor(R.color.accent))
        names.addView(status)
        brand.addView(names)
        addView(brand)
        addView(body, LayoutParams(-1, 0, 1f))
        addView(View(context).apply { setBackgroundColor(context.getColor(R.color.edge)) }, -1, context.dp(1))
        val bar = LinearLayout(context).apply {
            setBackgroundColor(context.getColor(R.color.panel))
            setPadding(context.dp(4), context.dp(4), context.dp(4), context.dp(4))
        }
        val icons = listOf(R.drawable.nav_usb, R.drawable.nav_control, R.drawable.nav_privacy, R.drawable.nav_files)
        titles.forEachIndexed { i, title ->
            val item = Button(context).apply {
                text = title
                textSize = 12f
                minWidth = 0
                minimumWidth = 0
                gravity = Gravity.CENTER
                setPadding(0, context.dp(4), 0, context.dp(4))
                setCompoundDrawablesWithIntrinsicBounds(0, icons[i], 0, 0)
                compoundDrawablePadding = context.dp(2)
                setOnClickListener { onTab(i) }
            }
            items.add(item)
            bar.addView(item, LayoutParams(0, -2, 1f))
        }
        addView(bar)
    }

    fun show(index: Int) {
        scrolls.forEachIndexed { i, scroll -> scroll.visibility = if (i == index) VISIBLE else GONE }
        items.forEachIndexed { i, item ->
            val selected = i == index
            item.isSelected = selected
            val color = context.getColor(if (selected) R.color.accent else R.color.muted)
            item.setTextColor(color)
            item.compoundDrawableTintList = ColorStateList.valueOf(color)
            item.background = RippleDrawable(ColorStateList.valueOf(context.getColor(R.color.edge)),
                context.rounded(if (selected) R.color.soft else R.color.panel, 12), null)
        }
    }
}
