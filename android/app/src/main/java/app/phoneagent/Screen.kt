package app.phoneagent

import android.accessibilityservice.AccessibilityService
import android.content.res.Resources
import android.graphics.Rect
import android.graphics.Region
import android.os.Build
import android.view.accessibility.AccessibilityNodeInfo
import android.view.accessibility.AccessibilityNodeInfo.AccessibilityAction
import android.view.accessibility.AccessibilityWindowInfo
import kotlin.math.abs

/** One control, as it was at one moment. [parts]: a row that the app does not know as one, put together by [Rows]. */
class Node(val info: AccessibilityNodeInfo, up: Node?, parts: List<Node>? = null) {
    var up = up; private set
    val made = parts != null
    val kids = ArrayList<Node>(parts?.size ?: 4)
    val cls = if (made) "Row" else info.className?.toString()?.substringAfterLast('.').orEmpty()
    val id = if (made) "" else info.viewIdResourceName?.substringAfter(":id/").orEmpty().let { if (shaky.containsMatchIn(it)) "" else it }
    val secret = !made && info.isPassword
    val editable = !made && (info.isEditable || cls == "EditText" || cls.endsWith("AutoCompleteTextView"))
    /** A drop-down. What it shows is its value, not its name. */
    val picker = cls == "Spinner" || cls == "ComboBox"
    /** Before Android 8, an empty box reports its hint as its text. Only real text can be read letter by letter. */
    private val onlyHint = Build.VERSION.SDK_INT < 26 && editable && !secret && info.movementGranularities == 0 && !info.text.isNullOrEmpty() && Screen.alone { generateSequence(info.parent) { it.parent }.take(50).none { it.className?.toString() == "android.webkit.WebView" } }
    val hint = if (made) "" else if (onlyHint) clean(info.text) else clean(if (Build.VERSION.SDK_INT >= 26) info.hintText else info.extras?.let { it.getCharSequence("androidx.view.accessibility.AccessibilityNodeInfoCompat.HINT_TEXT_KEY") ?: it.getCharSequence("AccessibilityNodeInfo.hint") })
    val text = if (made || secret || onlyHint || Build.VERSION.SDK_INT >= 26 && info.isShowingHintText) "" else clean(info.text)
    val desc = if (made) "" else clean(info.contentDescription)
    val box: Rect = Rect().also { b -> if (parts == null) info.getBoundsInScreen(b) else for (k in parts) if (!k.box.isEmpty) b.union(k.box) }
    /**
     * Android 5.0 calls everything invisible that lies under another window, even under this app's own clear sheet, and often still does when that one has gone.
     * So there it also counts what is inside everything around it.
     */
    private val part: Rect? = if (Build.VERSION.SDK_INT > 21 || made) null else Rect(box).also { r -> val u = up?.part; if (u != null && !r.intersect(u)) r.setEmpty() }
    /** False for something further down a page. */
    val seen: Boolean = if (parts == null) !box.isEmpty && (info.isVisibleToUser || part?.isEmpty == false) else parts.any { it.seen }
    val on = made || info.isEnabled
    val tappable = !made && (info.isClickable || info.isCheckable || editable || info.isLongClickable)
    var win: Win? = null
    /** The buttons in it. */
    var marks: Set<String> = emptySet()
    init { if (parts != null) for (k in parts) { kids.add(k); k.up = this } }

    /** Where it is, also when it is further down a web page. */
    fun place(): Rect {
        val x = info.extras; if (made || x == null || !x.containsKey(FULL + "Top") || !x.containsKey(FULL + "Bottom")) return box
        return Rect(x.getInt(FULL + "Left", box.left), x.getInt(FULL + "Top"), x.getInt(FULL + "Right", box.right), x.getInt(FULL + "Bottom"))
    }

    /** What a person would call it. */
    val name: String by lazy(LazyThreadSafetyMode.PUBLICATION) { if (editable || picker) label else text.ifEmpty { desc.ifEmpty { inside() } } }

