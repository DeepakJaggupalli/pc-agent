package app.phoneagent

import java.util.TreeMap
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min

/** One row of a list as it was at one look. [pos]: its number in the whole list, if the app tells it. [has]: it has the button or box that the job needs. */
class Row(val says: String, val pos: Int, val has: Boolean) {
    val lines = says.split('\n')
    val words: Set<String> = lines.toHashSet()
    /** It starts above, or ends below, what is on the screen, so some of its words may be missing. */
    var top = false
    var end = false
    /** This job has finished it. */
    var done = false
}

/**
 * What is remembered of a list: rows by their places, the finished one ([me], null once it has gone) and the first place that is still to do ([start]).
 * [loose]: only the rows right beside it are known, and there may be others in between.
 */
class Strip(val rows: TreeMap<Int, Row>, val me: Int?, val start: Int, val numbered: Boolean, val total: Int, val loose: Boolean = false)

/**
 * Chooses the row for the next item. Lists change while a job works on them: finished rows leave, are marked as done or stay as they were, at once or a moment later,
 * new ones come in, and most lists only know the rows that are on the screen. So the place is recognised by the rows around it, and never just counted.
 */
object Next {
    /** Nothing is sure yet: look again in a moment. */
    private const val WAIT = -1
    /** The finished row is still there as it was, although the ones before it left or lost their button. */
    private const val STILL = -2
    /** There is no such row on the screen. */
    private const val NONE = -3
    /** Nothing in the whole list is known, so nobody can tell which one is next. */
    private const val LOST = -4

    enum class Fate { UNKNOWN, SAME, CHANGED, LEFT }

    /** One way in which the remembered rows can be the ones of now: they moved by [by] places, and the finished one has [left] or not. [sure]: how much of [sum] comes from the rows themselves. */
    internal class Fit(val left: Boolean, val by: Int, val sum: Double, val sure: Double, val hits: Int, val fate: Fate, val start: Int, val me: Int?, val fresh: Boolean = false)

    /** What to do after a look at the list: use the row, look again in a moment, scroll, ask whether it is the right list, tell that the last item was not accepted, or stop because there is no such row. */
    enum class Go { TAKE, WAIT, SCROLL, ASK, STILL, END }

    /**
     * One search for the row of item [turn]. The app looks at the list again and again, and each look says what to do next.
     * [first]: the row the job was shown with. [fixed]: always use that one. All times are in milliseconds.
     */
    class Hunt(private val p: Place, private val turn: Int, private val first: Int, private val fixed: Boolean, private val start: Long, private val most: Long) {
        internal var strip: Strip? = null
        internal var best: Fit? = null
        /** The place was known before the list was scrolled, so everything further down is new. */
        internal var known = false
        internal var scrolled = false
        /** Scrolled by a whole page, so that nothing of it may be left on the screen. */
        internal var jumped = false
        internal var far = 0.0
        /** The list was searched to its end. */
        internal var over = fixed
        /** What became of the finished row. */
        internal var fate = Fate.UNKNOWN

        /** The row to use. */
        var at = -1; private set
        /** The list has to be scrolled up. */
        var back = false; private set
        /** It is another step for the same item. */
        val again = turn == p.turn && p.text != ""
        private var scrolls = 0
        private var count = -2
        private var until = start + most
        private var calm = start
        private var full = start
        private var empty = false
        private var seen: Set<String>? = null
        private var top = false

        fun late(now: Long) = now > until
        private fun forget() { strip = null; best = null; known = false; scrolled = false; jumped = false; far = 0.0; over = fixed; fate = Fate.UNKNOWN; back = false }

