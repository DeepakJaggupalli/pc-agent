package app.phoneagent

import android.os.Build
import android.os.SystemClock
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/** Does the steps of a job, for one item or hundreds. */
class Runner(private val s: AgentService) {
    class Result(val done: Int, val skipped: List<String>, val noMore: Boolean)
    private enum class End { OK, SKIP, NO_MORE }

    /** A page that loads late, or a form that empties itself after saving, can wipe what was just typed. */
    private class Cleared : RuntimeException("The page keeps clearing what I fill in.")
    /** A box or drop-down filled in for this item, to look at once more before a button is pressed. */
    private class Filled(val step: Step, val target: Target, val place: Place?, val node: Node, val text: String, val before: String)

    private val finder = Finder(s)
    /** Apps that always show a moving circle somewhere, so waiting for it makes no sense. */
    private val busyApps = HashSet<String>()

    /** What is remembered during one run. */
    private class Memory {
        private val places = HashMap<String, Place>()
        val boxes = ArrayList<Filled>()
        /** The drop-down opened by the last step. */
        var opened: Filled? = null
        /** The button pressed by the last step. */
        var pressed = ""
        /** What was filled in for the item before this one. */
        var last: Map<String, String>? = null
        /** Whether the page empties this box after an item is done. */
        val empties = HashMap<Step, Boolean>()
        /** Boxes that showed something else than what was typed, and boxes where that is simply how the app writes it. */
        val odd = HashMap<Step, String>()
        val ownWay = HashSet<Step>()

        /** Steps that use the same row of the same list share one place. */
        fun of(t: Target): Place {
            val id = if (t.inRow) "${t.app}|${t.listCls}|${t.listId}|${t.listIndex}|${t.rowIndex}" else "${t.app}|${t.cls}|${t.id}|${t.name}|${t.index}"
            val p = places[id] ?: (t.place ?: Place.shown(t)).also { places[id] = it }
            t.place = p
            return p
        }
        fun rowName(turn: Int): String? = places.values.firstOrNull { it.turn == turn && it.text != "" }?.text?.substringBefore('\n')
    }

    companion object {
        fun words(j: Job, i: Int): Map<String, String> {
            val now = Date(); fun t(f: String) = SimpleDateFormat(f, Locale.getDefault()).format(now)
            val v = linkedMapOf("n" to "${i + 1}", "date" to t("dd-MM-yyyy"), "today" to t("d MMMM yyyy"), "time" to t("HH:mm"), "summary" to Hub.summary())
            val row = j.rows.getOrNull(i)
            for (c in j.columns) { val x = row?.get(c).orEmpty(); v[c] = if (x == "-") "" else x.ifEmpty { j.example[c].orEmpty() } }
            return v
        }
        private val boxes = setOf("EditText", "Spinner", "CheckBox", "RadioButton", "Switch", "ToggleButton", "CheckedTextView", "SeekBar", "AutoCompleteTextView", "MultiAutoCompleteTextView")
        /** May send or save something: after this the page may change. */
        fun submits(st: Step) = Learner.isTap(st) && st.target?.let { !it.editable && it.cls !in boxes } ?: false || st.kind == Kind.KEY && st.text.trim().lowercase() in setOf("enter", "search", "go", "done")
        fun shows(now: String, typed: String) = plain(now).contains(plain(typed))
    }

    fun run(j: Job, from: Int, total: Int, checkFirst: Boolean, depth: Int = 0): Result {
        if (depth > 5) throw Stuck("These jobs keep calling each other.")
        val skipped = ArrayList<String>(); val mem = Memory(); var done = 0
        for (i in from until total) {
            val v = words(j, i); mem.last = if (i > 0) words(j, i - 1) else null
            Engine.status(if (total >= 10_000) "${j.name}: item ${i + 1}" else "${j.name}: ${i + 1} of $total")
            val end = one(j, i, v, i > from || j.untilDone, depth, mem)
            if (end == End.NO_MORE) return Result(done, skipped, true)
            val label = if (j.columns.isNotEmpty()) v[j.columns[0]].orEmpty() else mem.rowName(i) ?: "item ${i + 1}"
            if (end == End.SKIP) { skipped += label; Store.log("${j.name}: skipped $label") } else { done++; Store.log("${j.name}: done $label") }
            if (depth == 0) { j.done = i + 1; Store.save() }
            if (checkFirst && i == from && i + 1 < total && !Overlay.yes("Please check the first one", "I finished \"$label\". Does it look right?", "Yes, do the rest", "Stop")) return Result(done, skipped, false)
        }
        return Result(done, skipped, false)
    }