    /** The words that belong to a box, such as "Full name". */
    val label: String by lazy(LazyThreadSafetyMode.PUBLICATION) {
        hint.ifEmpty { clean(Screen.alone { info.labeledBy?.text }).ifEmpty { desc.ifEmpty { within().ifEmpty { win?.beside(this).orEmpty().ifEmpty { if (id == "" && !picker) text else "" } } } } }
    }
    /** Newer apps draw the label inside the box. It moves up when something is typed. */
    private fun within() = if (picker) "" else kids.filter { it.text != "" && it.text != text && !it.tappable }.minByOrNull { it.box.top }?.text.orEmpty()
    /** Nothing tells what this box is for, only what is in it. */
    val unnamed get() = label == "" || label == text

    private fun inside(): String { for (k in kids) { val t = k.text.ifEmpty { k.desc.ifEmpty { k.inside() } }; if (t != "") return t }; return "" }
    fun each(f: (Node) -> Unit) { f(this); for (k in kids) k.each(f) }
    fun all(): List<Node> = ArrayList<Node>().also { a -> each { n -> a.add(n) } }

    /** What a row says, piece by piece. */
    val says: String by lazy(LazyThreadSafetyMode.PUBLICATION) {
        val parts = ArrayList<String>(); each { n -> val t = n.text.ifEmpty { n.desc }; if (t != "" && !n.editable && parts.size < 24 && parts.lastOrNull() != t) parts.add(t.replace('\n', ' ').take(80)) }
        parts.joinToString("\n")
    }

    /** What a box holds. Old Android versions report the hint of an empty box as its text. */
    fun value(label: String): String = if (Build.VERSION.SDK_INT < 26 && (text == label || text == hint)) "" else text
    fun sameThing(b: Node) = info == b.info
    override fun toString() = "$cls#$id \"$name\" $box"

    companion object { private const val FULL = "AccessibilityNodeInfo.unclipped"; private val shaky = Regex("""\d{3,}|:|^menur|^listItemr""") }
}

/** One window with everything in it. */
class Win(val info: AccessibilityWindowInfo?, val root: Node, val all: List<Node>) {
    val app = root.info.packageName?.toString().orEmpty()
    val title = if (Build.VERSION.SDK_INT >= 24) clean(info?.title) else ""
    val type = info?.type ?: AccessibilityWindowInfo.TYPE_APPLICATION
    val box = Rect().also { r ->
        if (info != null) info.getBoundsInScreen(r)
        // Android 9 and 10 report small windows such as drop-downs a bit too high.
        if (info == null || Build.VERSION.SDK_INT in 28..29 && abs(r.width() - root.box.width()) <= 8 && abs(r.height() - root.box.height()) <= 8) r.set(root.box)
    }
    /** It shows that it is loading. */
    val loading get() = all.any { it.seen && it.cls == "ProgressBar" && it.info.rangeInfo.let { r -> r == null || r.max <= r.min || r.current < r.max } }

    /** The closest words above or to the left of a box. */
    fun beside(n: Node): String {
        var best = ""; var near = Int.MAX_VALUE; val most = maxOf(box.height() / 9, 80)
        for (t in all) {
            if (t.text == "" || t.editable || !t.seen || t.info.isClickable || t.kids.isNotEmpty()) continue
            val d = if (t.box.bottom <= n.box.top + 8 && t.box.left < n.box.right && t.box.right > n.box.left) n.box.top - t.box.bottom
                else if (t.box.right <= n.box.left + 8 && t.box.top < n.box.bottom && t.box.bottom > n.box.top) n.box.left - t.box.right else continue
            if (d in -8 until minOf(near, most)) { near = d; best = t.text }
        }
        return best
    }
    val says: String get() { val b = StringBuilder(); for (n in all) if (n.seen && (n.text != "" || n.desc != "")) b.append(n.text.ifEmpty { n.desc }).append(n.box.top).append('\n'); return b.toString() }
}

/** Reads a control once more. False when it has gone. */
fun AccessibilityNodeInfo.renew(): Boolean = Screen.alone { refresh() }

