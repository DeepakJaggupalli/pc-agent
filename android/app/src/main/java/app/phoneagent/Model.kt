package app.phoneagent

import org.json.JSONArray
import org.json.JSONObject
import java.util.UUID
import kotlin.math.max
import kotlin.reflect.KMutableProperty0

enum class Kind(val label: String) {
    OPEN("Open an app or website"), TAP("Tap"), HOLD("Press and hold"), TYPE("Type"), KEY("Press Back, Home or Enter"), WAIT("Wait (seconds)"), WAIT_FOR("Wait for text"),
    SHOW("Show a message"), SAY("Say aloud"), ASK_ME("Let me do something"), MESSAGE("Send a message"), RUN("Run another job"), ASK_AI("Ask the AI")
}

/** What a tap does on the 2nd, 3rd... item. */
enum class Follow(val label: String) { SAME("The same one each time"), NEXT("The next one in the list"), PLACE("The same position in the list") }

/** Each class names its fields once; this saves and loads them. */
abstract class Saved {
    protected abstract fun fields(): List<KMutableProperty0<*>>
    open fun json(): JSONObject = JSONObject().also { o -> for (f in fields()) o.put(f.name, f.get().let { if (it is Enum<*>) it.name else it }) }

    @Suppress("UNCHECKED_CAST")
    open fun load(o: JSONObject) {
        for (f in fields()) {
            if (!o.has(f.name) || o.isNull(f.name)) continue
            val g = f as KMutableProperty0<Any>
            when (val now = f.get()) {
                is String -> g.set(o.optString(f.name, now))
                is Boolean -> g.set(o.optBoolean(f.name, now))
                is Int -> g.set(o.optInt(f.name, now))
                is Float -> g.set(o.optDouble(f.name, now.toDouble()).toFloat())
                is Kind -> Kind.entries.firstOrNull { it.name == o.optString(f.name) }?.let(g::set)
                is Follow -> Follow.entries.firstOrNull { it.name == o.optString(f.name) }?.let(g::set)
            }
        }
    }
}

fun <T : Saved> T.from(o: JSONObject?): T = apply { if (o != null) load(o) }
fun Collection<Saved>.array() = JSONArray().also { a -> forEach { a.put(it.json()) } }
fun <T : Saved> JSONObject.list(name: String, make: () -> T): List<T> = optJSONArray(name)?.let { a -> (0 until a.length()).mapNotNull { a.optJSONObject(it) }.map { make().from(it) } }.orEmpty()
private fun Map<String, String>.obj() = JSONObject().also { o -> for ((k, v) in this) o.put(k, v) }
private fun JSONObject.map() = LinkedHashMap<String, String>().also { m -> for (k in keys()) m[k] = optString(k) }

/** Where a job is in a list on screen. The next row is recognised by the rows around it, so finished rows may stay, change, leave, or leave late. */
class Place : Saved() {
    /** The item, counting from 0, this row was used for. */
    var turn = 0
    var index = 0
    /** How many rows the list had, -1 if that is not known. For things that are in no list: how many there were. */
    var count = -1
    /** The row's own number in the whole list, if the app tells it. */
    var pos = -1
    var text = ""
    var next = ""
    /** What the row above it said. */
    var above = ""
    /** 1: finished rows leave the list. 0: they stay. -1: not known yet. */
    var leaves = -1
    /** How many finished rows, one after the other, left or were marked. 0: they stay just as they are. -1: not known yet. */
    var streak = -1
    /** The last finished row left or lost its button. So one that is still there as it was has not been accepted. */
    var firm = false
    /** The rows around it. Not saved. */
    var strip: Strip? = null
    /** The last row was not accepted, so do it once more. */
    var redo = false
    /** The owner left this one out or did it by hand, so nothing needs to happen to it. */
    var passed = false
    override fun fields() = listOf(::turn, ::index, ::count, ::pos, ::text, ::next, ::above, ::leaves, ::streak, ::firm)

    /** Remembers the row at [j]. */
    fun take(rows: List<Row>, j: Int, total: Int, numbered: Boolean) {
        index = j; count = total; pos = if (numbered) rows[j].pos else -1; text = rows[j].says; redo = false; passed = false
        above = rows.getOrNull(j - 1)?.says.orEmpty(); next = rows.drop(j + 1).firstOrNull { it.has }?.says.orEmpty(); strip = Next.around(rows, j, total)
    }

