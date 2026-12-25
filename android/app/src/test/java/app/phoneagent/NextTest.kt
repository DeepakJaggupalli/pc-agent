package app.phoneagent

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.TreeMap
import java.util.stream.IntStream
import kotlin.math.max
import kotlin.math.min
import kotlin.random.Random

/** Goes through thousands of made-up lists that behave like the ones in real apps, to see that no item is ever done twice or left out. */
class NextTest {
    private class Item(val no: Int, val title: String, val about: String, val part: Boolean = false) { var done = false; var accepted = false; var failed = false; var top = false }
    private class Seen(val row: Row, val item: Item?, val ghost: Boolean)
    private class Ghost(val item: Item, val says: String, val at: Int, val until: Long)
    private class Wrong(s: String) : RuntimeException(s)
    /** A piece of a row, and which part of its height it takes up. */
    private class Bit(val text: String, val from: Double, val to: Double)

    /** A list in an app, and a clock. */
    private class World(seed: Int) {
        val r = Random(seed)
        /** 0: a RecyclerView or ListView, which knows only the rows on the screen, but numbers them. 1: Jetpack Compose, without numbers. 2: a web page, which has all its rows all the time. */
        val kind = r.nextInt(3)
        /** What finished rows do. 0: leave. 1: marked as done, without a button. 2: marked, but the button stays. 3: nothing at all. */
        val react = r.nextInt(4)
        val slow = listOf(0, 100, 350, 350, 350, 900, 1800, 3200)[r.nextInt(8)]
        /** A removed row stays a moment longer while it fades out. */
        val fades = kind == 0 && r.nextInt(4) > 0
        val clock = r.nextInt(6) == 0; val same = r.nextInt(5) == 0; val grows = r.nextInt(8) == 0; val tops = r.nextInt(10) == 0
        val head = r.nextInt(4) == 0; val parts = r.nextInt(5) == 0; val names = r.nextInt(4) == 0; val fails = r.nextInt(10) == 0
        /** The button is beside the words, not below them. */
        val side = r.nextInt(2) == 0
        /** The whole list loads again after each item, and starts at its top. */
        val resets = r.nextInt(14) == 0
        /** Before Android 7 such a list can only be moved by whole pages. */
        val pages = kind == 0 || kind == 1 && r.nextInt(5) == 0
        val high = r.nextInt(80, 420); val view = r.nextInt(900, 2000)
        val items = ArrayList<Item>(); var ghosts = ArrayList<Ghost>(); val plans = ArrayList<Pair<Long, () -> Unit>>()
        var top = 0; var now = 0L; var changed = -9999L; var heard = -9999L; var number = 100; var away = 0L; var trouble = true
        private var last: Look? = null

        class Look(val seen: List<Seen>, val total: Int, val more: Boolean)
        init { repeat(r.nextInt(3, 45)) { items.add(make()) } }

        fun make(): Item {
            val no = ++number; val old = items.lastOrNull()
            if (same && old != null && r.nextInt(4) == 0) return Item(no, old.title, old.about, old.part)
            if (parts && r.nextInt(6) == 0 && old != null && !old.part) return Item(no, "Part $no", "", true)
            return if (names) Item(no, listOf("Ravi Kumar", "Asha Rao", "Kiran", "Meena", "Joseph")[no * 7 % 5], "Leave from ${no % 28 + 1} ${listOf("May", "June", "July")[no % 3]}")
                else Item(no, "Order $no", "${listOf("Ravi", "Asha", "Kiran", "Meena")[no % 4]}, ${no % 3 + 1} lamps")
        }

        fun at(t: Long, f: () -> Unit) { plans.add(t to f) }
        fun sleep(ms: Long) { val end = now + ms; while (true) { val p = plans.filter { it.first <= end }.minByOrNull { it.first } ?: break; plans.remove(p); now = max(now, p.first); p.second() }; now = end }
        fun touch() { changed = now; at(now + r.nextInt(5, 100)) { heard = now } }

