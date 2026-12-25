package app.phoneagent

import android.Manifest
import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.SystemClock
import android.provider.ContactsContract.CommonDataKinds.Email
import android.provider.ContactsContract.CommonDataKinds.Phone
import android.provider.Telephony
import android.telephony.PhoneNumberUtils
import android.telephony.TelephonyManager
import java.util.Locale

/** Finds people by name: first the ones saved in this app, then the phone's contacts if that is allowed. */
object People {
    fun saved(name: String): List<Person> = Store.people.filter { same(it.name, name) }.ifEmpty { Store.people.filter { fits(it.name, name) } }
    fun mayRead(c: Context) = Build.VERSION.SDK_INT < 23 || c.checkSelfPermission(Manifest.permission.READ_CONTACTS) == PackageManager.PERMISSION_GRANTED

    fun contacts(c: Context, name: String): List<Person> {
        if (!mayRead(c)) return emptyList()
        val found = ArrayList<Person>()
        c.contentResolver.query(Uri.withAppendedPath(Phone.CONTENT_FILTER_URI, Uri.encode(name)), arrayOf(Phone.DISPLAY_NAME, Phone.NUMBER), null, null, null)?.use { q ->
            while (q.moveToNext() && found.size < 20) { val n = q.getString(0) ?: continue; val p = number(c, q.getString(1).orEmpty()); if (fits(n, name) && p != "" && found.none { it.phone == p }) found.add(Person().apply { this.name = n; phone = p }) }
        }
        c.contentResolver.query(Uri.withAppendedPath(Email.CONTENT_FILTER_URI, Uri.encode(name)), arrayOf(Email.DISPLAY_NAME, Email.ADDRESS), null, null, null)?.use { q ->
            while (q.moveToNext() && found.size < 25) { val n = q.getString(0) ?: continue; val m = q.getString(1) ?: continue; if (!fits(n, name)) continue; val same = found.firstOrNull { it.name == n && it.email == "" }; if (same != null) same.email = m else if (found.none { it.email == m }) found.add(Person().apply { this.name = n; email = m }) }
        }
        val exact = found.filter { same(it.name, name) }
        return exact.ifEmpty { found }
    }

    /** The number with its country code, such as +919848012345. A number without one belongs to the country of the SIM card. */
    fun number(c: Context, raw: String): String {
        val t = c.getSystemService(Context.TELEPHONY_SERVICE) as? TelephonyManager
        val country = listOf(t?.simCountryIso, t?.networkCountryIso, Locale.getDefault().country).firstOrNull { !it.isNullOrBlank() }.orEmpty().uppercase()
        val digits = raw.filter { it.isDigit() || it == '+' }
        return if (digits.startsWith("+")) digits else PhoneNumberUtils.formatNumberToE164(digits, country) ?: digits
    }
}

/** Writes to someone on WhatsApp, Teams or by text message. It opens the chat with the text in it, then presses Send. */
class Messenger(private val s: AgentService) {
    companion object {
        val names = mapOf("whatsapp" to "WhatsApp", "teams" to "Teams", "sms" to "Messages")
        fun app(c: Context, via: String): String? = when (via) {
            "whatsapp" -> listOf("com.whatsapp", "com.whatsapp.w4b").firstOrNull { has(c, it) }
            "teams" -> "com.microsoft.teams".takeIf { has(c, it) }
            else -> Telephony.Sms.getDefaultSmsPackage(c)
        }
        private fun has(c: Context, pkg: String) = c.packageManager.getLaunchIntentForPackage(pkg) != null

        /** Opens the chat with the text already in the box. */
        fun open(c: Context, p: Person, via: String, text: String): String {
            val pkg = app(c, via) ?: throw Missing("${names[via] ?: via} on this phone")
            val t = Uri.encode(text)
            val i = when (via) {
                "whatsapp" -> Intent(Intent.ACTION_VIEW, Uri.parse("https://api.whatsapp.com/send?phone=${People.number(c, p.phone).filter { it.isDigit() }}&text=$t"))
                "teams" -> Intent(Intent.ACTION_VIEW, Uri.parse("https://teams.microsoft.com/l/chat/0/0?users=${Uri.encode(p.email)}&message=$t"))
                else -> Intent(Intent.ACTION_SENDTO, Uri.parse("smsto:${p.phone}")).putExtra("sms_body", text)
            }
            try { c.startActivity(i.setPackage(pkg).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) } catch (e: ActivityNotFoundException) { throw Stuck("${names[via]} did not open the chat.") }
            return pkg
        }
        fun ways(c: Context, p: Person) = listOf("whatsapp", "teams", "sms").filter { app(c, it) != null && (if (it == "teams") p.email != "" else p.phone != "") }
    }