        /** [total]: how many rows the whole list has, -1 if that is not known. [more]: it can be scrolled further. [heard]: when something on the screen changed last. */
        fun look(rows: List<Row>, total: Int, more: Boolean, now: Long, heard: Long, loading: Boolean = false): Go {
            val waited = (now - start) / 1000.0; val n = if (total >= 0) total else rows.size
            if (n != count) { count = n; calm = now }
            // It is loading again, or everything is done.
            if (rows.isEmpty()) { empty = true; return if (now - full > (if (loading) 10_000 else 2500)) Go.END else Go.WAIT }
            full = now
            // The app loaded the list again, or went back to its top. Then nothing that was found out by scrolling is true any more.
            val keys = rows.mapTo(HashSet()) { r -> r.lines.joinToString("\n") { if (moving.containsMatchIn(it)) bare(it) else it } }; val old = seen
            if (scrolled && (empty || old != null && keys.none { it in old })) { forget(); calm = now; until = max(until, now + 8000) }
            empty = false; seen = keys
            val k = if (top) rows.indexOfFirst { it.has }.let { if (it < 0) NONE else it }
                else if (fixed) (if (turn == p.turn + 1 && p.text != "" && !p.redo && !p.passed && rows.getOrNull(first)?.says == p.text) STILL else if (rows.getOrNull(first)?.has == true) first else NONE)
                // For a moment after a change, a list does not know its own numbers.
                else if (p.pos >= 0 && rows.all { it.pos < 0 } && waited < 2.5) WAIT
                else pick(rows, total, more, p, turn, first, waited, now - heard, this)
            if (k >= 0) { at = k; return Go.TAKE }
            if (k == LOST) return Go.ASK
            if (k == NONE && waited > 0.6 && (now - heard > 400 || waited > 4)) {
                // Once its place is known, the next one can only be further down.
                if (!over && scrolls < 80) { if (best != null) back = false; return Go.SCROLL }
                if (now - calm > (if (loading) 10_000 else 1500)) return Go.END
            }
            if (now <= until) return Go.WAIT
            if (k != STILL) return Go.END
            p.redo = true
            return Go.STILL
        }

        /** The list was scrolled. [how]: 0 not at all, 1 a bit, 2 by a whole page. [rows], [total] and [more] are from before. */
        fun moved(rows: List<Row>, total: Int, more: Boolean, how: Int, now: Long) {
            keep(rows, total, how, how == 2 && more)
            if (how > 0) { seen = null; scrolls++; until = max(until, now + 4000) } else if (!back && !known) back = true else over = true
        }

        /** Takes what is known along to the next part of the list. */
        private fun keep(rows: List<Row>, total: Int, how: Int, jump: Boolean) {
            scrolled = true; jumped = jump; known = best != null; far = if (how == 0) 0.0 else (if (back) 1 else -1) * rows.size * (if (jump) 1.0 else 0.6)
            val b = best ?: return
            val m = strip ?: strip(p); val numbered = m.numbered && allNumbered(rows); val now = TreeMap<Int, Row>()
            if (!b.fresh) for ((q, r) in m.rows) if (!b.left || q != m.me) now[q + b.by - if (b.left && q > m.me!!) 1 else 0] = r
            if (rows.isNotEmpty()) {
                val low = if (numbered) rows[0].pos else 0; val high = if (numbered) rows.last().pos else rows.size - 1
                for (q in now.keys.toList()) if (q in low..high) now.remove(q)
                rows.forEachIndexed { j, r -> now[if (numbered) r.pos else j] = r }
            }
            strip = Strip(now, b.me, max(b.start, 0), numbered, total)
        }

        /** The owner says that this is the right list, although nothing in it is known. */
        fun fromTop(now: Long) { forget(); top = true; seen = null; scrolls = 0; until = now + most }

        /** Remembers the row at [at] and what is around it. Call it when the row is really going to be used. */
        fun take(rows: List<Row>, total: Int) {
            val numbered = allNumbered(rows)
            if (top) { p.leaves = -1; p.streak = -1; p.firm = false } else if (!fixed) learn(rows, numbered)
            p.take(rows, at, total, numbered); p.turn = turn
        }

        /** What became of the last row tells what to expect from the next ones. */
        private fun learn(rows: List<Row>, numbered: Boolean) {
            val b = best ?: return; if (b.fresh) return
            val m = strip ?: strip(p); val known = m.numbered && numbered
            fun now(place: Int?) = if (place == null) null else if (known) rows.firstOrNull { it.pos == place } else rows.getOrNull(place)
            if (turn == p.turn + 1 && !scrolled && !p.redo && !p.passed) when (fate) {
                Fate.LEFT -> { p.leaves = 1; p.streak = max(0, p.streak) + 1; p.firm = true }
                Fate.CHANGED -> { p.leaves = 0; p.streak = max(0, p.streak) + 1; p.firm = now(b.me)?.has == false }
                Fate.SAME -> { p.leaves = 0; p.streak = 0; p.firm = false }
                Fate.UNKNOWN -> {}
            }
            // Those that were finished before keep that mark.
            for ((q, r) in m.rows) if ((r.done || q == m.me) && !(b.left && q == m.me)) now(q + b.by)?.let { if (it.says == r.says || it.lines[0] == r.lines[0]) it.done = true }
        }
    }

