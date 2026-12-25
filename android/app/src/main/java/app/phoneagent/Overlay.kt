package app.phoneagent

import android.annotation.SuppressLint
import android.graphics.PixelFormat
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.text.TextUtils
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup.LayoutParams.MATCH_PARENT
import android.view.ViewGroup.LayoutParams.WRAP_CONTENT
import android.view.WindowManager
import android.view.WindowManager.LayoutParams
import android.widget.LinearLayout
import android.widget.ScrollView
import java.util.concurrent.CountDownLatch
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import kotlin.math.abs

/** The strip that shows what is going on, and the questions that come up during a job. They float above other apps. */
@SuppressLint("StaticFieldLeak") // taken down when the job ends
object Overlay {
    val ui = Handler(Looper.getMainLooper())
    private var strip: Strip? = null
    /** Takes away the cards that no job waits for. */
    private val cards = ArrayList<() -> Unit>()
    @Volatile private var asking = 0
    private const val PLAIN = LayoutParams.FLAG_NOT_FOCUSABLE or LayoutParams.FLAG_NOT_TOUCH_MODAL

    @Suppress("DEPRECATION")
    fun window(w: Int, h: Int, flags: Int) = LayoutParams(w, h, if (Build.VERSION.SDK_INT >= 22) LayoutParams.TYPE_ACCESSIBILITY_OVERLAY else LayoutParams.TYPE_SYSTEM_ALERT, flags, PixelFormat.TRANSLUCENT)
    fun add(s: AgentService, v: View, p: LayoutParams): Boolean = try { s.getSystemService(WindowManager::class.java, "window").addView(v, p); true } catch (e: RuntimeException) { Store.log("I could not show a window over other apps: ${e.message}"); false }
    fun update(s: AgentService, v: View, p: LayoutParams) { if (v.isAttachedToWindow) try { s.getSystemService(WindowManager::class.java, "window").updateViewLayout(v, p) } catch (e: RuntimeException) { } }
    fun remove(s: AgentService, v: View) { try { s.getSystemService(WindowManager::class.java, "window").removeViewImmediate(v) } catch (e: RuntimeException) { } }
    private fun <T> AgentService.getSystemService(c: Class<T>, name: String): T = c.cast(getSystemService(name))!!

    @SuppressLint("ClickableViewAccessibility")
    private class Strip(val s: AgentService, val name: String, buttons: Array<out Pair<String, () -> Unit>>, val outside: Boolean) {
        val look = Look(s, true)
        val words = look.text(name, 14f, 0xFFFFFFFF.toInt()).apply { maxLines = 2; ellipsize = TextUtils.TruncateAt.END }
        val view = LinearLayout(s).apply {
            gravity = Gravity.CENTER_VERTICAL; background = look.box(0xF2202326.toInt(), 16); setPadding(look.dp(14), look.dp(6), look.dp(6), look.dp(6))
            addView(words, LinearLayout.LayoutParams(0, WRAP_CONTENT, 1f))
            for ((label, act) in buttons) addView(look.button(label, false, act).apply { background = look.press(look.box(0xFF3A3F44.toInt(), 12)); textSize = 14f; setPadding(look.dp(12), 0, look.dp(12), 0) }, LinearLayout.LayoutParams(WRAP_CONTENT, look.dp(44)).apply { marginStart = look.dp(6) })
            setOnTouchListener { _, e ->
                if (e.actionMasked == MotionEvent.ACTION_OUTSIDE) {
                    s.teacher?.touchedOutside()
                    // Since Android 10 the phone also reports the presses that this app makes itself. Those come from no device.
                    if ((Build.VERSION.SDK_INT < 29 || e.deviceId != 0) && outside && asking == 0 && SystemClock.uptimeMillis() > s.ownTouch + 350) Engine.touched()
                }
                false
            }
        }
        var top = Store.prefs.barAtTop
        val p = window(MATCH_PARENT, WRAP_CONTENT, PLAIN or LayoutParams.FLAG_WATCH_OUTSIDE_TOUCH or LayoutParams.FLAG_KEEP_SCREEN_ON).apply { horizontalMargin = 0.02f; windowAnimations = 0; title = "Phone Agent strip" }
        fun place() { p.gravity = if (top) Gravity.TOP else Gravity.BOTTOM; p.y = look.dp(6) }
        /** When it covers something, drag it away by its words, or tap them to send it to the other side. */
        init {
            place(); words.setOnClickListener { top = !top; place(); update(s, view, p) }
            var from = 0f; var was = 0; var dragged = false
            words.setOnTouchListener { v, e ->
                when (e.actionMasked) {
                    MotionEvent.ACTION_DOWN -> { from = e.rawY; was = p.y; dragged = false }
                    MotionEvent.ACTION_MOVE -> { val by = e.rawY - from; if (abs(by) > look.dp(10)) dragged = true; if (dragged) { p.y = (was + if (top) by.toInt() else -by.toInt()).coerceIn(0, (s.size().y * 0.8).toInt()); update(s, view, p) } }
                    MotionEvent.ACTION_UP -> if (!dragged) v.performClick()
                }
                true
            }
        }
        /** Lets the phone go to sleep while a question waits for a long time. */
        fun awake(on: Boolean) { p.flags = if (on) p.flags or LayoutParams.FLAG_KEEP_SCREEN_ON else p.flags and LayoutParams.FLAG_KEEP_SCREEN_ON.inv(); update(s, view, p) }
    }