    private fun choose(who: String, via: String): Person {
        val known = People.saved(who).filter { if (via == "teams") it.email != "" else if (via != "") it.phone != "" else it.phone != "" || it.email != "" }
        val all = known.ifEmpty { People.contacts(s, who).filter { if (via == "teams") it.email != "" else via == "" || it.phone != "" } }
        if (all.size == 1) return all[0]
        if (all.isNotEmpty()) {
            val few = all.take(5); val i = Overlay.ask("Which $who?", "", *few.map { "${it.name}\n${it.phone.ifEmpty { it.email }}" }.toTypedArray(), "None of these")
            return few.getOrNull(i) ?: throw Declined("choosing a person")
        }
        val typed = Overlay.askText("How do I reach $who?", if (via == "teams") "Type the e-mail address they use in Teams." else "Type their phone number, or their e-mail address for Teams.") ?: throw Declined("adding $who")
        val p = People.saved(who).firstOrNull() ?: Person().apply { name = who; Store.people.add(this) }
        if ('@' in typed) p.email = typed.trim() else { p.phone = People.number(s, typed); if (p.phone.count { it.isDigit() } < 6) throw Stuck("\"$typed\" is not a phone number.") }
        Store.save()
        return p
    }

    /** [sure]: false when the instruction was not completely clear, so the message is always shown first. */
    fun send(who: String, message: String, via: String, sure: Boolean = true): String {
        if (message.isBlank()) throw Stuck("There is no message to send.")
        val p = choose(who, via)
        val ways = Messenger.ways(s, p)
        var way = via.ifEmpty { p.via }
        if (way !in ways) {
            if (way != "" && via != "") throw Stuck(if (app(s, way) == null) if (way == "sms") "I found no app for text messages on this phone." else "${names[way]} is not on this phone." else "I have no ${if (way == "teams") "e-mail address" else "phone number"} for ${p.name}.")
            if (ways.isEmpty()) throw Stuck(if (p.phone == "" && p.email == "") "I have no phone number or e-mail address for ${p.name}." else "I found no app on this phone to write to ${p.name} with. I can use WhatsApp, text messages, and Teams when I know their e-mail address.")
            way = if (ways.size == 1) ways[0] else ways.getOrNull(Overlay.ask("How shall I write to ${p.name}?", "", *ways.map { if (it == "sms") "Text message" else names[it]!! }.toTypedArray())) ?: throw Declined("choosing an app")
        }
        val name = names[way]!!
        if ((!sure || Store.prefs.askBeforeSending && !p.trusted) && !Overlay.yes(if (way == "sms") "Send this text message?" else "Send this on $name?", "To: ${p.name} (${if (way == "teams") p.email else p.phone})\n\n$message", "Send", "Don't send")) throw Declined("sending to ${p.name}")
        Engine.status("Opening $name")
        val pkg = open(s, p, way, message)
        press(pkg, message, name, p) { open(s, p, way, message) }
        // From now on tell the owner when they answer.
        val saved = Store.people.firstOrNull { it === p || it.name == p.name } ?: p.also { Store.people.add(it) }
        saved.watch = true; if (saved.via == "") saved.via = way
        Store.log("Message sent to ${p.name} on $name"); Store.save()
        return p.name
    }

    /** A message of only smileys has no letters to compare. */
    private fun holds(box: String, text: String): Boolean {
        fun bare(t: String) = t.filterNot { it.isWhitespace() }
        val want = plain(text).take(60)
        return if (want != "") plain(box).startsWith(want) else bare(box).startsWith(bare(text).take(60))
    }

    private fun box(pkg: String, text: String): Pair<Win, Node>? {
        for (w in Screen.windows(s)) if (w.app == pkg) w.all.firstOrNull { it.editable && it.seen && holds(it.text, text) }?.let { return w to it }
        return null
    }

