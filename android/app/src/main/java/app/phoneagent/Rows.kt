package app.phoneagent

import android.graphics.Rect
import android.view.accessibility.AccessibilityNodeInfo
import java.util.Collections
import java.util.concurrent.ConcurrentHashMap
import kotlin.math.max

/**
 * Many newer apps and websites put all the pieces of a list side by side, without saying which ones belong to one item.
 * This puts the items back together by where the pieces are on the screen: the widest gaps are the ones between items.
 */
object Rows {
    private class Piece(val node: Node, val at: Int, val box: Rect, val marks: Set<String>)
    /** How far apart the items of a list were. Tells where the last one ends, when there is nothing left to compare it with. */
    private val gaps = ConcurrentHashMap<String, Int>()
    /** The same for the lists that are open now. Once all their items on the screen are done, there may be no button left to go by. */
    private val lists = Collections.synchronizedMap(object : LinkedHashMap<AccessibilityNodeInfo, Int>() { override fun removeEldestEntry(e: MutableMap.MutableEntry<AccessibilityNodeInfo, Int>) = size > 40 })
    private const val MANY = 60

    /** Buttons are recognised by name, or by their place in the row when they have none. */
    private fun mark(n: Node) = "${n.cls}|${n.id}|" + n.name.ifEmpty { "@${n.box.left / 16}+${n.box.width() / 16}" }

    /** Call it for a control whose parts are all known. */
    fun gather(p: Node) {
        val own = HashSet<String>()
        if (p.tappable && !p.editable && !p.picker) own.add(mark(p))
        for (k in p.kids) { own.addAll(k.marks); if (own.size > MANY) break }
        p.marks = if (own.size > MANY || own.isEmpty()) emptySet() else own
        if (p.kids.size < 3 || p.cls.endsWith("ListView") || p.cls.endsWith("RecyclerView") || p.cls.endsWith("GridView")) return

        val seen = HashMap<String, Int>(); for (k in p.kids) for (m in k.marks) seen[m] = (seen[m] ?: 0) + 1
        val before = lists[p.info]; if (seen.isEmpty() && before == null) return
        val list = "${p.info.packageName}|${p.cls}|${p.id}|"; val least = if (Screen.isList(p)) 2 else 3
        val twins = seen.filter { (m, n) -> n >= least || gaps.containsKey(list + m) }.keys
        if (twins.isEmpty() && before == null) return
        // Each of them already sits in a row that says more than the button does. Then the app itself knows its rows.
        val with = p.kids.filter { k -> k.marks.any { it in twins } }
        if (with.isNotEmpty() && with.count { !bare(listOf(it)) } * 2 >= with.size) return

        val all = ArrayList<Piece>(); val lost = ArrayList<Pair<Int, Node>>()
        p.kids.forEachIndexed { i, k -> val b = k.place(); if (b.isEmpty) lost.add(i to k) else all.add(Piece(k, i, b, k.marks.filterTo(HashSet()) { it in twins })) }
        if (lost.size * 3 > p.kids.size) return
        var narrow = Int.MAX_VALUE
        val alone = twins.all { (seen[it] ?: 0) < 2 }; val usual = twins.mapNotNull { gaps[list + it] }.minOrNull() ?: before ?: 1
        val groups = if (alone) split(all, true, usual * 9 / 10)?.map { it.first } ?: return
            else cut(all) { narrow = minOf(narrow, it) } ?: return
        val rows = join(groups.sortedBy { g -> g.minOf { it.at } })
        if (rows.none { it.size > 1 }) return
        if (!alone && narrow < Int.MAX_VALUE) for (m in twins) gaps[list + m] = max(1, narrow)
        lists[p.info] = if (!alone && narrow < Int.MAX_VALUE) max(1, narrow) else usual

        val kids = rows.map { g -> g.minOf { it.at } to g.sortedBy { it.at }.map { it.node } }.map { (at, g) -> at to if (g.size == 1) g[0] else Node(p.info, p, g) } + lost
        p.kids.clear(); kids.sortedBy { it.first }.mapTo(p.kids) { it.second }
    }

    /** Says nothing but what its buttons say. */
    private fun bare(g: List<Node>): Boolean {
        val names = HashSet<String>(); for (n in g) n.each { if (it.tappable && !it.editable && !it.picker) names.add(it.name) }
        return g.all { n -> n.says.split('\n').all { it == "" || it in names } }
    }

    private fun twice(g: List<Piece>): Boolean { val met = HashSet<String>(); return g.any { p -> p.marks.any { !met.add(it) } } }

    /** Cuts at the widest gaps, again and again, until no button is there twice. */
    private fun cut(g: List<Piece>, used: (Int) -> Unit): List<List<Piece>>? {
        if (!twice(g)) return listOf(g)
        for (down in booleanArrayOf(true, false)) {
            val parts = split(g, down) ?: continue
            if (down) used(parts.drop(1).minOf { it.second })
            return parts.flatMap { cut(it.first, used) ?: return null }
        }
        return null
    }

    /** The parts, each with the gap before it. [least]: cut at every gap from this size, instead of only the widest. */
    private fun split(g: List<Piece>, down: Boolean, least: Int = -1): List<Pair<List<Piece>, Int>>? {
        fun from(p: Piece) = if (down) p.box.top else p.box.left
        fun to(p: Piece) = if (down) p.box.bottom else p.box.right
        val bands = ArrayList<Pair<ArrayList<Piece>, Int>>(); var end = 0
        for (p in g.sortedBy(::from)) {
            if (bands.isEmpty() || from(p) >= end - 3) { bands.add(arrayListOf(p) to if (bands.isEmpty()) 0 else max(0, from(p) - end)); end = to(p) }
            else { bands.last().first.add(p); end = max(end, to(p)) }
        }
        if (bands.size < 2) return null
        val edge = if (least >= 0) least else bands.drop(1).maxOf { it.second } - 3
        val parts = ArrayList<Pair<ArrayList<Piece>, Int>>()
        for ((b, gap) in bands) if (parts.isEmpty() || gap >= edge) parts.add(ArrayList(b) to gap) else parts.last().first.addAll(b)
        return parts.takeIf { it.size > 1 }
    }

    /** With the same gap everywhere, only the order is left to go by: the words come first, then the button that belongs to them. */
    private fun join(groups: List<List<Piece>>): List<List<Piece>> {
        val with = groups.filter { g -> g.any { it.marks.isNotEmpty() } }
        if (with.count { g -> bare(g.map { it.node }) } * 2 <= with.size) return groups
        val out = ArrayList<List<Piece>>(); var now = ArrayList<Piece>()
        for (g in groups) { now.addAll(g); if (g.any { it.marks.isNotEmpty() }) { out.add(now); now = ArrayList() } }
        for (p in now) out.add(listOf(p))
        return out
    }
}
