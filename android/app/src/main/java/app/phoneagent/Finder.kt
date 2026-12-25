package app.phoneagent

import android.graphics.Path
import android.os.Build
import android.os.SystemClock
import android.view.accessibility.AccessibilityNodeInfo
import android.view.accessibility.AccessibilityNodeInfo.AccessibilityAction
import kotlin.math.max

class NoMore : RuntimeException("There are no more items in the list.")
class Missing(what: String) : RuntimeException("I could not find $what.")
class Stuck(why: String) : RuntimeException(why)
/** It was there a moment ago. Pages redraw themselves all the time, so it may just have been replaced by a new one. */
class Gone(what: String) : RuntimeException("I could not find $what any more, it just went away.")
class Refused(what: String) : RuntimeException("The phone did not let me tap $what.")

/** Finds a control again for the next item, also in lists that load late, scroll, change, or lose their finished rows. */
class Finder(private val s: AgentService) {
    /** A list on the screen, and its rows. */
    private class Sheet(val win: Win, val list: Node, val rows: List<Row>) { val total = Screen.total(list); val more = Screen.more(list); fun row(i: Int) = Screen.kids(list)[i] }

    /** One look at the screen for something that is in no list. */
    private class Look {
        var node: Node? = null
        var win: Win? = null
        /** There are things like this, but not enough of them. */
        var ends = false
        /** The last one is still there, and it should have left. */
        var still = false
        var wait = false
        /** How many there are, to see when they stop changing. */
        var count = -1
        /** Remembers which one it is. Called when it is really going to be used. */
        var take: (() -> Unit)? = null
    }

    /** The control found last, and the row it is in. */
    private var last: Pair<Node, Node>? = null

    /** Right before it is pressed: is it still the same row? Lists move up and change at any moment. */
    fun sure(n: Node) { val l = last; if (l != null && l.first === n && !Screen.unchanged(l.second)) throw Gone("\"${short(l.second.says.replace('\n', ' '), 50)}\"") }

    // ---- looking ----

    /** This app's own pages name the steps of the job, and may still be listed for a moment while they leave. They are never meant. */
    private fun windows(t: Target) = Screen.windows(s).filter { (t.app == "" || it.app == t.app) && (it.app != s.packageName || it.all.none { n -> n.id == "own_page" }) }

    private fun sheet(all: List<Win>, t: Target, p: Place): Sheet? {
        // Another window may lie on top, with a list that looks the same but has no such button.
        val lists = all.mapNotNull { w -> Screen.list(w, t, p.next.ifEmpty { p.text })?.let { Sheet(w, it, Screen.rows(it, t)) } }
        return lists.firstOrNull { x -> x.rows.any { it.has } } ?: lists.firstOrNull()
    }

    /** Controls with the same name that are in no list, such as cards on a page. They are counted, because there is no row to recognise. */
    private fun amongTwins(w: Win, t: Target, turn: Int, p: Place, waited: Double, look: Look): Boolean {
        val all = w.all.filter { Screen.like(it, t) }
        if (all.isEmpty()) return false
        look.count = all.size; look.win = w
        val next = turn == p.turn + 1
        if (next && !p.redo && !p.passed && all.size >= p.count) {
            // The others all left. If this one does not, it was not accepted.
            if (p.leaves == 1) { look.still = true; return true }
            if (p.leaves < 0 && waited < 2.5) { look.wait = true; return true }
        }
        val at = if (turn == p.turn || next && p.redo) p.index else if (next) max(0, p.index + 1 - max(0, p.count - all.size)) else if (p.leaves == 1 || turn == 0) t.index else t.index + turn
        if (at >= all.size) { look.ends = true; return true }
        look.node = all[at]
        look.take = { if (next && !p.redo && !p.passed) p.leaves = if (all.size < p.count) 1 else 0; p.turn = turn; p.index = at; p.count = all.size; p.redo = false; p.passed = false }
        return true
    }

    private fun look(all: List<Win>, t: Target, follow: Follow, turn: Int, p: Place, waited: Double): Look {
        val look = Look(); look.win = all.firstOrNull()
        for (w in all) {
            if (follow == Follow.NEXT && !t.inRow && (t.name != "" || t.id != "")) { if (amongTwins(w, t, turn, p, waited, look)) return look; continue }
            fun pick(m: List<Node>) = m.getOrNull(t.index) ?: m.lastOrNull()
            // The same id and name, then the id alone, then the name alone.
            val same = w.all.filter { Screen.like(it, t) }
            val byId = if (same.isEmpty() && t.id != "" && !t.inRow) w.all.filter { it.id == t.id && it.cls == t.cls } else emptyList()
            val hit = pick(same) ?: byId.singleOrNull() ?: if (t.name == "") pick(w.all.filter { it.cls == t.cls && it.id == t.id }) else byName(w, t) ?: byPlace(w, t)
            if (hit != null) { look.node = hit; look.win = w; return look }
        }
        return look
    }

