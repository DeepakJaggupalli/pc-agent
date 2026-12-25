package app.phoneagent

import android.app.Notification
import android.app.PendingIntent
import android.app.RemoteInput
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.Bundle
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import java.util.concurrent.ConcurrentHashMap

class Line(val from: String, val text: String, val at: Long, val mine: Boolean)

/** One conversation, as far as its notifications showed it since the phone or app was started. */
class Chat(val key: String, val pkg: String, val name: String) {
    val id = 1000 + (key.hashCode() and 0xFFFF)
    @Volatile var lines: List<Line> = emptyList()
    @Volatile var reply: Notification.Action? = null
    @Volatile var open: PendingIntent? = null
    @Volatile var told = 0L
    /** When this app last answered by itself. */
    @Volatile var answered = 0L
    val at get() = lines.lastOrNull()?.at ?: 0L
    fun unread() = lines.takeLastWhile { !it.mine }.filter { it.at >= told }
}

/** Sees the notifications of chat apps, so it can tell about replies and answer them. Nothing leaves the phone. */
class Listener : NotificationListenerService() {
    companion object {
        private const val CHAT_TITLE = "android.conversationTitle"
        @Volatile var me: Listener? = null; private set
        val chats = ConcurrentHashMap<String, Chat>()
        fun recent(): List<Chat> = chats.values.sortedByDescending { it.at }
        fun find(name: String): Chat? = recent().let { all -> all.firstOrNull { same(it.name, name) } ?: all.firstOrNull { fits(it.name, name) } }

        /** Sends an answer through the chat's own notification, without opening the app. */
        fun answer(c: Context, chat: Chat, text: String) {
            val a = chat.reply ?: throw Stuck("${chat.name}'s message cannot be answered from here. Open the chat instead.")
            val i = Intent(); val b = Bundle(); for (r in a.remoteInputs) b.putCharSequence(r.resultKey, text)
            RemoteInput.addResultsToIntent(a.remoteInputs, i, b)
            try { a.actionIntent.send(c, 0, i) } catch (e: PendingIntent.CanceledException) { throw Stuck("This message is no longer waiting for an answer. Open the chat instead.") }
        }
        fun sent(c: Context, chat: Chat, text: String) {
            chat.lines = (chat.lines + Line("", text, System.currentTimeMillis(), true)).takeLast(40)
            Store.log("Message sent to ${chat.name}"); Store.save()
            App.post(c, chat.id, App.note(c, "jobs", "Sent to ${chat.name}", text).setTimeoutAfterCompat(6000).build())
        }
        private fun Notification.Builder.setTimeoutAfterCompat(ms: Long) = apply { if (Build.VERSION.SDK_INT >= 26) setTimeoutAfter(ms) }

        /** Somebody the owner asked to watch. */
        fun watched(chat: String, from: String, group: Boolean): Boolean = Store.prefs.watchEveryone || Store.people.any { p -> p.watch && (same(p.name, chat) || same(p.name, from) || !group && fits(chat, p.name)) }
    }

    override fun onListenerConnected() {
        me = this; Store.load(this)
        try { activeNotifications?.forEach { read(it, false) } } catch (e: RuntimeException) { }
        Engine.changed()
    }
    override fun onListenerDisconnected() { me = null; if (Build.VERSION.SDK_INT >= 24) requestRebind(ComponentName(this, Listener::class.java)); Engine.changed() }
    override fun onNotificationPosted(n: StatusBarNotification) { try { read(n, true) } catch (e: RuntimeException) { Store.log("I could not read a notification from ${n.packageName}: ${e.message}") } }

    @Suppress("DEPRECATION")
    private fun read(sbn: StatusBarNotification, tell: Boolean) {
        val n = sbn.notification; val x = n.extras; val own = sbn.packageName == packageName
        if (own && sbn.tag != "practice" || n.flags and (Notification.FLAG_GROUP_SUMMARY or Notification.FLAG_ONGOING_EVENT) != 0) return
        if (!own && Store.prefs.watchApps.split(',').none { it.trim() == sbn.packageName }) return
        val title = clean(x.getCharSequence(CHAT_TITLE)).ifEmpty { clean(x.getCharSequence(Notification.EXTRA_TITLE)) }.replace(Regex("""\s*\(\d+ [^)]*\)$"""), "")
        val group = Build.VERSION.SDK_INT >= 28 && x.getBoolean(Notification.EXTRA_IS_GROUP_CONVERSATION) || clean(x.getCharSequence(CHAT_TITLE)) != ""
        val seen = ArrayList<Line>()
        if (Build.VERSION.SDK_INT >= 24) x.getParcelableArray(Notification.EXTRA_MESSAGES)?.forEach { m ->
            val b = m as? Bundle ?: return@forEach
            val from = clean(b.getCharSequence("sender")).ifEmpty { if (Build.VERSION.SDK_INT >= 28) clean(b.getParcelable<android.app.Person>("sender_person")?.name) else "" }
            val text = clean(b.getCharSequence("text")); if (text != "") seen.add(Line(from, text, b.getLong("time"), from == ""))
        }
        if (seen.isEmpty()) { val text = clean(x.getCharSequence(Notification.EXTRA_BIG_TEXT)).ifEmpty { clean(x.getCharSequence(Notification.EXTRA_TEXT)) }; if (text != "") seen.add(Line(title, text, sbn.postTime, false)) }
        val name = title.ifEmpty { seen.lastOrNull { !it.mine }?.from.orEmpty() }
        if (name == "" || seen.isEmpty()) return

        val chat = chats.getOrPut("${sbn.packageName}|${norm(name)}") { Chat("${sbn.packageName}|${norm(name)}", sbn.packageName, name) }
        n.actions?.firstOrNull { a -> a.remoteInputs?.any { it.allowFreeFormInput } == true }?.let { chat.reply = it }
        chat.open = n.contentIntent
        val fresh = seen.filter { l -> chat.lines.none { it.text == l.text && (it.at == l.at || it.mine && l.mine) } }
        if (fresh.isEmpty()) return
        chat.lines = (chat.lines + fresh).takeLast(40)
        Engine.changed()
        val last = fresh.lastOrNull { !it.mine } ?: return
        if (!tell || !Store.prefs.watch || !own && !watched(name, last.from, group)) return
        Hub.got(this, chat, fresh.filter { !it.mine }, group)
    }
}