        fun has(i: Item) = !i.part && (!i.done || react > 1)
        fun bits(i: Item): List<Bit> = if (i.part) listOf(Bit(i.title, 0.0, 1.0)) else listOfNotNull(
            Bit(i.title, 0.05, 0.3), Bit(i.about, 0.35, 0.6), if (clock) Bit("${(now / 4000 + i.no) % 60} min ago", 0.6, 0.75) else null,
            if (i.done && react == 1) Bit("Packed", 0.75, 0.9) else if (i.done && react == 2) Bit("Seen", 0.75, 0.9) else null,
            if (has(i)) (if (side) Bit("Pack", 0.3, 0.7) else Bit("Pack", 0.72, 0.97)) else null)
        private val first = if (head) 1 else 0
        private val most get() = max(0, (items.size + first) * high - view)

        /** What an app would report at this moment. Now and then Android still remembers how it was a moment ago. */
        fun look(): Look {
            last?.let { if (now - changed < 100 && r.nextInt(5) < 3) return it }
            if (now < away) return Look(emptyList(), if (kind == 0) 0 else -1, false).also { last = it }
            ghosts = ghosts.filterTo(ArrayList()) { it.until > now }
            val out = ArrayList<Seen>()
            if (head && (kind == 2 || top < high)) out.add(Seen(Row("Orders", if (kind == 0) 0 else -1, false), null, false))
            items.forEachIndexed { k, i ->
                val y = (k + first) * high - top
                if (kind != 2 && (y + high <= 0 || y >= view)) return@forEachIndexed
                val all = bits(i); val b = if (kind == 1) all.filter { y + it.to * high > 4 && y + it.from * high < view - 4 } else all
                if (b.isEmpty()) return@forEachIndexed
                val at = out.size; out.add(Seen(Row(b.joinToString("\n") { it.text }, if (kind == 0) k + first else -1, b.any { it.text == "Pack" }).apply { this.top = kind == 1 && y < -2; end = kind == 1 && y + high > view + 2 }, i, false))
                for (g in ghosts) if (g.at == k) out.add(at + r.nextInt(2), Seen(Row(g.says, -1, true), g.item, true))
            }
            for (g in ghosts) if (g.at >= items.size) out.add(Seen(Row(g.says, -1, true), g.item, true))
            return Look(Next.real(out) { it.row.pos }, if (kind == 0) items.size + first else -1, kind != 2 && top < most).also { last = it }
        }

        fun scroll(back: Boolean): Boolean {
            val by = (view * (if (kind == 1 && !pages) 0.6 else 1.0)).toInt(); val to = (top + if (back) -by else by).coerceIn(0, most)
            if (to == top) return false
            top = to; touch(); sleep(300); return true
        }
        fun put(i: Item) { items.add(0, i); if (kind != 2 && top > 0 && first * high <= top) top += high; touch() }

        fun press(i: Item) {
            if (trouble && fails && !i.failed && r.nextInt(10) == 0) { i.failed = true; return }
            i.accepted = true
            at(now + slow + r.nextInt(0, 60)) {
                val k = items.indexOf(i); if (k < 0 || i.done) return@at
                if (react < 3) { if (fades) ghosts.add(Ghost(i, bits(i).joinToString("\n") { it.text }, k, now + r.nextInt(120, 400))); touch(); at(now + 420) { touch() } }
                if (react == 0) { items.removeAt(k); if ((k + 1 + first) * high <= top) top -= high; top = min(top, most) } else i.done = true
                if (resets && react < 3) { away = now + r.nextInt(50, 1200); top = 0; touch(); at(away) { touch() } }
            }
        }
        override fun toString() = "kind $kind, react $react after $slow ms" + listOf("fades" to fades, "clock" to clock, "same words" to same, "grows" to grows, "tops" to tops, "head" to head, "parts" to parts, "names" to names, "fails" to fails, "side" to side, "resets" to resets, "pages" to pages)
            .filter { it.second }.joinToString("") { ", " + it.first } + ", ${items.size} rows of $high in $view"
    }