    /** The owner takes care of item [t]. */
    fun pass(t: Int) {
        val m = strip
        if (turn < t && !redo) {
            if (m == null) { if (text == "") index++ }
            else m.rows.entries.firstOrNull { it.key >= m.start && it.value.has }?.let { (q, r) ->
                index += q - (m.me ?: m.start); if (pos >= 0) pos = q; text = r.says
                above = m.rows.lowerEntry(q)?.value?.says.orEmpty(); next = m.rows.tailMap(q, false).values.firstOrNull { it.has }?.says.orEmpty()
                strip = Strip(m.rows, q, q + 1, m.numbered, m.total)
            }
        }
        turn = max(turn, t); redo = false; passed = true
    }

    companion object {
        /** The place right after the job was shown. */
        fun shown(t: Target) = Place().apply { if (t.inRow) { index = t.rowIndex; count = t.rowCount; pos = t.rowPos; text = t.rowText; next = t.nextRow; above = t.rowAbove; strip = t.strip } else { index = t.index; count = t.count } }
    }
}

/** How to find one control again. Names are used first, position only when a control has no name. */
class Target : Saved() {
    var app = ""
    var title = ""
    var id = ""
    var cls = ""
    var name = ""
    var index = 0
    /** How many controls had this same name when the job was shown. */
    var count = 0
    var editable = false
    /** Which of the boxes in the window it is, for boxes that lose their name once they hold something. */
    var box = -1
    var boxes = 0
    // The repeating row it sits in: how many levels up the row is. -1 means there is none, 0 means it is the row itself.
    var depth = -1
    var listId = ""
    var listCls = ""
    var listIndex = 0
    var rowIndex = 0
    var rowCount = 0
    var rowPos = -1
    var rowText = ""
    var nextRow = ""
    var rowAbove = ""
    var inner = 0
    /** The rows beside it have a control with the same name, such as "Approve". */
    var sameInEachRow = false
    // Only when there is nothing better: a spot, as a part of the screen.
    var spot = false
    var x = 0f
    var y = 0f
    var place: Place? = null
    /** The rows around it when the job was shown. Not saved. */
    var strip: Strip? = null

    override fun fields() = listOf(::app, ::title, ::id, ::cls, ::name, ::index, ::count, ::editable, ::box, ::boxes, ::depth, ::listId, ::listCls, ::listIndex, ::rowIndex, ::rowCount, ::rowPos, ::rowText, ::nextRow, ::rowAbove, ::inner, ::sameInEachRow, ::spot, ::x, ::y)
    override fun json() = super.json().also { o -> place?.let { o.put("place", it.json()) } }
    override fun load(o: JSONObject) { super.load(o); place = o.optJSONObject("place")?.let { Place().from(it) } }

    val inRow get() = depth >= 0
    fun copy() = Target().from(json()).also { it.strip = strip }
    fun sameControl(b: Target) = app == b.app && cls == b.cls && id == b.id && (id != "" || name == b.name) && index == b.index && rowText == b.rowText
    fun sameList(b: Target) = inRow && app == b.app && depth == b.depth && listId == b.listId && listCls == b.listCls && listIndex == b.listIndex
    fun forgetRow() { depth = -1; listId = ""; listCls = ""; rowText = ""; nextRow = ""; sameInEachRow = false; strip = null }
    override fun toString() = if (spot) "a spot on the screen" else if (name != "") "\"${short(name, 50)}\"" else if (id != "") id.replace('_', ' ') else if (cls == "Spinner") "the drop-down" else cls
}

class Step(var kind: Kind = Kind.TAP) : Saved() {
    var on = true
    /** The text to type or say, the app to open, the key to press... */
    var text = ""
    var follow = Follow.SAME
    var askFirst = false
    /** The box still showed the text when the owner went on, so it can be checked again before a button is pressed. */
    var holds = false
    var target: Target? = null
    override fun fields() = listOf(::kind, ::on, ::text, ::follow, ::askFirst, ::holds)
    override fun json() = super.json().also { o -> target?.let { o.put("target", it.json()) } }
    override fun load(o: JSONObject) { super.load(o); target = o.optJSONObject("target")?.let { Target().from(it) } }
    fun copy() = Step().from(json()).also { it.target?.strip = target?.strip }

