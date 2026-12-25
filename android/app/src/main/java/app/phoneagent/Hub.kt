package app.phoneagent

import android.app.KeyguardManager
import android.app.Notification
import android.app.RemoteInput
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.PowerManager
import android.os.SystemClock
import java.text.SimpleDateFormat
import java.util.Calendar
import java.util.Date
import java.util.Locale

/** Connects the pages, the voice and the notifications to what the app can do. */
object Hub {
    private val app get() = Store.app
    const val SWITCH_ON = "Switch on Phone Agent in the phone's accessibility settings first. Then I can tap and type for you."

    /** What came out of the last instruction or job, for the first page. */
    @Volatile var answer = ""
    /** What the AI did, so it can be kept as a job. */
    @Volatile var did: List<Step> = emptyList()
    /** The phone was restarted and the owner's things are not open yet. */
    @Volatile private var restarted = false
    private val waiting = LinkedHashSet<String>()

    fun locked(): Boolean = (app.getSystemService(Context.KEYGUARD_SERVICE) as KeyguardManager).isKeyguardLocked || !(app.getSystemService(Context.POWER_SERVICE) as PowerManager).isInteractive

    /** The owner switched the service on, or the phone started it again. */
    fun connected() {
        App.plan(app); Engine.changed()
        if (MainActivity.settingUp) { MainActivity.settingUp = false; app.startActivity(Intent(app, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP)) }
        if (!locked()) unlocked()
    }
    fun restarted() { restarted = true; if (AgentService.me != null && !locked()) unlocked() }

    fun unlocked() {
        if (AgentService.me == null) return
        if (restarted) { restarted = false; if (Store.prefs.openAtStart && Store.things.any { it.on }) things() }
        val jobs = synchronized(waiting) { waiting.toList().also { waiting.clear() } }
        for (id in jobs) timed(id)
    }

    // ---- jobs ----

    private fun say(text: String) { answer = text; Engine.changed(); if (!MainActivity.inFront) App.tell(app, "Phone Agent", text) }

    /** The service, if it can start something now. */
    private fun free(): AgentService? {
        val s = AgentService.me
        if (s == null) say(SWITCH_ON) else if (Engine.busy) say("I am still busy with something else.") else if (s.teacher != null) say("You are showing me a job right now. Press Done first.") else return s
        return null
    }

    fun report(j: Job, r: Runner.Result): String {
        val b = StringBuilder(if (r.done == 1) "1 item done" else "${r.done} items done")
        if (r.skipped.isNotEmpty()) b.append(", skipped ").append(r.skipped.joinToString(", "))
        b.append('.')
        if (r.noMore) b.append(" There are no more items in the list.") else if (j.done < j.total && !j.untilDone) b.append(" ${j.total - j.done} left.")
        return b.toString()
    }

    fun start(j: Job, from: Int = if (j.done >= j.total) 0 else j.done, checkFirst: Boolean = j.checkFirst): Boolean {
        val s = free() ?: return false
        if (j.steps.none { it.on }) { say("\"${j.name}\" has no steps yet. Show me the job first."); return false }
        MainActivity.hide(); if (!Engine.busy) answer = ""
        return Engine.run(j.name, { text, e -> finished(j.name, text, e) }) { leave(s); report(j, Runner(s).run(j, from, j.total, checkFirst)) }
    }

    private fun finished(name: String, text: String?, e: Throwable?) {
        if (e is Stopped) { answer = "Stopped \"$name\"."; Store.log("Stopped: $name"); return }
        answer = if (e == null) text.orEmpty() else e.message ?: "Something went wrong."
        Store.log(if (e == null) "Finished: $name. $text" else "Could not finish: $name. $answer")
        App.tell(app, if (e == null) "Finished \"$name\"" else "\"$name\" stopped", answer)
    }

    /** A name that no other job has. */
    fun fresh(name: String): String { var n = name; var i = 2; while (Store.jobs.any { it.name.equals(n, true) }) n = "$name ${i++}"; return n }