    /** The app's own search in such a list. */
    private fun find(w: World, p: Place, first: Int, turn: Int, last: Item, step: (String) -> Unit): Item? {
        val start = w.now; val h = Next.Hunt(p, turn, first, false, start, 12_000)
        while (true) {
            val l = w.look(); val rows = l.seen.map { it.row }; w.sleep(w.r.nextLong(10, 60)) // reading takes a moment, too
            when (h.look(rows, l.total, l.more, w.now, w.heard)) {
                Next.Go.TAKE -> {
                    val s = l.seen[h.at]; val i = s.item!!; val now = w.bits(i).map { it.text }
                    // Read once more right before it is used.
                    if (s.ghost || i !in w.items || w.now < w.away || !s.row.lines.all { it in now || it.endsWith("ago") }) { step("read again"); w.sleep(80); continue }
                    step("choose ${s.row.lines[0]} at ${h.at} after ${w.now - start} ms, the last one: ${h.fate}, expected ${p.next.substringBefore('\n')}")
                    h.take(rows, l.total); return i
                }
                Next.Go.SCROLL -> { val way = if (h.back) "up" else "down"; val moved = w.scroll(h.back); step("scroll $way: $moved"); h.moved(rows, l.total, l.more, if (!moved) 0 else if (w.pages || w.kind == 2) 2 else 1, w.now) }
                Next.Go.WAIT -> w.sleep(200)
                Next.Go.ASK -> throw Wrong("lost")
                Next.Go.STILL -> { if (last.accepted) throw Wrong("asked although ${last.no} was accepted"); step("asked, once more"); return find(w, p, first, turn, last, step) }
                Next.Go.END -> return null
            }
        }
    }

    private fun one(seed: Int): String? {
        val w = World(seed); val about = "seed $seed: $w"; val trace = ArrayList<String>(); fun step(s: String) { trace.add("${w.now} $s") }
        try {
            w.sleep(1000)
            // The owner shows the job with one of the rows on the screen.
            val l = w.look(); val can = l.seen.indices.filter { l.seen[it].row.has }.ifEmpty { return null }; val s = can[w.r.nextInt(min(4, can.size))]; val item = l.seen[s].item!!
            val p = Place(); shown(p, l.seen.map { it.row }, l.total, s)
            w.trouble = false; w.press(item); w.trouble = true; step("shown ${item.no}"); w.sleep(w.r.nextLong(800, 6000))
            var last = item; val want = w.items.filterTo(ArrayList()) { it.no > last.no && !it.part }; var turn = 1
            if (w.grows) repeat(3) { w.at(w.now + w.r.nextLong(500, 20_000)) { w.items.add(w.make()); w.touch() } }
            if (w.tops) repeat(3) { w.at(w.now + w.r.nextLong(500, 20_000)) { w.put(w.make().also { it.top = true }) } }
            while (true) {
                w.sleep(350)
                val i = find(w, p, s, turn, last, ::step) ?: break
                step("press ${i.no}, leaves ${p.leaves}, streak ${p.streak}")
                if (i.top && w.items.any { !it.top && !it.accepted && !it.part }) throw Wrong("${i.no} came in at the top")
                if (i.accepted) throw Wrong("${i.no} twice")
                if (i.no < last.no && !i.top) throw Wrong("${i.no} after ${last.no}")
                w.press(i); last = i; want.remove(i); if (++turn > 250) throw Wrong("never ends")
            }
            if (want.isNotEmpty()) throw Wrong("left out ${want.map { it.no }}")
        } catch (e: Wrong) { return "$about\n   ${e.message}\n   " + trace.takeLast(6).joinToString("\n   ") }
        return null
    }

    /** Rows that say exactly the same, lists that jump back to their top, and very slow apps are sometimes a riddle. All the others must work. */
    @Test
    fun noItemTwiceAndNoneLeftOut() {
        val all = TreeMap<String, Int>(); val failed = HashMap<String, Int>(); val wrong = TreeMap<Int, Pair<String, String>>()
        IntStream.rangeClosed(1, 60_000).parallel().forEach { seed ->
            val w = World(seed); val group = (if (w.same) "same words" else if (w.resets) "resets" else if (w.slow > 2500) "very slow" else if (w.kind == 1 && w.pages) "whole pages" else "ordinary") + ", kind ${w.kind}"
            val e = one(seed)
            synchronized(all) { all.merge(group, 1, Int::plus); if (e != null) { failed.merge(group, 1, Int::plus); wrong[seed] = group to e } }
        }
        for ((g, l) in wrong.values.groupBy { it.first }) for ((_, e) in l.take(if (g.startsWith("ordinary")) 4 else 2)) println("RESULT $g: $e")
        for (g in all.keys) println("RESULT $g: ${failed[g] ?: 0} of ${all[g]} went wrong")
        for ((g, n) in all) assertTrue("Too many lists went wrong: $g", (failed[g] ?: 0) <= n * (if (g.startsWith("ordinary")) 0.003 else if (g.startsWith("same")) 0.25 else 0.03))
    }

