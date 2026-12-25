package app.phoneagent

import android.accessibilityservice.AccessibilityService
import android.accessibilityservice.AccessibilityServiceInfo
import android.accessibilityservice.GestureDescription
import android.annotation.SuppressLint
import android.content.BroadcastReceiver
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.graphics.Path
import android.graphics.Point
import android.os.Build
import android.os.Bundle
import android.os.SystemClock
import android.view.KeyEvent
import android.view.WindowManager
import android.view.accessibility.AccessibilityEvent
import android.view.accessibility.AccessibilityNodeInfo
import android.view.accessibility.AccessibilityWindowInfo
import android.view.accessibility.AccessibilityNodeInfo.AccessibilityAction
import androidx.annotation.RequiresApi
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

/** The app's eyes and hands. Android starts it when the owner switches it on in the accessibility settings. */
class AgentService : AccessibilityService() {
    companion object { @SuppressLint("StaticFieldLeak") @Volatile var me: AgentService? = null; private set }

    /** When something on the screen last changed. */
    @Volatile var lastChange = 0L
    /** When this app last touched the screen itself. */
    @Volatile var ownTouch = 0L
    /** The phone took this app's last touch back, so nothing was tapped. */
    @Volatile var cancelled = false
    @Volatile var teacher: Teacher? = null
    /** Only the tests set this, to see what other apps report. */
    @Volatile var spy: ((AccessibilityEvent) -> Unit)? = null
    private val unlocked = object : BroadcastReceiver() { override fun onReceive(c: Context, i: Intent) = Hub.unlocked() }

    override fun onServiceConnected() {
        me = this; tune()
        val f = IntentFilter(Intent.ACTION_USER_PRESENT)
        if (Build.VERSION.SDK_INT >= 33) registerReceiver(unlocked, f, RECEIVER_NOT_EXPORTED) else @SuppressLint("UnspecifiedRegisterReceiverFlag") registerReceiver(unlocked, f)
        Hub.connected()
    }

    override fun onUnbind(intent: Intent?): Boolean {
        me = null; teacher?.cancel(); Engine.stop()
        try { unregisterReceiver(unlocked) } catch (e: IllegalArgumentException) { }
        Engine.changed()
        return super.onUnbind(intent)
    }

    override fun onInterrupt() {}

    @Volatile private var users = 0
    /** When each window last told about a press or a change. */
    private val heard = java.util.concurrent.ConcurrentHashMap<Int, Long>()
    /** When something last lay over a place to tap. */
    @Volatile private var covered = 0L
    /** Follows what happens on the screen. Only needed while a job runs or is being shown. */
    @Synchronized fun alert(on: Boolean) { users = maxOf(0, users + if (on) 1 else -1); tune() }

    /**
     * Chrome looks only once which changes a service wants to hear about, so that list never changes. What changes is whose:
     * outside of jobs only this app's own, which saves battery the rest of the day. Setting it also forgets what was read before.
     */
    @Synchronized fun tune() {
        val i = serviceInfo ?: return
        // Android 11 never forgets a list it was given once.
        if (Build.VERSION.SDK_INT >= 31) i.packageNames = if (users > 0) null else arrayOf(packageName)
        val keys = AccessibilityServiceInfo.FLAG_REQUEST_FILTER_KEY_EVENTS
        i.flags = if (users > 0 && Store.prefs.volumeStops) i.flags or keys else i.flags and keys.inv()
        serviceInfo = i
    }

    override fun onAccessibilityEvent(e: AccessibilityEvent) {
        if (users == 0) return
        spy?.invoke(e)
        // By window and not by app: what pops up counts as the app that sent it.
        if (e.eventType != AccessibilityEvent.TYPE_WINDOWS_CHANGED) { if (heard.size > 300) heard.clear(); heard[e.windowId] = SystemClock.uptimeMillis() }
        when (e.eventType) {
            AccessibilityEvent.TYPE_WINDOW_CONTENT_CHANGED, AccessibilityEvent.TYPE_WINDOWS_CHANGED, AccessibilityEvent.TYPE_WINDOW_STATE_CHANGED, AccessibilityEvent.TYPE_VIEW_SCROLLED -> if (e.packageName != packageName || PracticeActivity.open) lastChange = SystemClock.uptimeMillis()
        }
        teacher?.event(e)
    }

