package app.phoneagent

import android.net.Uri

enum class Do { JOB, THINGS, MESSAGE, SITE, APP, WATCH, SPEAK, READ, KEY }

/** [unsure]: part of the sentence was left out of the message, so always show it before sending. */
data class Command(val what: Do, val a: String, val b: String = "", val via: String = "", val unsure: Boolean = false)

/** Understands simple instructions without any AI. Anything else goes to the AI. */
object Commands {
    private val opts = setOf(RegexOption.IGNORE_CASE, RegexOption.DOT_MATCHES_ALL)
    private fun rx(s: String) = Regex(s, opts)
    private const val ANSWERS = """(?:repl(?:y|ies|ied)|answer(?:s|ed)?|respond(?:s|ed)?)\b"""
    private const val PLACES = """teams|microsoft teams|whatsapp|whats app|sms|text message|messages"""

    private val cut = rx("""\s*(,?\s*\band then\b|,?\s*\bthen\b|;|\n|,)\s*""")
    // Watching for the answer, telling the owner, reading it out and offering a reply all happen by themselves after sending.
    private val waiting = rx("""^(?:and\s+)?(?:if|when|once|(?:be|stay)\s+live|check|see|wait|tell\s+me|notify\s+me|let\s+me\s+know)\b.*\b$ANSWERS""")
    private val afterwards = rx("""^(?:and\s+)?(?:(?:tell|notify|inform|alert)\s+me|let\s+me\s+know|read\b.*|reply\s+back)$""")
    private val tail = rx("""(?:\s*[,.;]\s*(?:(?:and|then)\s+)*|\s+(?:and|then)\s+(?:then\s+)?)(?:(?:tell|notify|inform|alert)\s+me|let\s+me\s+know|(?:(?:be|stay)\s+live\s+and\s+)?(?:check|see))\s+(?:(?:when|if|whether|once|that)\s+)?(?:he|she|they)\s+(?:has\s+|have\s+)?$ANSWERS(?:\s+or\s+not)?$""")
    private val polite = rx("""^(please|hey|ok|can you|could you)[, ]+""")
    private val site = Regex("""^(https?://\S+|(www\.)?[\w-]+(\.[\w-]+)*\.(com|org|net|in|io|ai|dev|app|edu|gov|co|info|me|tv)(/\S*)?)$""", RegexOption.IGNORE_CASE)
    // Apps are opened by name, so going to the home screen or the app list first is not needed.
    private val start = rx("""^(?:go\s+to|open|tap(?:\s+on)?|press)\s+(?:the\s+)?(?:start(?:\s+(?:menu|button))?|home(?:\s+screen)?|app\s+(?:list|drawer))$""")

    fun isSite(s: String) = site.matches(s)

    /** [noAi]: without the AI, "check demo courses" becomes a web search instead of being handed over. */
    fun parse(text: String, isApp: (String) -> Boolean, jobs: List<String>, noAi: Boolean = false): List<Command>? {
        val t = text.trim().replaceFirst(polite, "").trim().trimEnd('.', '?', '।').trim()
        if (t == "") return null
        one(t, isApp, jobs, false)?.let { return it }

        val all = ArrayList<Command>(); var wait = false; var from = 0; var comma = false
        val bits = cut.findAll(t).map { Triple(it.range.first, it.range.last + 1, it.value.trim()) } + Triple(t.length, t.length, "")
        for ((end, next, sep) in bits) {
            val p = t.substring(from, end).trim(); val afterComma = comma
            from = next; comma = sep == ","
            if (p == "" || start.matches(p) || wait && afterwards.matches(p)) continue
            val c = one(p, isApp, jobs, false)
            if (c != null) { all += c; continue }
            if (waiting.containsMatchIn(p)) { wait = true; continue }
            val found = if (noAi) one(p, isApp, jobs, true) else null
            if (found != null) { all += found; continue }
            // A comma inside the message, not a new instruction.
            val last = all.lastOrNull()
            if (afterComma && last?.what == Do.MESSAGE && !wait) { all[all.size - 1] = last.copy(b = "${last.b}, $p"); continue }
            return null
        }
        return all.takeIf { it.isNotEmpty() && (!wait || it.any { c -> c.what == Do.MESSAGE }) }
    }

    private fun search(what: String) = Command(Do.SITE, "https://www.google.com/search?q=" + Uri.encode(what.trim()))
    private fun via(s: String?) = when { s.isNullOrBlank() -> ""; s.contains("team", true) -> "teams"; s.contains("whats", true) -> "whatsapp"; else -> "sms" }