    /** Leaves out rows that are still fading out after they were removed or replaced. They have no number any more, while all the others have one. */
    fun <T> real(rows: List<T>, pos: (T) -> Int): List<T> { val n = rows.count { pos(it) >= 0 }; return if (n * 2 > rows.size && n < rows.size) rows.filter { pos(it) >= 0 } else rows }

    // ---- comparing rows ----

    /** Words that count on by themselves, such as "2 minutes ago". */
    private val moving = Regex("""(^|\D)\d+\s*(s|secs?|seconds?|m|mins?|minutes?|h|hrs?|hours?|d|days?|w|weeks?|months?|years?)\b(\s+ago)?|\b(just )?now\b""", RegexOption.IGNORE_CASE)
    private val digits = Regex("""\d+""")
    private fun bare(s: String) = digits.replace(s, "#")

    /** It says the same, apart from words that count on by themselves. */
    fun same(a: List<String>, b: List<String>) = a == b || a.size == b.size && a.indices.all { a[it] == b[it] || bare(a[it]) == bare(b[it]) && moving.containsMatchIn(a[it]) }
    private fun still(a: Row, b: Row) = a.says == b.says || a.has == b.has && a.lines.size == b.lines.size && a.lines.indices.all { a.lines[it] == b.lines[it] || bare(a.lines[it]) == bare(b.lines[it]) }

    /** How much alike two rows are, from -0.5 to 1. Words that only one row has say much, words that all rows have say nothing. */
    private class Liker(a: Collection<Row>, b: Collection<Row>) {
        private val inA = count(a); private val inB = count(b); private val known = HashMap<String, Double>()
        private fun count(l: Collection<Row>) = HashMap<String, Int>().also { c -> for (r in l) for (x in r.words) c[x] = (c[x] ?: 0) + 1 }
        private fun weight(x: String) = known[x] ?: (if (x == "") 0.0 else (if (moving.containsMatchIn(x)) 0.2 else 1.0) / max(max(inA[x] ?: 0, inB[x] ?: 0), 1)).also { known[x] = it }

        fun like(x: Row, y: Row): Double {
            if (x.says == y.says) return if (x.says == "") 0.0 else 1.0
            var both = 0.0; var inX = 0.0; var inY = 0.0; var onlyX = 0.0; var onlyY = 0.0
            for (l in x.words) { val k = weight(l); inX += k; if (l in y.words) both += k else onlyX = max(onlyX, k) }
            for (l in y.words) { val k = weight(l); inY += k; if (l !in x.words) onlyY = max(onlyY, k) }
            val least = min(inX, inY); if (least < 0.3) return 0.0
            val part = both / least
            if (part >= 0.7) return 0.9 * min(1.0, both) * (0.4 + 0.6 * both / max(inX, inY))
            // Each of them has words of its own, such as another name: two different items.
            return if (part < 0.45 || onlyX >= 0.5 && onlyY >= 0.5) -0.5 else 0.0
        }
    }

    // ---- where are the remembered rows now? ----

    private fun strip(p: Place): Strip {
        p.strip?.let { return it }
        val rows = TreeMap<Int, Row>(); val at = if (p.pos >= 0) p.pos else p.index; val me = if (p.text != "") at else null
        if (p.above != "") rows[at - 1] = Row(p.above, -1, false)
        if (me != null) rows[at] = Row(p.text, p.pos, true)
        if (p.next != "") rows[at + 1] = Row(p.next, -1, true)
        return Strip(rows, me, if (me != null) at + 1 else at, p.pos >= 0, p.count, true)
    }

    private fun allNumbered(rows: List<Row>) = rows.isNotEmpty() && rows.all { it.pos >= 0 }