    fun describe(): String = when (kind) {
        Kind.TAP, Kind.HOLD -> (if (kind == Kind.TAP) "Tap " else "Press and hold ") + target + when (follow) { Follow.NEXT -> ", then the next one"; Follow.PLACE -> ", same position"; else -> "" }
        Kind.TYPE -> "Type \"${short(text, 40)}\" into $target"
        Kind.OPEN -> "Open $text"
        Kind.KEY -> "Press $text"
        Kind.WAIT -> "Wait $text seconds"
        Kind.WAIT_FOR -> "Wait until I see \"$text\""
        Kind.SHOW -> "Show \"$text\""
        Kind.SAY -> "Say \"$text\""
        Kind.ASK_ME -> "Let me: $text"
        Kind.MESSAGE -> "Message $text"
        Kind.RUN -> "Run \"$text\""
        Kind.ASK_AI -> "AI: $text"
    }
}

/** A job that was shown once and can be repeated. */
class Job : Saved() {
    var id = UUID.randomUUID().toString()
    var name = "New job"
    var times = 1
    var untilDone = false
    var checkFirst = true
    /** How many items are finished. */
    var done = 0
    val steps = ArrayList<Step>()
    val columns = ArrayList<String>()
    val example = LinkedHashMap<String, String>()
    val rows = ArrayList<LinkedHashMap<String, String>>()
    override fun fields() = listOf(::id, ::name, ::times, ::untilDone, ::checkFirst, ::done)
    override fun json() = super.json().put("steps", steps.array()).put("columns", JSONArray(columns)).put("example", example.obj()).put("rows", JSONArray().also { a -> rows.forEach { a.put(it.obj()) } })
    override fun load(o: JSONObject) {
        super.load(o)
        steps.clear(); steps.addAll(o.list("steps") { Step() })
        columns.clear(); columns.addAll(o.optJSONArray("columns")?.strings().orEmpty())
        example.clear(); o.optJSONObject("example")?.let { example.putAll(it.map()) }
        rows.clear(); o.optJSONArray("rows")?.let { a -> for (i in 0 until a.length()) a.optJSONObject(i)?.let { rows.add(it.map()) } }
    }
    fun copy() = Job().from(json())
    val total get() = if (untilDone) 10_000 else if (columns.isNotEmpty()) rows.size else times
}

class Person : Saved() {
    var name = ""
    var phone = ""
    var email = ""
    /** Where to write to them: whatsapp, teams or sms. Empty means ask. */
    var via = ""
    var watch = true
    /** Send without asking first. */
    var trusted = false
    override fun fields() = listOf(::name, ::phone, ::email, ::via, ::watch, ::trusted)
}

class Thing : Saved() {
    var name = ""
    var open = ""
    var on = true
    override fun fields() = listOf(::name, ::open, ::on)
}

class Timed : Saved() {
    var job = ""
    /** Minutes after midnight. */
    var at = 9 * 60
    /** One bit for each day, Monday first. */
    var days = 31
    var on = true
    var last = ""
    override fun fields() = listOf(::job, ::at, ::days, ::on, ::last)
}

class Prefs : Saved() {
    var askBeforeSending = true
    var sensitiveWords = "send, submit, delete, remove, pay, buy, order, transfer, publish, post, confirm"
    var stepDelay = 350
    var findSeconds = 12
    var pauseOnTouch = true
    var volumeStops = true
    var fingerTaps = false
    var barAtTop = true
    var watch = true
    var watchEveryone = false
    var watchApps = "com.microsoft.teams, com.whatsapp, com.whatsapp.w4b, com.google.android.apps.messaging, org.telegram.messenger, com.Slack, org.thoughtcrime.securesms, com.instagram.android, com.facebook.orca, com.discord"
    /** 0: only when I press Read out. 1: when headphones are connected. 2: always. */
    var readAloud = 0
    /** Answers people who are being watched, when the owner cannot. */
    var autoReply = false
    var autoText = "I'm busy right now. I will write back soon."
    var runSpoken = true
    /** Such as te-IN. Empty means the phone's own language. */
    var speakLanguage = ""
    /** 100 is normal. */
    var voiceSpeed = 100
    var openAtStart = false
    var schedules = true
    var browser = ""
    var useAi = true
    var aiModel = "claude-opus-5-6"
    var aiSteps = 60
    var aiPictures = true
    var aiPayments = false
    override fun fields() = listOf(::askBeforeSending, ::sensitiveWords, ::stepDelay, ::findSeconds, ::pauseOnTouch, ::volumeStops, ::fingerTaps, ::barAtTop, ::watch, ::watchEveryone, ::watchApps, ::readAloud, ::autoReply, ::autoText, ::runSpoken, ::speakLanguage, ::voiceSpeed, ::openAtStart, ::schedules, ::browser, ::useAi, ::aiModel, ::aiSteps, ::aiPictures, ::aiPayments)
}
