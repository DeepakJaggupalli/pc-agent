package app.phoneagent

import android.os.SystemClock
import java.util.concurrent.CopyOnWriteArraySet
import java.util.concurrent.Executors

class Stopped : RuntimeException("Stopped.")
class Declined(what: String) : RuntimeException("You said no to $what.")

/** Runs one job at a time, and makes stopping and pausing work everywhere. */
object Engine {
    private val worker = Executors.newSingleThreadExecutor { Thread(it, "jobs") }
    private var thread: Thread? = null
    @Volatile var busy = false; private set
    @Volatile var status = ""; private set
    @Volatile private var stop = false
    @Volatile private var rest = 0L
    /** Called on the main thread when something changed that a page may show. */
    val listeners = CopyOnWriteArraySet<() -> Unit>()

    fun changed() { Overlay.ui.post { for (l in listeners) l() } }
    fun status(text: String) { status = text; Overlay.say(text); changed() }

    fun run(name: String, done: (String?, Throwable?) -> Unit = { _, _ -> }, job: () -> String?): Boolean {
        synchronized(this) { if (busy) return false; busy = true; stop = false; rest = 0 }
        worker.execute {
            thread = Thread.currentThread()
            var answer: String? = null; var error: Throwable? = null
            status = name
            val s = AgentService.me
            if (s != null) Overlay.bar(s, name, "Stop" to { stop() })
            s?.alert(true); s?.keyboard(false)
            try { answer = job() } catch (e: Exception) { error = if (stop || e is InterruptedException) Stopped() else e }
            Thread.interrupted()
            s?.keyboard(true); s?.alert(false)
            Overlay.hide()
            status = ""; busy = false
            if (error != null && error !is Stopped) Store.log("$name: ${error.message ?: error.javaClass.simpleName}")
            Store.save()
            Overlay.ui.post { done(answer, error); changed() }
        }
        return true
    }

    fun stop() { if (busy) { stop = true; thread?.interrupt(); Ai.cancel(); status("Stopping") } }

    /** The owner is using the phone right now. */
    val resting get() = SystemClock.uptimeMillis() < rest
    /** The owner touched the screen: wait until they are finished. */
    fun touched() { if (busy && Store.prefs.pauseOnTouch) rest = SystemClock.uptimeMillis() + 2500 }

    /** Every step goes through here, so a stop or a touch takes effect at once. */
    fun check() {
        if (stop) throw Stopped()
        if (!resting) return
        val was = status; status("Waiting while you use the phone")
        while (resting) { Thread.sleep(150); if (stop) throw Stopped() }
        status(was)
    }

    fun sleep(ms: Long) { val end = SystemClock.uptimeMillis() + ms; while (true) { check(); val left = end - SystemClock.uptimeMillis(); if (left <= 0) return; Thread.sleep(minOf(left, 200)) } }
}