    /** All the ways in which the remembered rows can be the ones of now, best first. */
    private class Match(m: Strip, val rows: List<Row>, total: Int, more: Boolean, p: Place, h: Hunt) {
        val numbered = m.numbered && allNumbered(rows)
        fun place(j: Int) = if (numbered) rows[j].pos else j
        private val at = HashMap<Int, Int>().also { for (j in rows.indices) it[place(j)] = j }
        fun row(place: Int?) = if (place == null) null else at[place]
        fun index(place: Int): Int { var k = 0; while (k < rows.size && place(k) < place) k++; return k }

        private val places = m.rows.keys.toIntArray(); private val old = m.rows.values.toList()
        val liker = Liker(old, rows)
        private val seen = Array(old.size) { DoubleArray(rows.size) { Double.NaN } }
        private fun like(i: Int, j: Int): Double { val v = seen[i][j]; return if (v.isNaN()) liker.like(old[i], rows[j]).also { seen[i][j] = it } else v }
        val fits: List<Fit>

        init {
            val moves = linkedSetOf(0)
            for (i in old.indices) for (j in rows.indices) { val by = place(j) - places[i]; if (abs(by) <= 100 && like(i, j) > 0) { moves.add(by); if (m.me != null && places[i] > m.me) moves.add(by + 1) } }
            fits = (if (m.me != null) listOf(false, true) else listOf(false)).flatMap { left -> moves.map { fit(m, it, left, total, more, p, h) } }.sortedByDescending { it.sum }
        }

        private fun fit(m: Strip, by: Int, left: Boolean, total: Int, more: Boolean, p: Place, h: Hunt): Fit {
            var sum = 0.0; var hits = 0; var fate = Fate.UNKNOWN; var short = false
            val near = m.me?.toDouble() ?: (m.start - 0.5); val last = if (rows.isEmpty()) -1 else place(rows.size - 1)
            // Rows at the edge of the screen may be cut off, so a difference there says less.
            fun edge(j: Int) = if (!numbered && (j == 0 || j == rows.size - 1)) 0.4 else 1.0
            // Rows that were finished earlier may leave a moment later. Then the ones above them moved less.
            var late = 0
            for (i in old.indices.reversed()) {
                val q = places[i]; if (q >= near) continue
                val j = at[q + by + late] ?: continue; val v = like(i, j); val w = 1 / (1 + 0.1 * (near - q))
                if (v > 0) { sum += w * v; hits++ } else if (old[i].done) { late++; sum -= if (p.leaves == 1) 0.1 else if (p.leaves == 0) 0.5 else 0.3 } else sum += w * v * edge(j)
            }
            for (i in old.indices) {
                val q = places[i]; if (q < near) continue
                if (q == m.me) {
                    if (left) continue
                    val j = at[q + by]
                    if (j == null) { if (q + by > last && !more) sum -= 0.6; continue }
                    val v = like(i, j)
                    if (v > 0) { sum += v; hits++; fate = if (v == 1.0 || still(old[i], rows[j])) Fate.SAME else Fate.CHANGED } else { sum += v * if (rows[j].has) 1.0 else 0.3; fate = Fate.CHANGED }
                    continue
                }
                val to = q + by - if (left) 1 else 0; val j = at[to]
                if (j == null) { if (to > last && !more && !short && !m.loose) { short = true; sum -= 0.4 }; continue }
                val v = like(i, j); val w = 1 / (1 + 0.1 * (q - near))
                if (v > 0) { sum += w * v; hits++ } else if (!m.loose) sum += w * v * edge(j)
            }
            sum -= if (numbered || !more && !h.scrolled) 0.15 * min(6, abs(by)) else if (!h.scrolled) 0.1 * min(3, abs(by)) else if (h.known && more) 0.12 * min(5.0, abs(by - h.far)) else 0.0
            if (numbered && total >= 0 && m.total >= 0) { val d = total - m.total - by + if (left) 1 else 0; if (d != 0) sum -= if (m.me == null) 0.3 else if (d < 0) 1.2 else 0.8 }
            val sure = sum
            if (m.me != null) { val k = 0.25 * p.streak.coerceIn(0, 3); if (p.leaves == 1 && left) sum += k else if (p.leaves == 0 && !left) sum += max(k, 0.4) }
            return Fit(left, by, sum, sure, hits, if (left) Fate.LEFT else fate, m.start + by - if (left) 1 else 0, if (m.me != null && !left) m.me + by else null)
        }
    }

    // ---- choosing ----