    /** Waits until this app's own page is out of the way. */
    private fun leave(s: AgentService) { val end = SystemClock.uptimeMillis() + 2500; while (SystemClock.uptimeMillis() < end && MainActivity.inFront) Engine.sleep(100); s.settle(1500) }

    /** The owner does the job while the app watches. [second]: the next item, to see what changes. */
    fun teach(j: Job, second: Boolean = false) {
        val s = free() ?: return
        MainActivity.hide()
        Teacher(s, j.name) { steps ->
            if (steps == null) { MainActivity.show(app, j); return@Teacher }
            if (steps.isEmpty()) { say("I did not see any steps, so nothing was saved."); MainActivity.show(app, j); return@Teacher }
            if (second) { val text = Learner.merge(j, steps); Store.save(); answer = text; Store.log("Learned \"${j.name}\" from a second showing"); MainActivity.show(app, j, text); return@Teacher }
            val made = Learner.build(j.name, steps)
            j.steps.clear(); j.steps.addAll(made.steps); j.columns.clear(); j.columns.addAll(made.columns); j.example.clear(); j.example.putAll(made.example); j.rows.clear(); j.rows.addAll(made.rows); j.done = 1; j.times = maxOf(1, j.times)
            Store.save(); Store.log("Learned \"${j.name}\": ${steps.size} steps")
            Overlay.show(s, "Got it: ${steps.size} step${if (steps.size == 1) "" else "s"}", "Do the next item too, and I can see for sure what changes. Or stop here, and I work it out from the first one.", "Show the 2nd one", "That's enough") { i -> if (i == 0) teach(j, true) else MainActivity.show(app, j) }
        }.start()
    }

    // ---- timed jobs ----

    fun due(c: Context) {
        val now = Calendar.getInstance(); val today = SimpleDateFormat("yyyy-MM-dd", Locale.US).format(now.time); val minute = now.get(Calendar.HOUR_OF_DAY) * 60 + now.get(Calendar.MINUTE)
        if (Store.prefs.schedules) for (t in Store.timed.toList()) if (t.on && t.last != today && t.days and (1 shl App.day(now)) != 0 && minute - t.at in 0..20) { t.last = today; timed(t.job) }
        Store.save(); App.plan(c)
    }

    private fun timed(id: String) {
        val j = Store.jobs.firstOrNull { it.id == id } ?: return
        val s = AgentService.me
        if (s == null) { App.tell(app, "\"${j.name}\" did not start", SWITCH_ON, j.id.hashCode()); return }
        if (locked() || Engine.busy || s.teacher != null) { synchronized(waiting) { waiting.add(id) }; App.tell(app, "Time for \"${j.name}\"", if (locked()) "Unlock the phone and I start it." else "I start it the next time you unlock the phone.", j.id.hashCode()); return }
        var chosen = false
        fun go() { if (!chosen) { chosen = true; App.clear(app, j.id.hashCode()); start(j, checkFirst = false) } }
        val close = Overlay.show(s, "Time for \"${j.name}\"", "I start in 15 seconds.", "Start now", "Skip today") { i -> if (i == 0) go() else { chosen = true; Store.log("Skipped the timed job \"${j.name}\"") } }
        Overlay.ui.postDelayed({ if (!chosen) { close(); go() } }, 15_000)
    }

    // ---- instructions ----

    fun things() { free() ?: return; Engine.run("Opening your things", { _, e -> if (e != null && e !is Stopped) say(e.message.orEmpty()) }) { openThings() } }

