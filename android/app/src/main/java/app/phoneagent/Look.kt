package app.phoneagent

import android.content.Context
import android.content.res.ColorStateList
import android.content.res.Configuration
import android.graphics.Typeface
import android.graphics.drawable.ColorDrawable
import android.graphics.drawable.Drawable
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.os.Build
import android.text.Editable
import android.text.InputType
import android.text.TextWatcher
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.view.Window
import android.view.WindowInsetsController
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.Switch
import android.widget.TextView

/** Colours and building blocks, so every page and pop-up looks the same. */
class Look(val c: Context, val dark: Boolean = c.resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK == Configuration.UI_MODE_NIGHT_YES) {
    private fun pick(light: Long, night: Long) = (if (dark) night else light).toInt()
    val back = pick(0xFFF6F6F3, 0xFF121314)
    val card = pick(0xFFFFFFFF, 0xFF1D1F21)
    val ink = pick(0xFF1A1B1D, 0xFFEDEDEA)
    val soft = pick(0xFF5C6065, 0xFFA5A9AD)
    val line = pick(0xFFDEDED9, 0xFF34373A)
    val accent = pick(0xFF1C5BB8, 0xFF8AB8FF)
    val onAccent = pick(0xFFFFFFFF, 0xFF0B2347)
    val warn = pick(0xFFA33A1B, 0xFFFFB59C)

    /** Colours the phone's own bars at the top and bottom like the page. Call it after setContentView. */
    @Suppress("DEPRECATION")
    fun bars(w: Window, below: Int = back) {
        if (Build.VERSION.SDK_INT >= 30) { val both = WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS or WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS; w.insetsController?.setSystemBarsAppearance(if (dark) 0 else both, both) }
        else if (Build.VERSION.SDK_INT >= 23 && !dark) w.decorView.systemUiVisibility = View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR or if (Build.VERSION.SDK_INT >= 26) View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR else 0
        if (Build.VERSION.SDK_INT < 35) { w.statusBarColor = if (Build.VERSION.SDK_INT >= 23 || dark) back else 0xFF303234.toInt(); if (Build.VERSION.SDK_INT >= 26 || dark) w.navigationBarColor = below }
    }

    fun dp(v: Int) = (v * c.resources.displayMetrics.density + 0.5f).toInt()
    fun box(fill: Int, radius: Int = 14, edge: Int = 0): GradientDrawable = GradientDrawable().apply { setColor(fill); cornerRadius = dp(radius).toFloat(); if (edge != 0) setStroke(maxOf(1, dp(1)), edge) }
    fun press(b: Drawable, on: Int = ink): Drawable = RippleDrawable(ColorStateList.valueOf(on and 0xFFFFFF or 0x26000000), b, if (b is ColorDrawable) ColorDrawable(-1) else null)

    fun text(s: CharSequence, size: Float = 16f, color: Int = ink, bold: Boolean = false) = TextView(c).apply { text = s; textSize = size; setTextColor(color); if (bold) typeface = Typeface.create("sans-serif-medium", Typeface.NORMAL); setLineSpacing(0f, 1.12f) }
    fun title(s: String) = text(s, 26f, bold = true).apply { if (android.os.Build.VERSION.SDK_INT >= 28) isAccessibilityHeading = true }
    fun head(s: String) = text(s, 18f, bold = true).apply { if (android.os.Build.VERSION.SDK_INT >= 28) isAccessibilityHeading = true }
    fun note(s: CharSequence) = text(s, 14f, soft)

    /** [main]: the one thing most people come here for. */
    fun button(s: String, main: Boolean = false, act: () -> Unit) = Button(c).apply {
        text = s; textSize = 15f; isAllCaps = false; stateListAnimator = null; letterSpacing = 0f
        setTextColor(if (main) onAccent else ink)
        background = press(if (main) box(accent, 12) else box(card, 12, line), if (main) onAccent else ink)
        minHeight = dp(48); minimumHeight = dp(48); minWidth = dp(64); minimumWidth = dp(64)
        setPadding(dp(16), dp(8), dp(16), dp(8))
        setOnClickListener { act() }
    }