/** Reads what is on the screen through Android's accessibility tree. */
object Screen {
    private const val APP = AccessibilityWindowInfo.TYPE_APPLICATION
    private const val SYSTEM = AccessibilityWindowInfo.TYPE_SYSTEM
    private val turn = Any()

    /** Android 5 has one piece of memory for everyone who reads the screen. Two at the same time can make the whole phone restart, so there they take turns. */
    fun <T> alone(f: () -> T): T = if (Build.VERSION.SDK_INT > 22) f() else synchronized(turn) { f() }

    fun read(root: AccessibilityNodeInfo, info: AccessibilityWindowInfo? = null): Win = alone {
        val all = ArrayList<Node>(256)
        fun add(i: AccessibilityNodeInfo, up: Node?, level: Int): Node {
            val n = Node(i, up); all.add(n)
            if (level < 70) for (k in 0 until i.childCount) { if (all.size > 5000) break; i.getChild(k)?.let { n.kids.add(add(it, n, level + 1)) } }
            Rows.gather(n)
            return n
        }
        val top = add(root, null, 0)
        Win(info, top, all).also { w -> for (n in all) n.win = w }
    }

    /** The windows of apps, front to back. */
    fun windows(s: AgentService, system: Boolean = false): List<Win> = alone { all(s, system) }
    private fun all(s: AgentService, system: Boolean): List<Win> {
        val list = try { s.windows } catch (e: RuntimeException) { emptyList() }
        val found = list.filter { it.type == APP || system && it.type == AccessibilityWindowInfo.TYPE_SYSTEM }.sortedByDescending { it.layer }.mapNotNull { w -> w.root?.takeIf { w.type == APP || it.packageName != s.packageName }?.let { read(it, w) } }
        // Android 5.0 leaves out what is under the sheet that watches the touches.
        if (Build.VERSION.SDK_INT < 22) s.rootInActiveWindow?.let { r -> if (r.packageName != "com.android.systemui" && found.none { it.info?.id == r.windowId }) return listOf(read(r)) + found }
        return found.ifEmpty { s.rootInActiveWindow?.let { listOf(read(it)) }.orEmpty() }
    }

    fun front(s: AgentService): Win? = alone { s.rootInActiveWindow?.let { r -> if (r.packageName == s.packageName && !PracticeActivity.open) null else read(r) } ?: windows(s).firstOrNull { it.app != s.packageName || PracticeActivity.open } }
    /** The package of the app in front, without reading its whole window. */
    fun frontApp(s: AgentService): String = alone { s.rootInActiveWindow }?.packageName?.toString().orEmpty()

    fun keyboard(s: AgentService): Rect? = try { s.windows.firstOrNull { it.type == AccessibilityWindowInfo.TYPE_INPUT_METHOD }?.let { w -> Rect().also { w.getBoundsInScreen(it) } }?.takeIf { it.height() > 100 } } catch (e: RuntimeException) { null }

    // ---- learning what was touched ----

    private fun hit(n: Node, x: Int, y: Int): Node? {
        if (!n.seen || !n.box.contains(x, y)) return null
        for (k in n.kids.asReversed()) hit(k, x, y)?.let { return it }
        return n.takeIf { it.tappable || it.text != "" || it.desc != "" }
    }

    /** For a label inside a button or row, the button or row is what matters. */
    private fun whole(n: Node, w: Win): Node {
        var a: Node? = n
        repeat(4) { val c = a ?: return@repeat; if (c.picker) return c; a = c.up }
        a = n
        repeat(9) {
            val c = a ?: return n
            if (c.tappable) return if (c !== n && c.box.width().toLong() * c.box.height() > w.box.width().toLong() * w.box.height() / 2) n else c
            a = c.up
        }
        return n
    }

    /** The control that [at] found last. */
    @Volatile var lastHit: Node? = null; private set