    /** A search box that says "Search" while it is empty has no name left once it holds something. */
    private fun byPlace(w: Win, t: Target): Node? = if (!t.editable || t.boxes == 0) null else w.all.filter { it.editable }.takeIf { it.size == t.boxes }?.getOrNull(t.box)?.takeIf { it.cls == t.cls && it.unnamed }

    private fun byName(w: Win, t: Target): Node? {
        // Only a box can be typed into, not the words beside it.
        val name = t.name; val all = if (t.editable) w.all.filter { it.editable } else w.all; val ends = if (t.editable) all else all.filter { it.kids.isEmpty() }
        val exact = all.filter { it.name.equals(name, true) && it.name != "" }
        (exact.firstOrNull { it.tappable && it.seen } ?: exact.firstOrNull { it.seen } ?: exact.firstOrNull())?.let { return it }
        // "Ravi Kumar" may be shown as "Ravi Kumar, Sales"; accept it only when exactly one thing fits.
        ends.filter { it.name.contains(name, true) }.distinctBy { it.name }.singleOrNull()?.let { return it }
        // Names often carry a changing tail such as "Inbox (4)".
        val stem = name.replace(Regex("""[\d(].*$""", RegexOption.DOT_MATCHES_ALL), "").trim()
        return if (stem.length < 4) null else ends.filter { it.name.startsWith(stem, true) }.distinctBy { it.name }.singleOrNull()
    }

    // ---- waiting and scrolling until it is there ----

    private fun acts(n: Node, a: AccessibilityAction) = n.info.actionList.contains(a)

    private fun scrollable(n: Node): Boolean {
        if (!n.info.isScrollable || !n.seen || n.cls.contains("ViewPager") || n.cls.contains("Horizontal")) return false
        if (Build.VERSION.SDK_INT >= 23 && (acts(n, AccessibilityAction.ACTION_SCROLL_LEFT) || acts(n, AccessibilityAction.ACTION_SCROLL_RIGHT)) && !acts(n, AccessibilityAction.ACTION_SCROLL_DOWN) && !acts(n, AccessibilityAction.ACTION_SCROLL_UP)) return false
        return true
    }

    /** Moves a list a bit more than half a page, so that a part of it stays on the screen and tells where it is now. The finger goes sideways at the end, so the list does not roll on. */
    private fun drag(area: Node, back: Boolean): Boolean {
        val b = area.box; val x = b.left + b.width() * 0.5f; val low = b.top + b.height() * 0.8f; val high = b.top + b.height() * 0.2f; val from = if (back) high else low
        if (Build.VERSION.SDK_INT < 24 || b.height() < 200 || b.width() < 200) return false
        Overlay.makeWay(from)
        return s.finger(Path().apply { moveTo(x, from); lineTo(x, if (back) low else high); lineTo(x + b.width() * 0.3f, if (back) low else high) }, 800)
    }

    /** Scrolls a list or page once. False when it is at its end. */
    fun scroll(w: Win, list: Node?, back: Boolean = false) = move(w, list, back, false) > 0

    /** 0: it is at its end. 1: it moved a bit. 2: it may have moved by a whole page. */
    private fun move(w: Win, list: Node?, back: Boolean, gently: Boolean): Int {
        var up = list; while (up != null && !scrollable(up)) up = up.up
        val area = up ?: w.all.filter(::scrollable).maxByOrNull { it.box.width().toLong() * it.box.height() } ?: return 0
        fun view(x: Win): List<Any> { val a = x.all.firstOrNull { it.info == area.info } ?: x.root; return a.all().filter { it.seen && (it.text != "" || it.desc != "") }.map { it.text.ifEmpty { it.desc } to it.box.top } }
        val before = view(w)
        val small = gently && drag(area, back)
        val did = small || Build.VERSION.SDK_INT >= 23 && area.info.performAction((if (back) AccessibilityAction.ACTION_SCROLL_UP else AccessibilityAction.ACTION_SCROLL_DOWN).id)
            || area.info.performAction(if (back) AccessibilityNodeInfo.ACTION_SCROLL_BACKWARD else AccessibilityNodeInfo.ACTION_SCROLL_FORWARD)
        if (!did) return 0
        Thread.sleep(150); s.settle(1800)
        val now = Screen.windows(s).firstOrNull { it.app == w.app }
        return if (now != null && view(now) == before) 0 else if (small) 1 else 2
    }

    /** Brings something that is further down the page into view. */
    fun show(n: Node): Node {
        if (n.seen || Build.VERSION.SDK_INT < 23) return n
        if (n.info.performAction(AccessibilityAction.ACTION_SHOW_ON_SCREEN.id)) { Thread.sleep(120); s.settle(1200) }
        return if (n.info.renew()) Node(n.info, n.up).also { it.win = n.win; it.kids.addAll(n.kids) } else n
    }

