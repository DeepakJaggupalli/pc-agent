package app.phoneagent

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Path
import android.graphics.PointF
import android.os.Build
import android.os.Handler
import android.os.HandlerThread
import android.os.SystemClock
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup.LayoutParams.MATCH_PARENT
import android.view.WindowManager.LayoutParams
import android.view.accessibility.AccessibilityEvent
import android.view.accessibility.AccessibilityNodeInfo
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlin.math.abs
import kotlin.math.hypot

/**
 * Watches the owner do a job once. A clear sheet over the screen feels each touch first, notes what is under it, and passes it on.
 * [done] gets the steps, or null when it was cancelled.
 */
class Teacher(private val s: AgentService, private val name: String, private val done: (List<Step>?) -> Unit) {
    private val steps = ArrayList<Step>()
    private val thread = HandlerThread("watching").apply { start() }
    private val work = Handler(thread.looper)
    private val sheet = Sheet(s)
    private val p = Overlay.window(MATCH_PARENT, MATCH_PARENT, LayoutParams.FLAG_NOT_FOCUSABLE or LayoutParams.FLAG_NOT_TOUCH_MODAL or LayoutParams.FLAG_LAYOUT_IN_SCREEN or LayoutParams.FLAG_LAYOUT_NO_LIMITS).apply {
        gravity = Gravity.TOP; title = "Phone Agent sheet"
        if (Build.VERSION.SDK_INT >= 30) { fitInsetsTypes = 0; layoutInDisplayCutoutMode = LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_ALWAYS } else if (Build.VERSION.SDK_INT >= 28) layoutInDisplayCutoutMode = LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES
    }

    /** A box being typed in. */
    private class Box(val node: AccessibilityNodeInfo, val step: Step)
    @Volatile private var box: Box? = null
    /** The box that was tapped last, described before anything was typed. */
    private class Tapped(val node: AccessibilityNodeInfo, val target: Target, val held: String)
    private var tapped: Tapped? = null
    @Volatile private var tapAt = 0L
    @Volatile private var tapWasBox = false
    @Volatile private var over = false
    // Our own copy of a touch, on its way to the app below.
    @Volatile private var passing = false
    @Volatile private var caught = false
    /** The screen the owner's finger touches. Touches made by this app come from no real device. */
    @Volatile private var device = -9
    private var keys = false
    /** Takes the question away that is on the screen. */
    @Volatile private var question: (() -> Unit)? = null

    fun start() {
        s.teacher = this; s.alert(true)
        Overlay.ui.post {
            if (!Overlay.add(s, sheet, p)) { cancel(); return@post }
            Overlay.bar(s, "Do it once, for one item. Drag me if I'm in the way.", "Undo" to { work.post { undo() } }, "Done" to { finish() }, "Cancel" to { cancel() }, outside = false)
            fit()
        }
    }

    private fun end(result: List<Step>?) {
        if (over) return
        over = true; s.teacher = null; s.alert(false); question?.invoke()
        Overlay.remove(s, sheet); Overlay.hide(); thread.quitSafely()
        done(result)
    }
    fun cancel() { Overlay.ui.post { end(null) } }
    fun finish() { work.post { closeBox(); val all = ArrayList(steps); Overlay.ui.post { end(all) } } }

    private fun tell() { Overlay.say(if (steps.isEmpty()) "Showing \"$name\"" else "${steps.size} step${if (steps.size == 1) "" else "s"}. ${steps.last().describe()}") }
    private fun undo() { box = null; tapped = null; steps.removeLastOrNull(); tell() }
    private fun add(st: Step) {
        // Going to the home screen first is not needed to open an app.
        if (st.kind == Kind.OPEN) while (steps.lastOrNull()?.let { it.kind == Kind.KEY && it.text in setOf("Home", "Recent apps") } == true) steps.removeAt(steps.size - 1)
        steps.add(st); tell()
    }

    // ---- touches ----