    fun field(hint: String, value: String = "", lines: Int = 1, type: Int = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_CAP_SENTENCES, changed: (String) -> Unit = {}) = EditText(c).apply {
        this.hint = hint; textSize = 16f; setTextColor(ink); setHintTextColor(soft)
        inputType = if (lines > 1) type or InputType.TYPE_TEXT_FLAG_MULTI_LINE else type
        minLines = lines; if (lines > 1) { maxLines = lines + 6; gravity = Gravity.TOP or Gravity.START }
        background = box(card, 12, line); setPadding(dp(14), dp(12), dp(14), dp(12)); minHeight = dp(48)
        setText(value)
        addTextChangedListener(object : TextWatcher {
            override fun beforeTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) {}
            override fun onTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) {}
            override fun afterTextChanged(s: Editable?) = changed(s.toString())
        })
    }
    fun number(hint: String, value: Int, changed: (Int) -> Unit) = field(hint, value.toString(), 1, InputType.TYPE_CLASS_NUMBER) { t -> t.toIntOrNull()?.let(changed) }

    fun toggle(title: String, on: Boolean, about: String = "", changed: (Boolean) -> Unit): View {
        val s = Switch(c).apply { text = title; textSize = 16f; setTextColor(ink); isChecked = on; minHeight = dp(48); setPadding(0, dp(4), 0, dp(4)); switchPadding = dp(16); setOnCheckedChangeListener { _, v -> changed(v) } }
        return if (about == "") s else column(0, s, note(about))
    }

    fun column(gap: Int, vararg v: View?) = LinearLayout(c).apply { orientation = LinearLayout.VERTICAL; for (x in v) if (x != null) put(x, gap) }
    fun row(gap: Int, vararg v: View?) = Flow(c, dp(gap)).apply { for (x in v) if (x != null) addView(x) }
    fun panel(vararg v: View?, gap: Int = 8) = column(gap, *v).apply { background = box(card, 14, if (dark) 0 else line); setPadding(dp(16), dp(14), dp(16), dp(14)) }
    /** A line in a list that can be tapped. */
    fun item(title: String, about: String, act: () -> Unit) = column(2, text(title, 16f, bold = true), if (about == "") null else note(about)).apply {
        background = press(box(card, 14, line)); setPadding(dp(16), dp(12), dp(16), dp(12)); minimumHeight = dp(56); gravity = Gravity.CENTER_VERTICAL
        isClickable = true; isFocusable = true; setOnClickListener { act() }
    }

    fun LinearLayout.put(v: View, gap: Int = 0) { addView(v, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply { if (childCount > 0) topMargin = dp(gap) }) }
}

/** Puts things beside each other and starts a new line when there is no room, so buttons never run off a narrow screen. */
class Flow(c: Context, private val gap: Int) : ViewGroup(c) {
    override fun onMeasure(w: Int, h: Int) {
        val room = MeasureSpec.getSize(w); var x = 0; var y = 0; var line = 0
        for (i in 0 until childCount) {
            val v = getChildAt(i); if (v.visibility == GONE) continue
            v.measure(MeasureSpec.makeMeasureSpec(room, MeasureSpec.AT_MOST), MeasureSpec.makeMeasureSpec(0, MeasureSpec.UNSPECIFIED))
            if (x > 0 && x + v.measuredWidth > room) { x = 0; y += line + gap; line = 0 }
            x += v.measuredWidth + gap; line = maxOf(line, v.measuredHeight)
        }
        setMeasuredDimension(room, y + line)
    }
    override fun onLayout(changed: Boolean, l: Int, t: Int, r: Int, b: Int) {
        val room = r - l; val rtl = layoutDirection == LAYOUT_DIRECTION_RTL; val line = ArrayList<View>(); var x = 0; var y = 0
        // Things of different height sit on one middle line.
        fun put() {
            val high = line.maxOfOrNull { it.measuredHeight } ?: return; var from = 0
            for (v in line) { val at = if (rtl) room - from - v.measuredWidth else from; val top = y + (high - v.measuredHeight) / 2; v.layout(at, top, at + v.measuredWidth, top + v.measuredHeight); from += v.measuredWidth + gap }
            y += high + gap; line.clear()
        }
        for (i in 0 until childCount) {
            val v = getChildAt(i); if (v.visibility == GONE) continue
            if (x > 0 && x + v.measuredWidth > room) { put(); x = 0 }
            line.add(v); x += v.measuredWidth + gap
        }
        put()
    }
}