    private fun one(j: Job, turn: Int, v: Map<String, String>, mayEnd: Boolean, depth: Int, mem: Memory): End {
        val steps = j.steps.filter { it.on }; var followed = false
        var page = 0; var again = 0 // the first step of the page being filled in, and how often it had to be filled in again
        mem.boxes.clear(); mem.opened = null
        var k = 0
        while (k < steps.size) {
            val st = steps[k]; var cleared = false
            while (true) {
                Engine.check()
                try {
                    if (st.askFirst) when (Overlay.ask("Shall I do this?", ahead(st, turn, v, mem) + "Item ${turn + 1}: ${fill(st.describe(), v)}", "Yes", "Skip this item", "Stop")) { 0 -> {} 1 -> { skip(steps, turn, mem); return End.SKIP } else -> throw Stopped() }
                    act(st, turn, v, depth, mem)
                    if (st.follow != Follow.SAME) followed = true
                    break
                } catch (e: RuntimeException) {
                    if (e is Stopped) throw e
                    if (e is Cleared && again < 2) { again++; cleared = true; break }
                    if (e is NoMore && !followed && mayEnd) return End.NO_MORE
                    Store.log("${j.name}, item ${turn + 1}, step ${k + 1}: ${e.message}")
                    when (Overlay.ask("I'm stuck on item ${turn + 1}", "${fill(st.describe(), v)}\n\n${e.message}", "Try again", "I did it, carry on", "Skip this item", "Stop")) {
                        0 -> continue
                        1 -> { if (st.follow != Follow.SAME) { followed = true; skip(listOf(st), turn, mem) }; break }
                        2 -> { skip(steps, turn, mem); return End.SKIP }
                        else -> throw Stopped()
                    }
                }
            }
            if (cleared) {
                Store.log("${j.name}, item ${turn + 1}: the page was cleared while I was filling it in, so I fill it in again")
                Engine.status("The page was cleared, so I fill it in again")
                mem.boxes.clear(); mem.opened = null; k = page
                Engine.sleep(600)
                continue
            }
            if (submits(st)) { page = k + 1; mem.boxes.clear() }
            Engine.sleep(maxOf(0, Store.prefs.stepDelay).toLong())
            k++
        }
        return End.OK
    }

    /** The owner takes care of this item, so the next one in the list is the one after it. */
    private fun skip(steps: List<Step>, turn: Int, mem: Memory) { for (st in steps) if (st.follow != Follow.SAME) st.target?.let { mem.of(it).pass(turn) } }

    /** What the row says that comes next, for a question. */
    private fun ahead(st: Step, turn: Int, v: Map<String, String>, mem: Memory): String {
        val t = st.target; if (st.follow == Follow.SAME || t == null || !t.inRow) return ""
        val p = mem.of(t); finder.find(t.copy().also { it.name = fill(it.name, v) }, st.follow, turn, p)
        return short(p.text.replace('\n', ' '), 160) + "\n\n"
    }

    private fun value(n: Node, t: Target): String? = if (!n.info.renew()) null else if (t.editable) Node(n.info, null).value(t.name) else Screen.read(n.info).root.let { it.text.ifEmpty { it.says } }

    /** Stops a half-empty form from being sent. */
    private fun stillFilled(mem: Memory, turn: Int) {
        for (f in mem.boxes) {
            val now = value(f.node, f.target) ?: finder.now(f.target, f.step.follow, turn, f.place)?.let { value(it, f.target) } ?: continue
            if (shows(now, f.text)) continue
            if (plain(now) == "" || now == f.before) throw Cleared()
            // Something else is in the box. Fill it in once more; if it then shows the same again, that is the app's own way of writing it.
            if (f.step in mem.ownWay) continue
            if (mem.odd[f.step] == now) { mem.ownWay += f.step; continue }
            mem.odd[f.step] = now
            throw Cleared()
        }
    }