    private fun openThings(): String {
        val list = Store.things.filter { it.on }; if (list.isEmpty()) throw Stuck("Your list of things to open is empty. Add some under More.")
        val failed = ArrayList<String>()
        for ((i, t) in list.withIndex()) { Engine.status("Opening ${t.name.ifEmpty { t.open }}"); try { Launcher.open(AgentService.me ?: app, t.open) } catch (e: Missing) { failed += t.name.ifEmpty { t.open } }; if (i < list.size - 1) Engine.sleep(2500) }
        return if (failed.isEmpty()) "Opened ${list.size} things." else "I could not open ${failed.joinToString(", ")}."
    }

    /** Shows how an instruction ended, over other apps. */
    private var card: (() -> Unit)? = null
    /** The owner looks at the app itself, which says the same. */
    fun seen() { card?.invoke(); card = null }

    fun instruct(text: String, spoken: Boolean = false) {
        val t = text.trim(); if (t == "") return
        val list = Commands.parse(t, { Launcher.find(app, it) != null }, Store.jobs.map { it.name }, !Ai.ready)
        did = emptyList(); Store.log("You asked: $t")
        if (list == null && !Ai.ready) { say("I need the AI for this one. Add your key under More, or show me the job under Teach. For messages, write it like \"Message Ravi: I will be late\"."); return }
        val hands = list == null || list.size > 1 || list.any { it.what in setOf(Do.JOB, Do.MESSAGE, Do.KEY, Do.THINGS) }
        if (hands || Engine.busy) free() ?: return
        if (list == null || list.any { it.what == Do.JOB }) MainActivity.hide()
        if (!Engine.busy) answer = ""
        Engine.run(short(t, 60), { a, e ->
            if (e !is Stopped) {
                answer = if (e == null) a.orEmpty() else e.message ?: "Something went wrong."
                if (e != null) Store.log("Could not finish: ${short(t, 80)}. $answer") else if (hands) Store.log("Finished: ${short(t, 80)}")
                if (answer != "") {
                    if (spoken) Voice.say(app, answer)
                    val s = AgentService.me; val say = answer
                    if (!MainActivity.inFront) if (s != null && !locked()) card = Overlay.show(s, if (e == null) "Done" else "Not finished", say, "OK", "Read it out") { if (it == 1) Voice.say(app, say) } else App.tell(app, if (e == null) "Done" else "Not finished", say)
                }
            } else answer = "Stopped."
        }) {
            val s = AgentService.me
            if (list == null) { leave(s!!); val ai = Ai(s); try { ai.run(t) } finally { did = ai.did } }
            else list.mapIndexedNotNull { i, c -> if (i > 0 && list[i - 1].what in setOf(Do.SITE, Do.APP)) Engine.sleep(1200); one(s, c).ifEmpty { null } }.joinToString("\n")
        }
    }

    private fun one(s: AgentService?, c: Command): String {
        when (c.what) {
            Do.JOB -> { val j = Store.jobs.first { it.name.equals(c.a, true) }; return "\"${j.name}\": " + report(j, Runner(s!!).run(j, if (j.done >= j.total) 0 else j.done, j.total, j.checkFirst)) }
            Do.THINGS -> return openThings()
            Do.MESSAGE -> { val to = Messenger(s!!).send(c.a, c.b, c.via, !c.unsure); return "Sent to $to." + if (Listener.me != null) " I will tell you when they answer." else " To hear about the answer, switch on notification access under More." }
            Do.SITE -> { Engine.status("Opening ${c.a}"); Launcher.site(s ?: app, c.a) }
            Do.APP -> { Engine.status("Opening ${c.a}"); Launcher.open(s ?: app, c.a) }
            Do.WATCH -> { watch(c.a); return if (Listener.me != null) "I will tell you when ${c.a} writes." else "I will watch for ${c.a}. Switch on notification access under More first." }
            Do.SPEAK -> Voice.say(app, c.a)
            Do.READ -> {
                val chat = if (c.a == "") Listener.recent().firstOrNull() else Listener.find(c.a)
                if (chat == null) return if (Listener.me == null) "Switch on notification access under More, so I can see new messages." else if (c.a == "") "No new messages since I was started." else "No message from ${c.a} since I was started."
                val text = chat.lines.filter { !it.mine }.takeLast(5).joinToString("\n") { it.text }
                Voice.say(app, text, "${chat.name} says: ")
                return "${chat.name}:\n$text"
            }
            Do.KEY -> if (!s!!.key(c.a)) throw Stuck("I could not press ${c.a}.")
        }
        return ""
    }