    /** A volume key stops everything at once. */
    override fun onKeyEvent(e: KeyEvent): Boolean {
        if (!Engine.busy || !Store.prefs.volumeStops || e.keyCode != KeyEvent.KEYCODE_VOLUME_DOWN && e.keyCode != KeyEvent.KEYCODE_VOLUME_UP) return false
        if (e.action == KeyEvent.ACTION_DOWN) Engine.stop()
        return true
    }

    /** Waits until the screen has been still for a moment. */
    fun settle(most: Long, still: Long = 250) { val end = SystemClock.uptimeMillis() + most; while (SystemClock.uptimeMillis() < end && SystemClock.uptimeMillis() - lastChange < still) Thread.sleep(40) }

    @Suppress("DEPRECATION")
    fun size(): Point {
        val wm = getSystemService(Context.WINDOW_SERVICE) as WindowManager
        return if (Build.VERSION.SDK_INT >= 30) wm.maximumWindowMetrics.bounds.let { Point(it.width(), it.height()) } else Point().also { wm.defaultDisplay.getRealSize(it) }
    }

    /** Keeps the keyboard down during a job, so it does not cover anything. */
    fun keyboard(show: Boolean) { if (Build.VERSION.SDK_INT >= 24) try { softKeyboardController.showMode = if (show) SHOW_MODE_AUTO else SHOW_MODE_HIDDEN } catch (e: RuntimeException) { } }

    // ---- touching ----

    fun finger(path: Path, ms: Long): Boolean = Build.VERSION.SDK_INT >= 24 && Finger.draw(this, path, ms)
    fun tapAt(x: Float, y: Float, hold: Boolean = false): Boolean {
        Overlay.makeWay(y)
        for (i in 0..2) {
            if (finger(Path().apply { moveTo(x, y) }, if (hold) 900 else 60)) return true
            // Nothing was tapped, so try once more, unless the owner is using the phone and things may have moved.
            if (cancelled) Thread.sleep(200)
            if (!cancelled || Engine.resting) break
        }
        return false
    }

    /** Waits until nothing lies over the place to tap. A message that pops up there would get the tap. False when it was free at once. */
    fun makeRoom(x: Int, y: Int, window: Int, what: String): Boolean {
        val from = SystemClock.uptimeMillis(); val was = Engine.status; var waited = false
        while (Screen.above(this, x, y, window) != null) {
            covered = SystemClock.uptimeMillis()
            val said = Screen.crash(this)
            if (said != null) Store.log("I closed a message that was in the way: $said")
            else if (SystemClock.uptimeMillis() - from > 30_000) throw Stuck("Something lies over $what. Move it away, then tap \"Try again\".")
            if (!waited) { waited = true; Engine.status("Waiting until a message has gone") }
            Engine.sleep(300)
        }
        // While it slides away, it still takes taps.
        if (waited) { Engine.sleep(600); Engine.status(was); Store.log("I waited until a message no longer covered $what") }
        return waited
    }

    /**
     * Whether a message that popped up at that very moment took the tap away. Android tells about it a little late, so this looks after the tap.
     * It counts only when the window showed no press and no change at all since [at] and nothing else opened, so nothing is done twice.
     * [front]: the window that was in front before.
     */
    fun taken(x: Int, y: Int, window: Int, front: Int?, at: Long, what: String, spot: Boolean = false): Boolean {
        fun noticed() = (heard[window] ?: 0L) >= at
        fun left() = inFront().let { it != null && it != front }
        val end = SystemClock.uptimeMillis() + if (spot) 500 else 1000
        while (true) {
            if (noticed()) return false
            val over = Screen.above(this, x, y, window)
            if (over != null && !(over.type == AccessibilityWindowInfo.TYPE_APPLICATION && over.isActive)) break
            if (left()) return false
            // Or a message that was just sliding away.
            if (SystemClock.uptimeMillis() > end) { if (spot || at - covered > 2500) return false; break }
            Engine.sleep(80)
        }
        covered = 0L; makeRoom(x, y, window, what); Engine.sleep(300)
        return !noticed() && !left()
    }
    fun inFront(): Int? = Screen.alone { rootInActiveWindow?.windowId }