    /** The place of the row for item [turn] in [rows], or one of the numbers above. [waited]: seconds since the search began. [quiet]: milliseconds since anything on the screen changed. */
    private fun pick(rows: List<Row>, total: Int, more: Boolean, p: Place, turn: Int, first: Int, waited: Double, quiet: Long, h: Hunt): Int {
        fun from(i: Int): Int { for (k in max(0, i) until rows.size) if (rows[k].has) return k; return NONE }
        val again = turn == p.turn && (p.text != "" || turn > 0); val slow = waited >= 2.5
        h.best = null; h.fate = Fate.UNKNOWN
        // Started again from the first item, or jumped to another one.
        if (!again && turn != p.turn + 1) return from(if (p.leaves == 1 || turn == 0) first else first + turn)
        val m = h.strip ?: strip(p); val a = Match(m, rows, total, more, p, h); val best = a.fits.firstOrNull()

        if (best == null || best.hits == 0 || best.sure < if (h.known) 0.5 else if (best.by == 0 && !h.scrolled) 0.6 else if (a.numbered) 0.7 else 1.0) {
            if (again) return if (!slow) WAIT else if (!h.scrolled && rows.getOrNull(p.index)?.has == true) p.index else NONE
            if (h.known && (a.numbered || h.jumped)) {
                // The next part of the list. Its first row may be the rest of the last one from before.
                val gone = if (a.numbered && total >= 0 && m.total >= 0) min(0, total - m.total) else 0
                val cut = !a.numbered && rows.firstOrNull()?.top == true && m.rows.lastEntry()!!.let { it.value.end && it.value.has && it.key < m.start }
                val start = if (a.numbered) m.start + gone else if (cut) 1 else 0
                h.best = Fit(false, gone, 0.0, 0.0, 0, Fate.UNKNOWN, start, null, !a.numbered)
                return from(a.index(start))
            }
            if (!slow && !h.scrolled) return WAIT
            // If most of these rows should be known but none is, it is another list. Then the numbers say nothing.
            if (a.numbered && (p.leaves == 1 || m.loose || rows.count { it.says != "" && m.rows[it.pos]?.says.orEmpty() != "" } * 2 <= rows.size)) {
                val start = if (p.leaves == 1 || total >= 0 && total < p.count) p.pos else p.pos + 1
                h.best = Fit(false, 0, 0.0, 0.0, 0, Fate.UNKNOWN, start, null)
                val j = from(a.index(start)); if (j != NONE || !h.over) return j
            }
            // Only one at a time fits on the screen.
            if (m.rows.size <= 1) return from(p.index)
            return if (!h.over) NONE else if (p.leaves == 1) from(p.index) else LOST
        }

        h.best = best; h.fate = best.fate
        val me = a.row(best.me); val mine = me != null && rows[me].has
        if (again || p.redo && mine) return if (mine) me!! else if (slow) NONE else WAIT
        if (h.fate == Fate.SAME && !p.passed && !h.scrolled) {
            if (p.firm && (p.leaves == 1 || p.streak >= 3)) return STILL
            if (p.streak != 0 && !slow) return WAIT
        }
        val j = from(a.index(best.start))
        // Another reading of it leads to another row, and is nearly as good.
        if (!slow && !h.scrolled && a.fits.any { it.hits > 0 && best.sum - it.sum < 0.25 && from(a.index(it.start)) != j }) return WAIT
        if (h.scrolled) return j
        if (j == NONE) return if (p.next != "" && !slow) WAIT else NONE
        if (p.next == "") return if (quiet >= 250 && waited >= 0.3 || slow) j else WAIT
        // If it is not the expected one, or that one has no button right now, give the list a moment.
        return if (slow || rows[j].says == p.next || a.liker.like(Row(p.next, -1, true), rows[j]) > 0) j else WAIT
    }

    /** What to remember of a list for the row at [j]. */
    fun around(rows: List<Row>, j: Int, total: Int): Strip {
        val numbered = allNumbered(rows); val keep = TreeMap<Int, Row>()
        for (k in max(0, j - 20) until min(rows.size, j + 40)) keep[if (numbered) rows[k].pos else k] = rows[k]
        val at = if (numbered) rows[j].pos else j
        return Strip(keep, at, at + 1, numbered, total)
    }
}
