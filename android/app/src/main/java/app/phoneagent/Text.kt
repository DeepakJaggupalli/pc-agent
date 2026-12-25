package app.phoneagent

import org.json.JSONArray

fun clean(s: CharSequence?): String = s?.toString()?.replace('\u00a0', ' ')?.replace("\u200b", "")?.replace("\ufeff", "")?.trim().orEmpty()
fun short(s: String, n: Int) = if (s.length > n) s.take(n) + "..." else s
/** Only letters and digits, to compare what was typed with what a box shows. */
fun plain(s: String) = s.filter { it.isLetterOrDigit() }.lowercase()

private val extra = Regex("""\((you|external|guest)\)""", RegexOption.IGNORE_CASE)
private val gaps = Regex("""[^\p{L}\p{M}\p{N}]+""")
fun norm(s: String) = s.replace(extra, "").replace(gaps, " ").trim().lowercase()
fun same(a: String, b: String) = norm(a).let { it != "" && it == norm(b) }

/** Every word asked for is the start of a word in the name. */
fun fits(name: String, asked: String): Boolean {
    val words = norm(name).split(' ')
    val want = norm(asked).split(' ').filter { it != "" }
    return want.isNotEmpty() && want.all { w -> words.any { it.startsWith(w) } }
}

fun sameStart(a: String, b: String) = a.commonPrefixWith(b).length >= 4

/** How much of two rows is the same, from 0 to 1. */
fun alike(a: String, b: String): Double {
    val x = a.split('\n'); val y = b.split('\n')
    return x.zip(y).count { (p, q) -> p != "" && p == q } / maxOf(x.size, y.size).toDouble()
}

private val slot = Regex("""\{([^{}]+)\}""")
fun fill(text: String, vars: Map<String, String>) = if ('{' !in text) text else
    slot.replace(text) { m -> vars.entries.firstOrNull { it.key.equals(m.groupValues[1], true) }?.value ?: m.value }
/** The column a text is tied to, if any. */
fun column(text: String): String? = slot.find(text)?.groupValues?.get(1)

fun JSONArray.strings() = (0 until length()).map { optString(it) }