    fun watch(name: String) { val p = People.saved(name).firstOrNull() ?: Person().apply { this.name = name; Store.people.add(this) }; p.watch = true; Store.prefs.watch = true; Store.save(); Engine.changed() }

    // ---- replies ----

    /** Someone who is being watched wrote. */
    @Suppress("DEPRECATION")
    fun got(c: Context, chat: Chat, fresh: List<Line>, group: Boolean) {
        chat.told = fresh.first().at
        val from = Launcher.apps(c).firstOrNull { it.pkg == chat.pkg }?.name ?: "a chat app"
        val text = fresh.joinToString("\n") { if (group && it.from != "" && it.from != chat.name) "${it.from}: ${it.text}" else it.text }
        Store.log("New message from ${chat.name} on $from")
        fun action(label: String, i: android.app.PendingIntent) = Notification.Action.Builder(0, label, i)
        val b = App.note(c, "replies", "${chat.name} on $from", text).setContentIntent(chat.open ?: App.open(c, chat.id, Intent(c, MainActivity::class.java)))
        b.addAction(action("Read out", App.act(c, chat.id, "read", chat.key)).build())
        if (chat.reply != null) {
            val write = Intent(c, ReplyActivity::class.java).putExtra("chat", chat.key)
            b.addAction(if (Build.VERSION.SDK_INT >= 24) action("Reply", App.act(c, chat.id, "reply", chat.key, true)).addRemoteInput(RemoteInput.Builder("text").setLabel("Your reply").build()).build() else action("Reply", App.open(c, chat.id, write)).build())
            b.addAction(action("Speak a reply", App.open(c, chat.id + 100_000, Intent(c, SpeakActivity::class.java).putExtra("chat", chat.key))).build())
        }
        App.post(c, chat.id, b.build())
        if (Voice.mayRead(c)) Voice.say(c, text, "${chat.name} says: ")
        if (!group) busy(c, chat)
        Engine.changed()
    }

    /** Answers for the owner, if that is switched on. Once an hour is enough, and two phones doing this must not write to each other for ever. */
    private fun busy(c: Context, chat: Chat) {
        val text = Store.prefs.autoText.trim(); val now = System.currentTimeMillis()
        if (!Store.prefs.autoReply || text == "" || chat.reply == null || now - chat.answered < 3_600_000) return
        chat.answered = now
        try { Listener.answer(c, chat, text); chat.lines = (chat.lines + Line("", text, now, true)).takeLast(40); Store.log("Message sent to ${chat.name}, by itself: $text") }
        catch (e: Stuck) { Store.log("I could not answer ${chat.name}: ${e.message}") }
    }

    fun summary(): String {
        val today = SimpleDateFormat("yyyy-MM-dd", Locale.US).format(Date()); val l = Store.history().filter { it.startsWith(today) }.map { it.substringAfter('|') }
        fun n(count: Int, one: String, many: String) = if (count == 0) null else if (count == 1) "1 $one" else "$count $many"
        val parts = listOfNotNull(n(l.count { it.startsWith("Finished: ") }, "job finished", "jobs finished"), n(l.count { ": done " in it }, "item done", "items done"), n(l.count { it.startsWith("Message sent to ") }, "message sent", "messages sent"),
            n(l.count { it.startsWith("New message from ") }, "new message noticed", "new messages noticed"), n(l.count { it.startsWith("Could not finish: ") }, "job not finished", "jobs not finished"))
        return if (parts.isEmpty()) "Nothing done today yet." else "Today: ${parts.joinToString(", ")}."
    }
}
