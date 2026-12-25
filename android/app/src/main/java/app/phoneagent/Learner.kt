package app.phoneagent

/** Works out what changes from one item to the next. */
object Learner {
    fun isTap(s: Step) = s.kind == Kind.TAP || s.kind == Kind.HOLD

    private fun label(s: Step): String {
        val t = s.target
        var n = t?.name.orEmpty()
        if (n == "" || n == s.text) n = t?.id.orEmpty().replace(Regex("([a-z])([A-Z])"), "$1 $2").replace('_', ' ').replaceFirstChar { it.uppercase() }
        n = n.replace(Regex("""[{}\r\n\t]"""), " ").trim(' ', '*', ':', '.').replace(Regex("""\s+"""), " ")
        return if (n == "") (if (isTap(s)) "Choice" else "Text") else n.take(40).trim()
    }

    private fun addColumn(j: Job, label: String, example: String): String {
        var c = label; var i = 2
        while (j.columns.any { it.equals(c, true) }) c = "$label ${i++}"
        j.columns.add(c); j.example[c] = example
        return c
    }

    private val pickers = setOf("Spinner", "ComboBox", "AutoCompleteTextView", "MultiAutoCompleteTextView")
    /** An option chosen from a drop-down that was opened by the tap before it. */
    private fun isOption(steps: List<Step>, i: Int): Boolean {
        if (i == 0) return false
        val now = steps[i].target ?: return false; val before = steps[i - 1].target ?: return false
        return isTap(steps[i - 1]) && !before.spot && now.name != "" && now.cls !in setOf("Button", "ImageButton", "EditText") && before.cls in pickers
    }

    private fun useColumn(t: Target, column: String) { t.name = "{$column}"; t.index = 0; t.forgetRow() }

    /** One showing: whatever was typed can change each time, and rows are guessed. */
    fun build(name: String, shown: List<Step>): Job {
        val j = Job(); j.name = name; j.done = 1; j.times = 1; j.steps.addAll(shown.map { it.copy() })
        j.steps.forEachIndexed { i, s ->
            val t = s.target
            if (s.kind == Kind.TYPE && s.text != "") {
                val l = label(s)
                val known = j.example.entries.firstOrNull { it.value == s.text && (s.text.length >= 4 || it.key == l) }?.key
                s.text = "{" + (known ?: addColumn(j, l, s.text)) + "}"
            } else if (isTap(s) && t != null && !t.spot) {
                // Picking the thing that was just typed, such as a name in search results.
                val hit = j.example.entries.filter { it.value.length >= 4 && t.name.contains(it.value, true) }.maxByOrNull { it.value.length }?.key
                if (hit != null) useColumn(t, hit) else if (isOption(j.steps, i)) useColumn(t, addColumn(j, label(j.steps[i - 1]), t.name))
            }
        }
        // The step that picks the item: a button that every row has, such as "Approve", or else a tap on a row.
        val rows = j.steps.filter { isTap(it) && it.target?.inRow == true }
        val first = (rows.firstOrNull { it.target!!.sameInEachRow } ?: rows.firstOrNull { j.columns.isEmpty() })?.target
        val card = j.steps.firstOrNull(::isTap)?.target
        if (first != null) {
            for (s in j.steps) { val t = s.target; if ((isTap(s) || s.kind == Kind.TYPE) && t != null && t.sameList(first) && t.rowIndex == first.rowIndex) s.follow = Follow.NEXT }
        } else if (j.columns.isEmpty() && card != null && !card.spot && !card.inRow && card.count > 1) {
            // Cards on a page are often no real list, but each has the same button.
            for (s in j.steps) { val t = s.target; if (isTap(s) && t != null && !t.inRow && t.count == card.count && t.index == card.index) s.follow = Follow.NEXT }
        }
        j.rows.add(LinkedHashMap(j.example))
        return j
    }