    @SuppressLint("ViewConstructor", "ClickableViewAccessibility")
    private inner class Sheet(c: Context) : View(c) {
        private val points = ArrayList<PointF>()
        private var own = false
        override fun onTouchEvent(e: MotionEvent): Boolean {
            // A touch belongs to the one who began it, this app or the owner. On a slow phone its end may come late.
            if (e.actionMasked == MotionEvent.ACTION_DOWN) { own = passing || e.deviceId <= 0 && e.deviceId != device && SystemClock.uptimeMillis() - s.ownTouch < 3000; if (own) caught = true }
            if (own) return true
            device = e.deviceId
            when (e.actionMasked) {
                MotionEvent.ACTION_DOWN -> { points.clear(); points.add(PointF(e.rawX, e.rawY)) }
                MotionEvent.ACTION_MOVE -> { val dx = e.rawX - e.x; val dy = e.rawY - e.y; for (h in 0 until e.historySize) points.add(PointF(e.getHistoricalX(h) + dx, e.getHistoricalY(h) + dy)); points.add(PointF(e.rawX, e.rawY)) }
                MotionEvent.ACTION_UP -> { points.add(PointF(e.rawX, e.rawY)); val p = ArrayList(points); val ms = e.eventTime - e.downTime; work.post { touched(p, ms) } }
                MotionEvent.ACTION_CANCEL -> { val p = ArrayList(points); work.post { swipedAway(p) } }
            }
            return true
        }
    }

    private fun touched(p: List<PointF>, ms: Long) {
        if (over) return
        // The owner carries on, so the question about Enter is answered.
        question?.invoke(); question = null
        val a = p[0]; val slop = 12 * s.resources.displayMetrics.density
        val moved = p.any { hypot(it.x - a.x, it.y - a.y) > slop }
        try { if (!moved) note(a, ms) } catch (e: RuntimeException) { Store.log("While watching: ${e.message}") }
        pass(p, ms, moved)
    }

    /** The phone's own swipe for Back or Home took the touch over. */
    private fun swipedAway(p: List<PointF>) {
        val a = p.firstOrNull() ?: return; val b = p.last(); val z = s.size(); val side = 48 * s.resources.displayMetrics.density
        if ((a.x < side || a.x > z.x - side) && abs(b.x - a.x) >= abs(b.y - a.y)) { closeBox(); add(Step(Kind.KEY).apply { text = "Back" }); tapAt = SystemClock.uptimeMillis() }
        else if (a.y > z.y - side) { closeBox(); add(Step(Kind.KEY).apply { text = "Home" }); tapAt = SystemClock.uptimeMillis() }
    }

    private val bars = mapOf("back" to "Back", "home" to "Home", "home_button" to "Home", "recent_apps" to "Recent apps")

    private fun note(a: PointF, ms: Long) {
        closeBox()
        val t = Screen.at(s, a.x.toInt(), a.y.toInt())
        val node = Screen.lastHit
        tapAt = SystemClock.uptimeMillis(); tapWasBox = t?.editable == true; tapped = null
        // "Messages has stopped" and the like is not part of the job.
        if (Screen.blocked) return
        val z = s.size()
        if (t == null) { add(Step(Kind.TAP).apply { target = Target().apply { app = Screen.frontApp(s); spot = true; x = a.x / z.x; y = a.y / z.y } }); return }
        if (t.app == "com.android.systemui") { bars[t.id]?.let { k -> add(Step(Kind.KEY).apply { text = k }); return } }
        if (t.app == Launcher.home(s) && t.name != "") {
            val app = Launcher.find(s, t.name)
            if (app != null) { add(Step(Kind.OPEN).apply { text = app.name }); return }
        }
        if (t.editable && node != null) {
            tapped = Tapped(node.info, t, node.value(t.name))
            // Tapped once more, because nothing happened the first time or to move the cursor.
            if (steps.lastOrNull()?.let { it.kind == Kind.TAP && it.target?.sameControl(t) == true } == true) steps.removeAt(steps.size - 1)
        }
        add(Step(if (ms >= 500) Kind.HOLD else Kind.TAP).apply { target = t })
    }

    private fun pass(p: List<PointF>, ms: Long, moved: Boolean) {
        if (Build.VERSION.SDK_INT < 24) { passOld(p, moved); return }
        val path = Path().apply { moveTo(p[0].x.coerceAtLeast(0f), p[0].y.coerceAtLeast(0f)); if (moved) for (q in p.drop(1)) lineTo(q.x.coerceAtLeast(0f), q.y.coerceAtLeast(0f)) }
        var wait = 50L
        for (i in 0..4) {
            open(true); Thread.sleep(wait)
            caught = false; passing = true
            s.finger(path, ms.coerceIn(50, 20_000))
            onScreen { }; Thread.sleep(30); onScreen { } // the sheet may hear about it a moment later
            passing = false
            if (!caught && (moved || !s.cancelled)) break
            wait += 80
        }
        if (!moved && s.cancelled) aside("I could not pass that on. Tap it once more.") else open(false)
    }