    private fun hunt(t: Target, follow: Follow, turn: Int, p: Place, now: Long, seconds: Int) = if (follow == Follow.SAME || !t.inRow) null else Next.Hunt(p, turn, t.rowIndex, follow == Follow.PLACE, now, seconds * 1000L)

    /** The control as it is on the screen right now, without waiting for it. */
    fun now(t: Target, follow: Follow, turn: Int, place: Place?): Node? {
        val p = place ?: Place.shown(t); val all = windows(t); val h = hunt(t, follow, turn, p, 0, 1) ?: return look(all, t, follow, turn, p, 0.0).node
        val l = sheet(all, t, p) ?: return null
        return if (h.look(l.rows, l.total, l.more, 0, 0) == Next.Go.TAKE) Screen.inner(l.row(h.at), t) else null
    }

    fun find(t: Target, follow: Follow, turn: Int, place: Place?, seconds: Int = Store.prefs.findSeconds): Node {
        val p = place ?: Place.shown(t); val start = SystemClock.uptimeMillis(); val h = hunt(t, follow, turn, p, start, seconds)
        var until = start + seconds * 1000L; var calm = start; var count = -2; var opened = false; var back = false; var over = false; var scrolls = 0
        while (true) {
            Engine.check()
            val now = SystemClock.uptimeMillis(); val waited = (now - start) / 1000.0; val all = windows(t); val l = if (h == null) null else sheet(all, t, p)
            if (h != null && l != null) {
                until = max(until, now + 4000)
                when (h.look(l.rows, l.total, l.more, now, s.lastChange, l.win.loading)) {
                    Next.Go.TAKE -> {
                        val row = l.row(h.at); val n = Screen.inner(row, t)
                        // Something greyed out may need a moment, for example while the last item is still being saved.
                        if (n != null && (n.on || waited > 8) && (Screen.unchanged(row) || h.late(now))) { h.take(l.rows, l.total); return show(n).also { last = it to row } }
                        Thread.sleep(80)
                        continue
                    }
                    Next.Go.SCROLL -> {
                        val gently = Build.VERSION.SDK_INT >= 24 && l.rows.any { it.pos < 0 } && l.list.info.isScrollable && (h.back || l.more)
                        val how = move(l.win, l.list, h.back, gently)
                        h.moved(l.rows, l.total, l.more, how, SystemClock.uptimeMillis())
                        continue
                    }
                    Next.Go.ASK -> {
                        if (!Overlay.yes("Is this the right list?", "None of the rows I know are in it. Shall I start with its first one?", "Yes", "Stop")) throw Stopped()
                        for (i in 0 until 80) { Engine.check(); if (!scroll(l.win, l.list, true)) break }
                        h.fromTop(SystemClock.uptimeMillis())
                        continue
                    }
                    Next.Go.STILL -> throw Stuck("The item I just finished is still in the list, so it may not have been accepted. \"Try again\" does it once more.")
                    Next.Go.END -> throw if (h.again || turn == 0) Missing(t.toString()) else NoMore()
                    Next.Go.WAIT -> {}
                }
            } else {
                val x = if (h == null || turn == 0 && waited >= 5) look(all, t, follow, turn, p, waited) else Look().also { it.win = all.firstOrNull() }
                val steady = x.count == count; if (!steady) { count = x.count; calm = now }
                val n = x.node; val win = x.win
                if (n != null) {
                    if ((n.on || waited > 8) && (steady || follow == Follow.SAME || t.inRow) || now > until) { x.take?.invoke(); last = null; return show(n) }
                } else if (win != null && !x.still && !x.wait && (now - s.lastChange > 400 || waited > 4) && waited > (if (x.ends) 0.6 else 1.5)) {
                    // Look further down, then from the top again.
                    if (!over && scrolls < 80) {
                        if (scroll(win, null, back)) { scrolls++; until = max(until, SystemClock.uptimeMillis() + 4000) } else if (!back) back = true else over = true
                        continue
                    }
                    if (x.ends && now - calm > (if (win.loading) 10_000 else 1500)) throw NoMore()
                } else if (win == null && !opened && t.app != "" && waited > 1) { opened = true; until += 8000; Launcher.back(s, t.app) }
                if (now > until) {
                    if (x.still) { p.redo = true; throw Stuck("The item I just finished is still there, so it may not have been accepted. \"Try again\" does it once more.") }
                    throw if (follow != Follow.SAME && turn > 0 && win != null && h?.again != true) NoMore() else Missing(if (win == null && opened) "$t, because ${Launcher.name(s, t.app)} is not on the screen" else t.toString())
                }
            }
            if (waited > 1) Screen.crash(s)?.let { Store.log("I closed a message that was in the way: $it"); Engine.sleep(600) }
            Thread.sleep(200)
        }
    }
}