    /** Waits while the app shows that it is loading. */
    private fun loaded() {
        s.settle(1500)
        val end = SystemClock.uptimeMillis() + 8000; var app = ""
        while (true) {
            val w = Screen.front(s) ?: return
            if (w.app in busyApps || !w.loading) return
            app = w.app
            if (SystemClock.uptimeMillis() > end) break
            Engine.sleep(250)
        }
        busyApps += app
    }

    private fun act(st: Step, turn: Int, v: Map<String, String>, depth: Int, mem: Memory) {
        val text = fill(st.text, v)
        val place = st.target?.takeIf { st.follow != Follow.SAME }?.let(mem::of)
        val t = st.target?.copy()?.also { it.name = fill(it.name, v) }
        Engine.status(fill(st.describe(), v))
        // A question such as "Are you sure?" may ignore taps for its first half second, so that nobody confirms it by accident.
        val button = if (submits(st)) (if (t == null || st.kind == Kind.KEY) "key" else "${t.cls}|${t.id}|${t.name}") else ""
        val rest = button != "" && mem.pressed != "" && mem.pressed != button
        mem.pressed = button
        loaded()
        when (st.kind) {
            Kind.OPEN -> { Launcher.open(s, text); arrive(Launcher.find(s, text)?.pkg.orEmpty()) }
            Kind.TAP, Kind.HOLD -> tap(t ?: throw Stuck("This step does not say what to tap."), st, turn, rest, place, mem)
            Kind.TYPE -> type(t ?: throw Stuck("This step does not say where to type."), st, text, turn, place, mem)?.let { if (st.holds) mem.boxes += it }
            Kind.KEY -> {
                if (rest) Engine.sleep(700)
                if (submits(st)) { stillFilled(mem, turn); if (t != null) finder.find(t, st.follow, turn, place).let { if (!it.info.isFocused) it.info.performAction(android.view.accessibility.AccessibilityNodeInfo.ACTION_FOCUS) } }
                if (!s.key(text)) throw Stuck("I could not press $text.")
            }
            Kind.WAIT -> Engine.sleep(((text.trim().toDoubleOrNull() ?: 1.0).coerceIn(0.0, 3600.0) * 1000).toLong())
            Kind.WAIT_FOR -> waitFor(text, 60)
            Kind.SHOW -> App.tell(s, "Phone Agent", text)
            Kind.SAY -> Voice.say(s, text)
            Kind.ASK_ME -> { s.keyboard(true); val go = Overlay.ask("Your turn", text, "Continue", "Stop"); s.keyboard(false); if (go != 0) throw Stopped() }
            Kind.MESSAGE -> {
                val cut = text.indexOf(':'); if (cut < 1) throw Stuck("Write a message step as \"Name: message\".")
                Messenger(s).send(text.take(cut).trim(), text.substring(cut + 1).trim(), "")
            }
            Kind.RUN -> {
                val other = Store.jobs.firstOrNull { it.name.equals(text.trim(), true) } ?: throw Missing("a job called \"$text\"")
                run(other, 0, if (other.columns.isNotEmpty()) other.rows.size else other.times, false, depth + 1)
            }
            Kind.ASK_AI -> Ai(s).run(text)
        }
    }

    private fun arrive(pkg: String) {
        val end = SystemClock.uptimeMillis() + 8000
        while (pkg != "" && SystemClock.uptimeMillis() < end && Screen.frontApp(s) != pkg) Engine.sleep(200)
        Engine.sleep(500); s.settle(3000, 400)
    }