    /** Lets touches through to the app below. */
    private fun open(yes: Boolean) {
        val f = if (yes) p.flags or LayoutParams.FLAG_NOT_TOUCHABLE else p.flags and LayoutParams.FLAG_NOT_TOUCHABLE.inv()
        onScreen { if (!over) { p.flags = f; Overlay.update(s, sheet, p) } }
    }
    /** Does something on the main thread and waits for it. */
    private fun onScreen(f: () -> Unit) { val d = CountDownLatch(1); Overlay.ui.post { f(); d.countDown() }; d.await(1, TimeUnit.SECONDS) }

    /** Before Android 7 an app cannot draw touches, so press or scroll the control itself. */
    private fun passOld(p: List<PointF>, moved: Boolean) {
        val a = p[0]; val b = p.last()
        if (moved) {
            val w = Screen.windows(s).firstOrNull { it.box.contains(a.x.toInt(), a.y.toInt()) } ?: return
            val n = w.all.lastOrNull { it.seen && it.info.isScrollable && it.box.contains(a.x.toInt(), a.y.toInt()) } ?: return
            val on = if (abs(b.y - a.y) > abs(b.x - a.x)) b.y < a.y else b.x < a.x
            n.info.performAction(if (on) AccessibilityNodeInfo.ACTION_SCROLL_FORWARD else AccessibilityNodeInfo.ACTION_SCROLL_BACKWARD)
            return
        }
        if (Screen.blocked) { Screen.lastHit?.takeIf { Screen.isCrash(it.win) }?.info?.performAction(AccessibilityNodeInfo.ACTION_CLICK); return }
        val last = steps.lastOrNull() ?: return
        if (last.kind == Kind.KEY) { s.key(last.text); return }
        val n = Screen.lastHit ?: return
        // Android 5.0 refuses this for the choices of a drop-down.
        try { s.press(n, last.kind == Kind.HOLD) } catch (e: RuntimeException) { aside("I could not pass that on. Tap it once more."); return }
        if (!n.editable) return
        // A box on a web page gets the cursor this way, but only a real finger brings up the keyboard.
        Thread.sleep(150); if (n.info.renew() && !n.info.isFocused) n.info.performAction(AccessibilityNodeInfo.ACTION_FOCUS)
        Thread.sleep(550); if (over || Screen.keyboard(s) != null) return
        aside("Tap the box again, then type.")
    }
    /** The sheet is out of the way for one tap. */
    @Volatile private var lifted = false
    private val down = Runnable { lower() }
    private fun aside(text: String) { lifted = true; open(true); Overlay.say(text); work.removeCallbacks(down); work.postDelayed(down, 6000) }
    private fun lower() { if (lifted) { lifted = false; open(false); if (!over) tell() } }
    /** The owner touched the screen beside the strip. */
    fun touchedOutside() { if (lifted) work.postDelayed(down, 400) }

    // ---- typing ----

    fun event(e: AccessibilityEvent) {
        if (over) return
        when (e.eventType) {
            AccessibilityEvent.TYPE_WINDOWS_CHANGED, AccessibilityEvent.TYPE_WINDOW_STATE_CHANGED -> fit()
            AccessibilityEvent.TYPE_VIEW_TEXT_CHANGED -> {
                if (e.packageName == s.packageName && !PracticeActivity.open) return
                // On Android 5 only one thread may read the screen. This one has to answer for the practice page meanwhile, so the other one does it.
                val later = if (Build.VERSION.SDK_INT > 22) null else AccessibilityEvent.obtain(e)
                val now = if (later == null) e.source ?: return else null
                val before = e.beforeText?.length ?: -1; val masked = e.isPassword
                val empty = before >= 0 && before - e.removedCount + e.addedCount == 0
                val text = if (masked || empty) "" else e.text.joinToString("") { it?.toString().orEmpty() }
                val atOnce = empty && before > 1; val at = SystemClock.uptimeMillis()
                work.post {
                    try {
                        val n = now ?: Screen.alone { later?.source } ?: return@post
                        val secret = masked || n.isPassword
                        typed(n, if (secret) "" else text, secret, atOnce, at)
                    } catch (x: RuntimeException) { Store.log("While watching: ${x.message}") }
                }
            }
        }
    }