    /** The empty box at the bottom of a chat that has this person's name or number at the top. */
    private fun emptyBox(pkg: String, p: Person): Node? {
        val number = p.phone.filter { it.isDigit() }.takeLast(7); val high = s.size().y
        for (w in Screen.windows(s)) if (w.app == pkg) {
            val n = w.all.singleOrNull { it.editable && it.seen } ?: continue
            if (n.box.centerY() < high / 2 || n.value(n.label) != "") continue
            val top = w.all.filter { it.seen && !it.editable && it.box.centerY() < high / 5 }.map { it.text.ifEmpty { it.desc } }
            if (top.any { fits(it, p.name) || number.length == 7 && number in it.filter { c -> c.isDigit() } }) return n
        }
        return null
    }

    /** The buttons that may be Send, the most likely one first. It may need a moment to appear or wake up once there is text. */
    private fun buttons(pkg: String, text: String, name: String): List<Node> {
        val start = SystemClock.uptimeMillis()
        while (true) {
            val waited = SystemClock.uptimeMillis() - start
            val (w, n) = box(pkg, text) ?: throw Stuck("The text left the box in $name before I pressed Send. Please check it there.")
            // Beside the box or below it, but not above it: there are the messages.
            val high = n.box.height(); val near = w.all.filter { it.seen && !it.editable && it.info.isClickable && it.box.centerX() > n.box.centerX() && it.box.centerY() > n.box.top - high / 4 && it.box.centerY() < n.box.bottom + high }
            val named = near.filter { it.id == "send" || it.name.startsWith("send", true) }.sortedBy { it.name.length }
            // On a phone in another language only its inner name says so, and other things may have that word in theirs.
            val inner = near.filter { it !in named && Regex("(?i)(^|[^a-z])send([^a-z]|$)").containsMatchIn(it.id) }.sortedByDescending { it.id.contains("button", true) }
            if (named.any { it.on } || waited > 1500 && inner.any { it.on }) return (named + inner).filter { it.on }
            if (waited > 3000) {
                if (named.isNotEmpty() || inner.isNotEmpty()) throw Stuck("The Send button in $name is greyed out.")
                return listOf(near.filter { it.on && it.box.centerY() < n.box.bottom + high / 4 }.maxByOrNull { it.box.right } ?: throw Missing("the Send button in $name"))
            }
            Engine.sleep(250)
        }
    }

    /** Presses Send beside the box that holds the text, and checks that the text left the box. [open] opens the chat once more. */
    fun press(pkg: String, text: String, name: String, p: Person, open: () -> Unit) {
        val start = SystemClock.uptimeMillis(); var end = start + 25_000; var hit: Pair<Win, Node>? = null; var typed = false; var again = false
        while (hit == null) {
            Engine.sleep(300); hit = box(pkg, text); val now = SystemClock.uptimeMillis()
            // Now and then a chat app opens the chat but loses the text on the way. Then type it.
            if (hit == null && !typed && now > start + 6000) emptyBox(pkg, p)?.let { try { s.write(it, text); typed = true } catch (e: Gone) { } }
            // Or it does not come up at all.
            if (hit == null && !again && now > start + 9000 && Screen.windows(s).none { it.app == pkg }) { again = true; end += 5000; open() }
            if (hit == null && now > end) {
                val says = Screen.windows(s).firstOrNull { it.app == pkg }?.root?.says?.replace('\n', ' ').orEmpty()
                throw Stuck("$name did not open a chat with this text in it." + if (says != "") " It shows: ${short(says, 160)}" else "")
            }
        }
        s.settle(2500, 400)
        if (typed && plain((box(pkg, text) ?: hit).second.text) != plain(text)) throw Stuck("The box in $name does not show exactly this text. Please check it there.")
        Engine.status("Sending")
        val all = buttons(pkg, text, name)
        for ((i, send) in all.withIndex()) {
            try { s.press(send) } catch (e: Gone) { if (i == all.size - 1) throw e; continue }
            end = SystemClock.uptimeMillis() + if (i < all.size - 1) 4000 else 6000
            // Sent means that the chat is still there and its box no longer holds the text.
            while (true) {
                val full = box(pkg, text) != null
                if (!full && Screen.windows(s).any { w -> w.app == pkg && w.all.any { it.editable && it.seen } }) return
                if (SystemClock.uptimeMillis() > end) { if (full) break; throw Stuck("I pressed Send, but I cannot see whether the message went out. Please check it in $name.") }
                Engine.sleep(250)
            }
        }
        throw Stuck("I pressed Send, but the text is still in the box. Please check it in $name.")
    }
}