    fun at(s: AgentService, x: Int, y: Int): Target? {
        lastHit = null
        val all = windows(s, true); blocked = all.any { isCrash(it) }
        val w = all.firstOrNull { it.box.contains(x, y) && (it.app != s.packageName || PracticeActivity.open) } ?: return null
        val hit = hit(w.root, x, y)
        val t = if (hit == null) Target().apply { app = w.app; spot = true } else describe(w, whole(hit, w).also { lastHit = it })
        val size = s.size()
        t.title = w.title; t.x = x / size.x.toFloat(); t.y = y / size.y.toFloat()
        return t
    }

    fun describe(w: Win, n: Node): Target {
        val t = Target()
        t.app = w.app; t.title = w.title; t.id = n.id; t.cls = n.cls; t.name = n.name; t.editable = n.editable
        val twins = w.all.filter { like(it, t) }
        t.count = twins.size; t.index = twins.indexOfFirst { it === n }.coerceAtLeast(0)
        if (n.editable) { val boxes = w.all.filter { it.editable }; t.boxes = boxes.size; t.box = boxes.indexOfFirst { it === n } }
        findRow(w, n, t)
        t.spot = t.name == "" && t.id == "" && !t.inRow && !n.tappable
        return t
    }

    /** The same kind of control with the same name. */
    fun like(n: Node, t: Target) = n.cls == t.cls && n.id == t.id && (n.name == t.name || (t.editable || n.picker) && n.id != "")

    fun isList(p: Node): Boolean {
        if (p.made) return false
        if (p.cls.endsWith("ListView") || p.cls.endsWith("RecyclerView") || p.cls.endsWith("GridView") || p.kids.count { it.made } > 1) return true
        val c = p.info.collectionInfo ?: return false
        return c.rowCount != 1 && c.rowCount != 0
    }

    private fun kin(row: Node, n: Node) = row.all().filter { it.cls == n.cls && it.id == n.id && it.tappable == n.tappable }

    private fun findRow(w: Win, n: Node, t: Target) {
        var c = n
        for (d in 0..12) {
            val p = c.up ?: return
            val kids = kids(p); val at = kids.indexOfFirst { it === c }; if (at < 0) return
            val beside = listOf(at + 1, at - 1, at + 2, at - 2).mapNotNull { kids.getOrNull(it) }
            var found = false
            if (d == 0) found = isList(p) && beside.any { it.cls == c.cls && it.id == c.id }
            else if (beside.any { b -> kin(b, n).any { it.name == n.name && (n.name != "" || n.id != "" || c.made) } }) { found = true; t.sameInEachRow = true; t.inner = kin(c, n).filter { it.name == n.name }.indexOfFirst { it === n }.coerceAtLeast(0) }
            else if (isList(p)) {
                // Boxes and buttons that are each called something else are a form laid out as a list, not a list of items.
                if (n.editable || n.cls.endsWith("Button")) return
                t.inner = kin(c, n).indexOfFirst { it === n }.coerceAtLeast(0)
                found = beside.any { kin(it, n).size > t.inner }
                if (!found) return
            }
            if (found) {
                t.depth = d; t.listCls = p.cls; t.listId = p.id
                t.listIndex = lists(w, p.cls, p.id).indexOfFirst { it === p }.coerceAtLeast(0)
                val rows = rows(p, t); val x = Next.around(rows, at, total(p))
                t.rowIndex = at; t.rowCount = x.total; t.rowPos = if (x.numbered) rows[at].pos else -1; t.rowText = c.says; t.rowAbove = rows.getOrNull(at - 1)?.says.orEmpty()
                t.nextRow = rows.drop(at + 1).firstOrNull { it.has }?.says.orEmpty(); t.strip = x
                return
            }
            c = p
        }
    }

    private fun lists(w: Win, cls: String, id: String) = w.all.filter { it.cls == cls && it.id == id && (id != "" || isList(it)) }

    /** What the app says about a row's place: the number of the line and the column it is in. */
    private fun item(row: Node): Pair<Int, Int>? = if (row.made) null else row.info.collectionItemInfo?.let { it.rowIndex to it.columnIndex }