    private fun typed(n: AccessibilityNodeInfo, text: String, secret: Boolean, atOnce: Boolean, at: Long) {
        if (over) return
        lower()
        // Right after a tap on something else, the app fills or clears its boxes by itself.
        if (at - tapAt < 900 && !tapWasBox) return
        val t = tapped?.takeIf { it.node == n }?.target
        if (secret) {
            val last = steps.lastOrNull()
            if (last?.kind == Kind.ASK_ME) return
            if (last != null && last.kind == Kind.TAP && last.target === t) steps.removeAt(steps.size - 1)
            add(Step(Kind.ASK_ME).apply { this.text = "Type the password, then press Continue." })
            return
        }
        val b = box
        if (b != null && b.node == n) {
            // The whole text went away at once without a tap: the owner pressed Enter, and the app took it.
            if (atOnce && b.step.text.length > 1) { b.step.holds = true; box = null; add(Step(Kind.KEY).apply { this.text = "Enter"; target = b.step.target?.copy() }); return }
            b.step.text = text; tell()
            return
        }
        if (text == "") return
        val target = t ?: Screen.windows(s).firstNotNullOfOrNull { w -> w.all.firstOrNull { it.info == n }?.let { Screen.describe(w, it) } } ?: return
        val last = steps.lastOrNull()
        if (last != null && last.kind == Kind.TAP && last.target?.sameControl(target) == true) steps.removeAt(steps.size - 1)
        // Back in the box that was just typed in: carry on with it.
        val again = steps.lastOrNull()?.takeIf { it.kind == Kind.TYPE && it.target?.sameControl(target) == true }
        if (again != null) { again.text = text; box = Box(n, again); tell(); return }
        val st = Step(Kind.TYPE).apply { this.target = target; this.text = text }
        box = Box(n, st); add(st)
    }

    /** The owner goes on to something else: look whether the box still shows what was typed. */
    private fun closeBox() {
        val b = box; box = null
        if (b == null) { unreported(); return }
        tapped = null
        if (b.step.text == "") { steps.remove(b.step); return }
        b.step.holds = b.node.renew() && Runner.shows(Node(b.node, null).text, b.step.text)
    }

    /** Some apps do not report typing. Then the box itself tells it, once the owner goes on. */
    private fun unreported() {
        val t = tapped ?: return; tapped = null
        if (!t.node.renew()) return
        val now = Node(t.node, null).value(t.target.name)
        if (!t.node.isPassword && (now == "" || now == t.held)) return
        if (t.node.isPassword && t.node.text.isNullOrEmpty()) return
        tapped = t; typed(t.node, now, t.node.isPassword, false, SystemClock.uptimeMillis()); tapped = null
        box?.let { it.step.holds = true }; box = null
    }

    /** Keeps the sheet off the keyboard, so typing works as usual. */
    private fun fit() {
        val k = Screen.keyboard(s); val h = k?.top ?: MATCH_PARENT
        if (p.height != h) { p.height = h; Overlay.update(s, sheet, p) }
        val was = keys; keys = k != null
        if (keys && lifted) work.post(::lower)
        if (was && !keys) work.postDelayed({
            if (over) return@postDelayed
            if (box == null && SystemClock.uptimeMillis() - tapAt > 900) { val t = tapped; unreported(); if (t != null) steps.lastOrNull()?.takeIf { it.kind == Kind.TYPE && it.target === t.target }?.let { box = Box(t.node, it) } }
            val b = box
            // The keyboard went away although nothing else was tapped.
            if (!over && b != null && SystemClock.uptimeMillis() - tapAt > 900 && steps.lastOrNull() === b.step && !Screen.crashed(s))
                question = Overlay.show(s, "Did you press Enter?", "The keyboard closed. Did you press its Enter, Search or Go key?", "Yes", "No") { if (it == 0) work.post { closeBox(); b.step.holds = true; add(Step(Kind.KEY).apply { text = "Enter"; target = b.step.target?.copy() }) } }
        }, 500)
    }
}