    private fun tap(t: Target, st: Step, turn: Int, rest: Boolean, place: Place?, mem: Memory) {
        val hold = st.kind == Kind.HOLD
        if (t.spot) {
            inFront(t); if (rest) Engine.sleep(700); stillFilled(mem, turn)
            val z = s.size(); val x = (t.x * z.x).toInt(); val y = (t.y * z.y).toInt()
            val front = s.inFront(); val window = front ?: -1; s.makeRoom(x, y, window, "that spot")
            val at = SystemClock.uptimeMillis()
            if (!s.tapAt(t.x * z.x, t.y * z.y, hold)) throw if (s.cancelled) Refused("that spot") else Stuck("I could not tap that spot. This needs Android 7 or newer.")
            // Apps with bare spots may not tell what they do, so here the owner has to look.
            if (s.taken(x, y, window, front, at, "that spot", true)) throw Stuck("A message popped up just when I tapped that spot, so the tap may have got lost.")
            return
        }
        val found = finder.find(t, st.follow, turn, place)
        if (rest) Engine.sleep(700)
        val option = mem.opened; val picker = t.cls == "Spinner"
        if (submits(st) && option == null) stillFilled(mem, turn)
        val n = again(found, { finder.find(t, st.follow, turn, place) }) { s.press(it, hold) { finder.sure(it) } }
        if (option != null && !t.editable && t.cls != "Button") mem.boxes += Filled(option.step, option.target, option.place, option.node, t.name, option.before)
        mem.opened = if (picker) Filled(st, t, place, n, "", value(n, t).orEmpty()) else null
    }

    /** Does something with a control, and looks for it again when the page has just replaced it. */
    private fun again(first: Node, find: () -> Node, f: (Node) -> Unit): Node {
        var n = first
        for (i in 0..5) try { finder.sure(n); f(n); return n } catch (e: RuntimeException) { if (e !is Gone && e !is Refused || i == 5) throw e; Engine.sleep(150L + 150 * i); n = find() }
        return n
    }

    private fun inFront(t: Target) {
        if (t.app == "" || Screen.frontApp(s) == t.app) return
        Launcher.back(s, t.app); arrive(t.app)
        if (Screen.frontApp(s) != t.app) throw Stuck("I could not open ${Launcher.name(s, t.app)}. Open it yourself, then tap \"Try again\".")
    }

    /** A page that is still saving the last item may empty its boxes a moment later. Wait for that, or it would wipe the new text too. */
    private fun emptied(st: Step, t: Target, n: Node, mem: Memory): Boolean {
        val old = mem.last?.let { fill(st.text, it) }.orEmpty(); val known = mem.empties[st]
        if (old == "" || known == false) return false
        fun holds() = value(n, t).let { it != null && it != "" && shows(it, old) }
        if (!holds()) { mem.empties[st] = true; return false }
        val end = SystemClock.uptimeMillis() + if (known == true) 8000 else 2500
        while (SystemClock.uptimeMillis() < end) { Engine.sleep(100); if (!holds()) { mem.empties[st] = true; return true } }
        if (known == null) mem.empties[st] = false
        return false
    }

    private fun type(t: Target, st: Step, text: String, turn: Int, place: Place?, mem: Memory): Filled? {
        var n = finder.find(t, st.follow, turn, place)
        if (emptied(st, t, n, mem)) { s.settle(1500); n = finder.find(t, st.follow, turn, place) }
        if (n.secret) throw Stuck("This is a password box. Please type it yourself, then choose \"I did it\".")
        val before = value(n, t).orEmpty()
        for (attempt in 0..1) {
            n = again(n, { finder.find(t, st.follow, turn, place) }) { s.write(it, text) }
            Engine.sleep(180)
            val now = value(n, t)
            // Some boxes always show something else than what was typed. Then it was so when the job was shown, too.
            if (now == null || shows(now, text) || attempt > 0 && !st.holds || Build.VERSION.SDK_INT < 26 && text == "") return Filled(st, t, place, n, text, before)
            if (attempt > 0) throw Stuck("I typed \"$text\" but the box shows \"$now\".")
            Engine.sleep(300)
        }
        return null
    }

    fun waitFor(text: String, seconds: Int) {
        val end = SystemClock.uptimeMillis() + seconds * 1000L
        while (SystemClock.uptimeMillis() < end) {
            if (Screen.windows(s).any { w -> w.app != s.packageName && w.all.any { it.seen && (it.text.contains(text, true) || it.desc.contains(text, true)) } }) return
            Engine.sleep(500)
        }
        throw Missing("\"$text\" on the screen after $seconds seconds")
    }
}