    /** [sure]: checks after a wait that it is still the right one. */
    fun press(n: Node, hold: Boolean = false, sure: () -> Unit = {}) {
        // Some pages use a button again for something else.
        if (!n.info.renew() || n.text != "" && !n.editable && !n.picker && !Next.same(listOf(n.text), listOf(clean(n.info.text)))) throw Gone("\"${short(n.name, 50)}\"")
        if (!n.info.isEnabled) throw Stuck("\"${short(n.name, 50)}\" is greyed out.")
        val action = if (hold) AccessibilityAction.ACTION_LONG_CLICK else AccessibilityAction.ACTION_CLICK
        if (!Store.prefs.fingerTaps || Build.VERSION.SDK_INT < 24) {
            // What a finger would press: the thing itself, or the button or row around it.
            var a: Node? = n
            for (i in 0..6) {
                val c = a ?: break
                if ((if (hold) c.info.isLongClickable else c.info.isClickable) || c.info.actionList.contains(action)) { if (c.info.performAction(action.id)) return; break }
                a = c.up
            }
        }
        val b = android.graphics.Rect().also { n.info.getBoundsInScreen(it) }; val was = android.graphics.Rect(); val z = size()
        while (true) {
            fun away() = b.centerX() !in 0 until z.x || b.centerY() !in 0 until z.y
            // Wait until it stops moving, or the tap lands beside it. While an app slides into view, its buttons may even be off the screen.
            for (i in 0..15) { was.set(b); Thread.sleep(80); if (!n.info.renew()) throw Gone("\"${short(n.name, 50)}\""); n.info.getBoundsInScreen(b); if (was == b && !away()) break }
            if (b.isEmpty) throw Stuck("I could not tap \"${short(n.name, 50)}\".")
            if (away()) throw Gone("\"${short(n.name, 50)}\"")
            val x = b.centerX(); val y = b.centerY(); val window = n.info.windowId; val what = "\"${short(n.name, 50)}\""
            if (!makeRoom(x, y, window, what)) {
                val front = inFront(); val at = SystemClock.uptimeMillis()
                if (!tapAt(b.exactCenterX(), b.exactCenterY(), hold)) throw if (cancelled) Refused(what) else Stuck("I could not tap $what.")
                if (!taken(x, y, window, front, at, what)) return
                Store.log("A message took my tap on $what, so I tap it again")
            }
            sure()
        }
    }

