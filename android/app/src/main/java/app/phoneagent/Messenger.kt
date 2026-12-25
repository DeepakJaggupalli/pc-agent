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
        press(pkg, message, name)
        // From now on tell the owner when they answer.
        val saved = Store.people.firstOrNull { it === p || it.name == p.name } ?: p.also { Store.people.add(it) }
        saved.watch = true; if (saved.via == "") saved.via = way
        Store.log("Message sent to ${p.name} on $name"); Store.save()
        return p.name
    }

    private fun box(pkg: String, text: String): Pair<Win, Node>? {
        val want = plain(text).take(60)
        for (w in Screen.windows(s)) if (w.app == pkg) w.all.firstOrNull { it.editable && it.seen && plain(it.text).startsWith(want) }?.let { return w to it }
        return null
    }

    /** Presses Send beside the box that holds the text, and checks that the text left the box. */
    private fun press(pkg: String, text: String, name: String) {
        var end = SystemClock.uptimeMillis() + 25_000; var hit: Pair<Win, Node>? = null
        while (hit == null) {
            Engine.sleep(300); hit = box(pkg, text)
            if (hit == null && SystemClock.uptimeMillis() > end) {
                val says = Screen.windows(s).firstOrNull { it.app == pkg }?.root?.says?.replace('\n', ' ').orEmpty()
                throw Stuck("$name did not open a chat with this text in it." + if (says != "") " It shows: ${short(says, 160)}" else "")
            }
        }
        s.settle(2500, 400)
        val (w, n) = box(pkg, text) ?: hit
        val beside = w.all.filter { it.seen && it.on && !it.editable && it.info.isClickable && it.box.centerY() > n.box.top - n.box.height() && it.box.centerY() < n.box.bottom + n.box.height() && it.box.centerX() > n.box.centerX() }
        val send = beside.firstOrNull { it.id == "send" } ?: beside.firstOrNull { Regex("(?i)\\bsend\\b").containsMatchIn(it.name + " " + it.id.replace('_', ' ')) } ?: beside.maxByOrNull { it.box.right } ?: throw Missing("the Send button in $name")
        Engine.status("Sending")
        s.press(send)
        end = SystemClock.uptimeMillis() + 6000
        while (box(pkg, text) != null) { Engine.sleep(250); if (SystemClock.uptimeMillis() > end) throw Stuck("I pressed Send, but the text is still in the box. Please check it in $name.") }
    }
}