    /** The rows of a list. */
    fun kids(list: Node): List<Node> = if (list.cls.endsWith("RecyclerView")) Next.real(list.kids) { if (item(it) == null) -1 else 0 } else list.kids

    /** How many rows the whole list has, -1 when the app does not tell. */
    fun total(list: Node): Int { val c = list.info.collectionInfo ?: return -1; return if (c.rowCount <= 1 && c.columnCount > 1) c.columnCount else if (c.columnCount > 1 || c.rowCount < 1) -1 else c.rowCount }

    /** There is more of the list further down, and it is not known yet. */
    fun more(list: Node) = list.info.actionList.let { a -> AccessibilityAction.ACTION_SCROLL_FORWARD in a || Build.VERSION.SDK_INT >= 23 && AccessibilityAction.ACTION_SCROLL_DOWN in a }

    /** The rows of [kids] for comparing: what they say, their numbers in the whole list if the app tells them, and whether they have the control that is needed. */
    fun rows(list: Node, t: Target): List<Row> {
        val kids = kids(list); val c = list.info.collectionInfo; val across = c != null && c.rowCount <= 1 && c.columnCount > 1
        // ListView on Android 5 mixes up lines and columns. In a table only the cells know their line.
        fun number(k: Node): Int = item(k)?.let { (line, column) -> if (across) column else if (c != null && c.columnCount > 1) line * c.columnCount + column else line } ?: k.kids.firstNotNullOfOrNull { item(it)?.first } ?: -1
        val numbers = kids.map(::number); val good = numbers.isNotEmpty() && numbers[0] >= 0 && (1 until numbers.size).all { numbers[it] > numbers[it - 1] }
        val rows = kids.mapIndexed { i, k -> Row(k.says, if (good) numbers[i] else -1, inner(k, t) != null) }
        if (!good && rows.size > 2 && list.info.isScrollable) {
            // Lists that draw only what is on the screen leave out words of the rows at its edges.
            val usual = kids.map { it.box.height() }.sorted()[kids.size / 2] * 0.97
            rows[0].top = kids[0].box.let { it.top <= list.box.top + 2 && it.height() < usual }
            rows.last().end = kids.last().box.let { it.bottom >= list.box.bottom - 2 && it.height() < usual }
        }
        return rows
    }

    /** A last look before a row is used: it still says the same, and it is not just fading out. */
    fun unchanged(row: Node): Boolean {
        if (!row.made && item(row) != null && (!row.info.renew() || row.info.collectionItemInfo == null)) return false
        val before = ArrayList<String>(); val now = ArrayList<String>()
        for (n in row.all()) {
            if (n.made || n.editable || n.secret || n.text == "" && n.desc == "") continue
            if (!n.info.renew()) return false
            before.add(n.text.ifEmpty { n.desc }); now.add(clean(n.info.text).ifEmpty { clean(n.info.contentDescription) })
            if (before.size == 24) break
        }
        return Next.same(before, now)
    }

    /** The control to use inside a row. */
    fun inner(row: Node, t: Target): Node? {
        if (t.depth == 0) return row.takeIf { it.cls == t.cls && it.id == t.id }
        return row.all().filter { it.cls == t.cls && it.id == t.id && (!t.sameInEachRow || it.name == t.name) }.getOrNull(t.inner)
    }

    /** The list the target sits in, or null when it is not on the screen. It may be empty just now. */
    fun list(w: Win, t: Target, known: String): Node? {
        if (t.sameInEachRow) {
            // Go up from every such button to its row; the rows that share one list belong together.
            val lists = w.all.filter { like(it, t) }.mapNotNull { n -> var a: Node? = n; repeat(t.depth) { a = a?.up }; a?.up }.groupingBy { it }.eachCount()
            val best = lists.entries.maxByOrNull { (l, n) -> n + (if (known != "" && l.kids.any { it.says == known }) 1000 else 0) + (if (l.cls == t.listCls && l.id == t.listId) 100 else 0) }?.key
            if (best != null) return best
        }
        val lists = lists(w, t.listCls, t.listId)
        val list = lists.getOrNull(t.listIndex) ?: lists.lastOrNull() ?: return null
        return list.takeIf { t.listId != "" || isList(it) }
    }