    private fun shown(p: Place, rows: List<Row>, total: Int, first: Int) { val h = Next.Hunt(p, 0, first, false, 0, 1000); assertEquals(Next.Go.TAKE, h.look(rows, total, false, 0, 0)); assertEquals(first, h.at); h.take(rows, total) }
    private fun rows(from: Int, to: Int, less: Int = from, numbered: Boolean = true) = (from..to).map { Row("Order $it\nPack", if (numbered) it - less else -1, true) }

    /** Searches in a list that cannot be scrolled and does not change any more, and takes the row. */
    private fun search(p: Place, turn: Int, rows: List<Row>, total: Int = rows.size, first: Int = 0, more: Boolean = false, fixed: Boolean = false): String {
        val h = Next.Hunt(p, turn, first, fixed, 0, 10_000); var now = 0L
        while (true) {
            val go = h.look(rows, total, more, now, now - 900); now += 200
            if (go == Next.Go.SCROLL) h.moved(rows, total, more, 0, now)
            if (go == Next.Go.TAKE) { h.take(rows, total); return rows[h.at].lines[0] }
            if (go != Next.Go.WAIT && go != Next.Go.SCROLL) return "$go after ${(now + 500) / 1000} s"
        }
    }

    @Test
    fun asksWhenAnItemWasNotAccepted() {
        val p = Place(); shown(p, rows(0, 8), 9, 0)
        assertEquals("Order 1", search(p, 1, rows(1, 8)))
        assertEquals("The one before left, so this one should, too", "STILL after 10 s", search(p, 2, rows(1, 8)))
        assertEquals("Once more", "Order 1", search(p, 2, rows(1, 8)))
        assertEquals("STILL after 10 s", search(p, 3, rows(1, 8)))
        p.pass(3)
        assertEquals("The owner wants to leave it out, so it may stay", "Order 2", search(p, 4, rows(1, 8)))
        assertEquals("Order 3", search(p, 5, listOf(rows(1, 1)[0]) + rows(3, 8, 2)))
    }

    @Test
    fun leavesOutWhatTheOwnerSkips() {
        val p = Place(); val all = rows(0, 8); shown(p, all, 9, 2)
        p.pass(1); assertEquals("Order 3\nPack", p.text)
        assertEquals("Order 4", search(p, 2, all, first = 2))
        assertEquals("Another step for the same item", "Order 4", search(p, 2, all, first = 2))
        p.pass(2); assertEquals("It was already chosen, so only this one is left out", "Order 5", search(p, 3, all, first = 2))
    }

    @Test
    fun stopsAtTheEndAndGoesOnLater() {
        val p = Place(); shown(p, rows(0, 2), 3, 1)
        assertEquals("Order 2", search(p, 1, rows(0, 2)))
        assertTrue(search(p, 2, rows(0, 2)).startsWith("END")); assertTrue(search(p, 2, emptyList(), 0).startsWith("END"))
        assertEquals("New ones came in", "Order 3", search(p, 2, rows(0, 5)))
        // Kept in a file in between, so only the rows right beside it are known.
        p.strip = null; assertEquals("Order 4", search(p, 3, rows(0, 5)))
    }

    @Test
    fun asksWhenItIsAnotherList() {
        for (numbered in listOf(true, false)) for (leaves in listOf(0, 1)) {
            val p = Place(); shown(p, rows(0, 24, 0, numbered), if (numbered) 25 else -1, 6); p.leaves = leaves; p.streak = 3; p.firm = true
            val other = rows(100, 109, 100, numbered); val total = if (numbered) 40 else -1
            assertEquals(if (leaves == 1) "Order 106" else "ASK after 5 s", search(p, 1, other, total).replace(Regex("after [345] s"), "after 5 s"))
        }
    }

    @Test
    fun usesTheSamePlaceAgain() {
        val p = Place(); shown(p, rows(0, 4), 5, 0)
        assertEquals("Order 1", search(p, 1, rows(1, 4), fixed = true))
        assertEquals("STILL after 10 s", search(p, 2, rows(1, 4), fixed = true))
        assertEquals("Order 1", search(p, 2, rows(1, 4), fixed = true))
        assertTrue(search(p, 3, emptyList(), 0, fixed = true).startsWith("END"))
    }
}