    /** [outside]: a touch anywhere else pauses the job. */
    fun bar(s: AgentService, name: String, vararg buttons: Pair<String, () -> Unit>, outside: Boolean = true) { ui.post { for (c in cards.toList()) c(); cards.clear(); strip?.let { remove(it.s, it.view) }; strip = Strip(s, name, buttons, outside).also { add(s, it.view, it.p) } } }
    fun say(text: String) { ui.post { strip?.let { it.words.text = text.ifEmpty { it.name } } } }
    fun hide() { ui.post { strip?.let { remove(it.s, it.view) }; strip = null } }

    /** Moves the strip to the other side when it covers the place to tap. */
    fun makeWay(y: Float) {
        val b = strip ?: return; val at = IntArray(2); b.view.getLocationOnScreen(at)
        if (y < at[1] - 20 || y > at[1] + b.view.height + 20) return
        val moved = CountDownLatch(1)
        ui.post { b.top = !b.top; b.place(); update(b.s, b.view, b.p); ui.postDelayed({ moved.countDown() }, 160) }
        moved.await(1, TimeUnit.SECONDS)
    }

    /** Hides the strip for a moment, so it is not in a picture. */
    fun <T> unseen(f: () -> T): T {
        fun look(a: Float) { val d = CountDownLatch(1); ui.post { strip?.view?.alpha = a; ui.postDelayed({ d.countDown() }, 120) }; d.await(1, TimeUnit.SECONDS) }
        look(0f); try { return f() } finally { look(1f) }
    }

    /** A question with buttons. The app behind it stays usable and is not dimmed: Android 16 drops touches that go through a dimmed layer. [answer] gets the number of the button, or -1 with the typed text. Runs on the main thread. */
    private fun card(s: AgentService, title: String, text: String, choices: List<String>, input: Boolean, answer: (Int, String?) -> Unit): () -> Unit {
        val l = Look(s); var open = true; lateinit var view: View
        fun close() { if (open) { open = false; asking--; remove(s, view); strip?.awake(true); if (input) s.keyboard(false) } }
        val box = if (input) l.field("Your answer", lines = 2) else null
        val body = l.column(12, l.text(title, 19f, bold = true), if (text == "") null else ScrollView(s).apply { addView(l.text(text, 16f)) }, box)
        if (text != "") { val t = body.getChildAt(1); val most = (s.size().y * 0.38).toInt(); t.measure(View.MeasureSpec.makeMeasureSpec(s.size().x - l.dp(64), View.MeasureSpec.EXACTLY), View.MeasureSpec.makeMeasureSpec(0, View.MeasureSpec.UNSPECIFIED)); if (t.measuredHeight > most) t.layoutParams.height = most }
        for ((i, c) in choices.withIndex()) with(l) { body.put(button(c, i == 0) { val typed = box?.text?.toString()?.trim(); close(); answer(i, typed) }, if (i == 0) 16 else 8) }
        body.background = l.box(l.card, 22, l.line); body.setPadding(l.dp(20), l.dp(18), l.dp(20), l.dp(18)); body.elevation = l.dp(8).toFloat()
        view = body
        val p = window(MATCH_PARENT, WRAP_CONTENT, if (input) LayoutParams.FLAG_NOT_TOUCH_MODAL else PLAIN).apply { horizontalMargin = 0.03f; gravity = if (input) Gravity.TOP else Gravity.BOTTOM; y = l.dp(if (input) 72 else 16); this.title = "Phone Agent question"; if (input) softInputMode = LayoutParams.SOFT_INPUT_STATE_ALWAYS_VISIBLE }
        asking++
        if (input) s.keyboard(true)
        if (!add(s, view, p)) { open = false; asking--; answer(-1, null) } else { App.buzz(s); ui.postDelayed({ if (open) strip?.awake(false) }, 120_000) }
        return ::close
    }

    /** Shows a question without waiting for the answer. Gives back a way to take it away again. */
    fun show(s: AgentService, title: String, text: String, vararg choices: String, answer: (Int) -> Unit): () -> Unit {
        var close: (() -> Unit)? = null
        ui.post { close = card(s, title, text, choices.toList(), false) { i, _ -> answer(i) }.also { cards.add(it) } }
        return { ui.post { close?.invoke() } }
    }

    /** Shows a question and waits. Call it from a job. */
    fun ask(title: String, text: String, vararg choices: String): Int = wait(title, text, choices.toList(), false).first
    fun yes(title: String, text: String, yes: String = "Yes", no: String = "No") = ask(title, text, yes, no) == 0
    /** Null when the owner did not want to answer. */
    fun askText(title: String, text: String): String? = wait(title, text, listOf("OK", "Cancel"), true).let { (i, t) -> t.takeIf { i == 0 } }

    private fun wait(title: String, text: String, choices: List<String>, input: Boolean): Pair<Int, String?> {
        val s = AgentService.me ?: throw Stuck("Phone Agent is switched off in the accessibility settings.")
        val got = LinkedBlockingQueue<Pair<Int, String?>>(); var close: (() -> Unit)? = null
        ui.post { close = card(s, title, text, choices, input) { i, t -> got.offer(i to t) } }
        try { return got.take() } finally { ui.post { close?.invoke() } }
    }
}