    /** A second showing removes the guessing: anything that differed is what changes. */
    fun merge(j: Job, second: List<Step>): String {
        val a = j.steps.filter { it.on }
        if (a.size != second.size || a.indices.any { a[it].kind != second[it].kind })
            return "The second time had different steps (${second.size} instead of ${a.size}), so I kept what I learned first. Show it again in the same order if you want me to compare."
        val row = LinkedHashMap(j.example); var next = 0
        for (i in a.indices) {
            val s = a[i]; val b = second[i]; val t = s.target; val u = b.target
            if (s.kind == Kind.TYPE) {
                val was = fill(s.text, j.example)
                var col = column(s.text)?.takeIf { it in j.columns }
                if (was == b.text) {
                    val shared = col != null && j.steps.any { o -> o !== s && (o.text.contains("{$col}") || o.target?.name?.contains("{$col}") == true) }
                    if (col != null && !shared) { s.text = was; j.columns.remove(col); j.example.remove(col); row.remove(col) }
                } else if (col != null) row[col] = b.text
                else { col = addColumn(j, label(s), was); s.text = "{$col}"; row[col] = b.text }
                if (t != null && u != null && t.sameList(u) && moved(t, u) == 1) { s.follow = Follow.NEXT; second(t, u) }
                continue
            }
            if (!isTap(s) || t == null || u == null || t.spot || u.spot) continue
            val name = fill(t.name, j.example)
            if (t.name != name) {
                // Already tied to a column. A typed value has its second example by now; a picked option gets it here.
                val from = column(t.name)!!
                if (from !in j.columns || j.steps.any { it.kind == Kind.TYPE && it.text.contains("{$from}") }) continue
                if (u.name != name) row[from] = u.name
                else if (j.steps.count { it.target?.name?.contains("{$from}") == true } == 1) { t.name = name; j.columns.remove(from); j.example.remove(from); row.remove(from) }
                continue
            }
            val isRow = t.depth == 0
            if (t.sameList(u)) {
                second(t, u)
                if (moved(t, u) == 1 && (!isRow || name != u.name)) { s.follow = Follow.NEXT; next++; continue }
                if (u.rowIndex == t.rowIndex) { s.follow = if (u.rowText == t.rowText && (isRow || !t.sameInEachRow)) Follow.SAME else Follow.PLACE; if (s.follow == Follow.PLACE) next++; continue }
            }
            if (name == u.name) {
                // One further, or the same place while there is one less: the finished one has left.
                s.follow = if (u.index == t.index + 1 || u.index == t.index && t.count > 1 && u.count == t.count - 1) Follow.NEXT else Follow.SAME
                second(t, u)
                if (s.follow == Follow.NEXT) next++
            } else if (t.id != "" && t.id == u.id && !t.inRow) s.follow = Follow.SAME
            else {
                // A different choice each time, for example another option in a menu.
                val c = addColumn(j, "Choice", name)
                useColumn(t, c); t.id = ""; row[c] = u.name; s.follow = Follow.SAME
            }
        }
        for (c in j.columns) if (c !in row) row[c] = j.example[c].orEmpty()
        j.rows.clear(); j.rows.add(LinkedHashMap(j.example)); j.rows.add(row)
        j.done = 2
        val parts = ArrayList<String>()
        if (j.columns.isNotEmpty()) parts += "${j.columns.joinToString(", ")} change${if (j.columns.size == 1) "s" else ""} each time"
        if (next > 0) parts += "$next tap${if (next == 1) " moves" else "s move"} to the next item"
        return if (parts.isEmpty()) "Both times were exactly the same, so I will simply repeat it." else "Got it: " + parts.joinToString(", and ") + "."
    }

    /** How many rows further down the second one is. The list may have been scrolled in between, and the first one may have left. */
    private fun moved(t: Target, u: Target): Int {
        val m = t.strip; val me = m?.me
        if (m != null && me != null && m.rows.tailMap(me, false).values.firstOrNull { it.has }?.says == u.rowText && u.rowText != t.rowText) return 1
        return if (t.rowPos >= 0 && u.rowPos >= 0) u.rowPos - t.rowPos else u.rowIndex - t.rowIndex
    }

    /** The next item comes after the one shown last. What became of the first one tells what finished ones do. */
    private fun second(t: Target, u: Target) {
        val p = Place.shown(u); p.turn = 1; t.place = p
        if (!t.inRow) { if (u.index == t.index + 1) p.leaves = 0 else if (u.index == t.index && u.count < t.count) p.leaves = 1; return }
        val numbered = t.rowPos >= 0 && u.rowPos >= 0; val by = if (numbered) u.rowPos - t.rowPos else u.rowIndex - t.rowIndex
        val old = u.strip?.rows?.get(if (numbered) t.rowPos else t.rowIndex)?.takeIf { it.lines[0] == t.rowText.substringBefore('\n') }
        if (by == 1 && old != null) { p.leaves = 0; p.streak = if (old.says == t.rowText) 0 else 1; p.firm = p.streak == 1 && !old.has }
        else if (by == 0 && u.rowText != t.rowText) { p.leaves = 1; p.streak = 1; p.firm = numbered && u.rowCount < t.rowCount }
    }

    /** Splits text copied from a sheet, or comma separated lines. */
    fun table(text: String, columns: Int): List<List<String>> {
        val s = text.replace("\r\n", "\n").replace('\r', '\n')
        val cut = if ('\t' in s) '\t' else if (columns == 1) '\u0000' else ','
        val rows = ArrayList<List<String>>(); var row = ArrayList<String>(); val cell = StringBuilder(); var quoted = false
        fun endCell() { row.add(cell.toString().trim()); cell.setLength(0) }
        fun endRow() { endCell(); if (row.any { it != "" }) rows.add(row); row = ArrayList() }
        var i = 0
        while (i < s.length) {
            val c = s[i]
            if (quoted) { if (c == '"') { if (s.getOrNull(i + 1) == '"') { cell.append('"'); i++ } else quoted = false } else cell.append(c) }
            else if (c == '"' && cell.isEmpty() && cut != '\u0000') quoted = true
            else if (c == cut && cut != '\u0000') endCell()
            else if (c == '\n') endRow()
            else cell.append(c)
            i++
        }
        endRow()
        return rows
    }

    fun addRows(j: Job, text: String): Int {
        var table = table(text, j.columns.size)
        if (table.isEmpty() || j.columns.isEmpty()) return 0
        var order: List<String?> = j.columns.toList()
        if (table[0].any { h -> j.columns.any { it.equals(h, true) } }) { order = table[0].map { h -> j.columns.firstOrNull { it.equals(h, true) } }; table = table.drop(1) }
        for (line in table) {
            val d = LinkedHashMap<String, String>(); for (c in j.columns) d[c] = ""
            line.forEachIndexed { i, v -> order.getOrNull(i)?.let { d[it] = v } }
            j.rows.add(d)
        }
        return table.size
    }
}