    /** Puts text into a box, replacing what it holds. */
    fun write(n: Node, text: String) {
        if (!n.info.renew()) throw Gone("\"${short(n.name, 50)}\"")
        if (!n.info.isFocused) { n.info.performAction(AccessibilityNodeInfo.ACTION_CLICK); Thread.sleep(120); n.info.renew() }
        if (!n.info.isFocused) n.info.performAction(AccessibilityNodeInfo.ACTION_FOCUS)
        Thread.sleep(120); n.info.renew()
        if (n.info.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, Bundle().apply { putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, text) })) return
        // A few boxes only take text that is pasted.
        val end = n.info.text?.length ?: 0
        if (end > 0) n.info.performAction(AccessibilityNodeInfo.ACTION_SET_SELECTION, Bundle().apply { putInt(AccessibilityNodeInfo.ACTION_ARGUMENT_SELECTION_START_INT, 0); putInt(AccessibilityNodeInfo.ACTION_ARGUMENT_SELECTION_END_INT, end) })
        val put = CountDownLatch(1)
        Overlay.ui.post { (getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager).setPrimaryClip(ClipData.newPlainText("", text)); put.countDown() }
        put.await(2, TimeUnit.SECONDS)
        if (!n.info.performAction(AccessibilityNodeInfo.ACTION_PASTE)) throw Stuck("I could not type into \"${short(n.name, 50)}\".")
    }

    /** Presses the keyboard's Enter, Search or Go key for the box that has the cursor. */
    fun enter(): Boolean {
        val box = Screen.alone { findFocus(AccessibilityNodeInfo.FOCUS_INPUT) } ?: return false
        if (Build.VERSION.SDK_INT >= 30 && box.performAction(AccessibilityAction.ACTION_IME_ENTER.id)) return true
        // Before Android 11 there is no such command, so press the key on the keyboard itself.
        keyboard(true)
        if (!box.performAction(AccessibilityNodeInfo.ACTION_CLICK)) box.performAction(AccessibilityNodeInfo.ACTION_FOCUS)
        for (i in 0 until 15) {
            Thread.sleep(200)
            val keys = Screen.alone { windows.firstOrNull { it.type == android.view.accessibility.AccessibilityWindowInfo.TYPE_INPUT_METHOD }?.root?.let { Screen.read(it) } } ?: continue
            val k = keys.all.lastOrNull { it.name.matches(Regex("(?i)(enter|search|go|send|done|next|return)( key)?")) && it.seen } ?: continue
            val ok = tapAt(k.box.exactCenterX(), k.box.exactCenterY()) || k.info.performAction(AccessibilityNodeInfo.ACTION_CLICK)
            Thread.sleep(200); keyboard(false)
            return ok
        }
        // The Enter key of most keyboards is in the bottom right corner.
        val r = Screen.keyboard(this); val ok = r != null && tapAt(r.right - r.width() * 0.07f, r.bottom - r.height() * 0.12f)
        Thread.sleep(200); keyboard(false)
        return ok
    }

    /** A phone that is busy opening an app may lose the first press. */
    private fun goHome(): Boolean {
        val home = Launcher.home(this)
        for (i in 0..2) {
            if (!performGlobalAction(GLOBAL_ACTION_HOME)) return false
            if (home == "" || home == "android") return true
            val end = SystemClock.uptimeMillis() + 2500
            while (SystemClock.uptimeMillis() < end) { Thread.sleep(100); if (Screen.frontApp(this) == home) return true }
        }
        return true
    }

    fun key(name: String): Boolean = when (name.trim().lowercase()) {
        "back" -> performGlobalAction(GLOBAL_ACTION_BACK)
        "home" -> goHome()
        "recent", "recents", "recent apps" -> performGlobalAction(GLOBAL_ACTION_RECENTS)
        "notifications" -> performGlobalAction(GLOBAL_ACTION_NOTIFICATIONS)
        "enter", "search", "go", "done" -> enter()
        else -> throw Stuck("I do not know the key \"$name\". Use Back, Home, Recent apps, Notifications or Enter.")
    }
}

@RequiresApi(24)
private object Finger {
    fun draw(s: AgentService, path: Path, ms: Long): Boolean {
        val done = CountDownLatch(1); var ok = false
        val g = GestureDescription.Builder().addStroke(GestureDescription.StrokeDescription(path, 0, ms)).build()
        s.ownTouch = SystemClock.uptimeMillis() + ms; s.cancelled = false
        val sent = s.dispatchGesture(g, object : AccessibilityService.GestureResultCallback() {
            override fun onCompleted(d: GestureDescription?) { ok = true; done.countDown() }
            override fun onCancelled(d: GestureDescription?) { s.cancelled = true; done.countDown() }
        }, null)
        if (sent) done.await(ms + 3000, TimeUnit.MILLISECONDS) else s.cancelled = true
        s.ownTouch = SystemClock.uptimeMillis()
        return ok
    }
}