    private fun one(t: String, isApp: (String) -> Boolean, jobs: List<String>, noAi: Boolean): List<Command>? {
        rx("""^(?:run|do|start|repeat)\s+(?:the\s+)?(?:job\s+)?(.+)$""").find(t)?.let { m -> jobs.firstOrNull { it.equals(m.groupValues[1].trim(), true) }?.let { return listOf(Command(Do.JOB, it)) } }
        if (rx("""^(open|restore|start)\s+(all\s+)?my\s+(things|apps|stuff|work|day)$""").matches(t)) return listOf(Command(Do.THINGS, ""))
        rx("""^go\s+(back|home)$""").find(t)?.let { return listOf(Command(Do.KEY, it.groupValues[1])) }
        val lead = rx("""^(?:send\s+(?:an?\s+)?(?:($PLACES)\s+)?(?:message\s+)?to|($PLACES)(?=\s+[^:,]{2,40}:)|message|msg|tell|text|ping|whatsapp)\s+""").find(t)
        if (lead != null) {
            val m = rx("""^([^:,\n]{2,50}?)(?:\s+(?:on|in|by|via)\s+($PLACES))?\s*(?::|,?\s+saying\s+(?:that\s+)?|,?\s+that\s+)\s*(.+)$""").find(t.substring(lead.range.last + 1))
            if (m != null) {
                val who = m.groupValues[1].trim(); var msg = m.groupValues[3].trim()
                val where = via(listOf(m.groupValues[2], lead.groupValues[1], lead.groupValues[2], if (lead.value.trim().equals("whatsapp", true)) "whatsapp" else "").firstOrNull { it != "" })
                val end = tail.find(msg); val left = end != null && end.range.first > 0
                if (left) msg = msg.take(end!!.range.first).trim()
                // More instructions after the message: take them apart first.
                val more = rx("""\b(and|then)\s+(then|check|wait|open|tell me|notify|let me know|read)\b""").containsMatchIn(msg)
                    || msg.split(',').drop(1).any { waiting.containsMatchIn(it.trim()) || one(it.trim(), isApp, jobs, false) != null }
                if (!more && !rx("""^(me|us)$""").matches(who) && who.split(' ').size <= 4) return listOf(Command(Do.MESSAGE, who, msg.trim('"', '\u201c', '\u201d'), where, left))
                return null
            }
        }
        (rx("""^(?:watch|wait)\s+for\s+(?:a\s+)?(?:reply|replies|message|messages)\s+from\s+(.{2,50})$""").find(t) ?: rx("""^(?:watch|wait)\s+for\s+(.{2,50}?)(?:'s)?\s+(?:reply|replies|message|messages)$""").find(t))?.let { m ->
            return if (rx("""^(a|the|his|her|their|any)$""").matches(m.groupValues[1])) null else listOf(Command(Do.WATCH, m.groupValues[1].trim()))
        }
        rx("""^read\s+(?:out\s+)?(?:the\s+|my\s+)?(?:last\s+|new\s+)?(?:messages?|chat)(?:\s+(?:from|with)\s+(.{2,50}))?$""").find(t)?.let { return listOf(Command(Do.READ, it.groupValues[1].trim())) }
        rx("""^(?:say|read out)\s+(.+)$""").find(t)?.let { return listOf(Command(Do.SPEAK, it.groupValues[1].trim('"', ' '))) }
        rx("""^(?:search|google)\s+(?:for\s+)?(.+?)(?:\s+(?:on|in)\s+(?:chrome|google))?$""").find(t)?.let { m ->
            if (!rx("""\band\b.*\b(open|click|tap|tell|send|compare|list|find)\b""").containsMatchIn(m.groupValues[1])) return listOf(search(m.groupValues[1]))
        }
        rx("""^(?:go\s+to|open|visit|launch)\s+(.+)$""").find(t)?.let { m ->
            val what = m.groupValues[1].trim()
            fun target(x: String) = if (isSite(x)) Command(Do.SITE, x) else if (isApp(x)) Command(Do.APP, x) else null
            target(what)?.let { return listOf(it) }
            val many = what.split(rx("""\s*(?:,|\band\b)\s*""")).filter { it != "" }.map { target(it) ?: if (noAi) one(it, isApp, jobs, true)?.firstOrNull() else null }
            if (many.size > 1 && many.all { it != null }) return many.filterNotNull()
        }
        if (noAi) rx("""^(?:check|find|look\s+(?:up|for)|show\s+me|see)\s+(?:out\s+)?(?:for\s+)?(?:some\s+|the\s+)?(.{3,80})$""").find(t)?.let { return listOf(search(it.groupValues[1])) }
        return null
    }
}