    // ---- things that pop up ----

    /** Another app's window that would get a tap at this place, such as a message that popped up. [id]: the window that is meant. */
    fun above(s: AgentService, x: Int, y: Int, id: Int): AccessibilityWindowInfo? = alone {
        val all = try { s.windows } catch (e: RuntimeException) { emptyList() }
        val own = all.firstOrNull { it.id == id }; val pkg = own?.root?.packageName; val bar = 56 * s.resources.displayMetrics.density; val high = s.size().y
        if (own == null) null else all.firstOrNull { w ->
            val r = Rect().also { w.getBoundsInScreen(it) }
            // The bars at the edges are always there, and apps keep their buttons out of them.
            val here = r.contains(x, y) && (r.height() > bar || r.top > 0 && r.bottom < high) && (Build.VERSION.SDK_INT < 33 || Region().also { w.getRegionInScreen(it) }.contains(x, y))
            // A question of the phone itself, such as "Battery low", takes every tap, also beside it. 4 is a floating button of another helper.
            w.layer > own.layer && (here && w.type in setOf(APP, SYSTEM, 4) || w.type == SYSTEM && w.isFocused) && w.root?.packageName.let { it != null && it != pkg && it != s.packageName }
        }
    }

    /** While a window such as "Messages has stopped" was on the screen, nothing else could be touched. */
    @Volatile var blocked = false; private set
    fun crashed(s: AgentService) = alone { crashes(s).isNotEmpty() }
    private fun crashes(s: AgentService): List<Pair<AccessibilityWindowInfo, Win>> = (try { s.windows } catch (e: RuntimeException) { emptyList() }).mapNotNull { x ->
        val root = (if (x.type == AccessibilityWindowInfo.TYPE_INPUT_METHOD) null else x.root)?.takeIf { it.packageName?.toString() == "android" } ?: return@mapNotNull null
        read(root, x).takeIf { isCrash(it) }?.let { x to it }
    }
    fun isCrash(w: Win?) = w != null && w.app == "android" && (w.all.any { it.id.startsWith("aerr_") } || hangs(w) != null)

    /** How the phone says that an app stopped or hangs, in its own language. True for one that hangs and may come back. */
    private fun hangs(w: Win): Boolean? {
        val r = Resources.getSystem()
        for (name in listOf("anr_activity_application", "anr_activity_process", "anr_application_process", "anr_process", "aerr_application", "aerr_application_repeated", "aerr_process", "aerr_process_repeated")) {
            val id = r.getIdentifier(name, "string", "android"); if (id == 0) continue
            val says = Regex(clean(r.getString(id)).split(Regex("%(\\d\\$)?s")).joinToString(".+") { Regex.escape(it) }, RegexOption.DOT_MATCHES_ALL)
            if (w.all.any { says.matches(it.text) }) return name.startsWith("anr")
        }
        return null
    }

    /** Closes a window such as "Messages has stopped", which would be in the way, and gives back what it said. */
    fun crash(s: AgentService): String? = alone { closeCrash(s) }
    private fun closeCrash(s: AgentService): String? {
        for ((x, w) in crashes(s)) {
            fun button(id: String) = w.all.firstOrNull { it.id == id }?.info
            // Android 5 and 6 have the plain buttons OK and Wait. Android 8.1 may show none at all, and Back closes it.
            val b = button("aerr_wait") ?: button("aerr_close") ?: button(if (hangs(w) == true) "button2" else "button1")
            if (if (b != null) b.performAction(AccessibilityNodeInfo.ACTION_CLICK) else x.isFocused && s.performGlobalAction(AccessibilityService.GLOBAL_ACTION_BACK)) return w.all.firstOrNull { it.text != "" }?.text ?: "An app stopped"
        }
        return null
    }
}
