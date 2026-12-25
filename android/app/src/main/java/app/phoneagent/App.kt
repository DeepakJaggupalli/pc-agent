package app.phoneagent

import android.Manifest
import android.app.AlarmManager
import android.app.Application
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.RemoteInput
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.VibrationEffect
import android.os.Vibrator
import java.util.Calendar

class App : Application() {
    override fun onCreate() {
        super.onCreate()
        Store.load(this)
        if (Build.VERSION.SDK_INT >= 26) getSystemService(NotificationManager::class.java).apply {
            createNotificationChannel(NotificationChannel("replies", "Replies", NotificationManager.IMPORTANCE_HIGH).apply { description = "When someone you watch for writes to you" })
            createNotificationChannel(NotificationChannel("jobs", "Jobs", NotificationManager.IMPORTANCE_DEFAULT).apply { description = "When a job is finished or waits for you" })
        }
    }

    companion object {
        private val FIXED = if (Build.VERSION.SDK_INT >= 23) PendingIntent.FLAG_IMMUTABLE else 0
        fun canNotify(c: Context) = Build.VERSION.SDK_INT < 33 || c.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED

        fun open(c: Context, code: Int, i: Intent): PendingIntent = PendingIntent.getActivity(c, code, i.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK), PendingIntent.FLAG_UPDATE_CURRENT or FIXED)
        fun act(c: Context, code: Int, what: String, chat: String, typed: Boolean = false): PendingIntent {
            // Someone just pressed a button, so it should not wait behind the messages of other apps.
            val i = Intent(c, Act::class.java).setAction(what).putExtra("chat", chat).addFlags(Intent.FLAG_RECEIVER_FOREGROUND)
            // The phone adds the typed reply to this one, so it must stay changeable.
            val open = if (!typed) FIXED else if (Build.VERSION.SDK_INT >= 31) PendingIntent.FLAG_MUTABLE else 0
            return PendingIntent.getBroadcast(c, code, i, PendingIntent.FLAG_UPDATE_CURRENT or open)
        }
        fun wake(c: Context): PendingIntent = PendingIntent.getBroadcast(c, 1, Intent(c, Wake::class.java).setAction("due").addFlags(Intent.FLAG_RECEIVER_FOREGROUND), PendingIntent.FLAG_UPDATE_CURRENT or FIXED)

        @Suppress("DEPRECATION")
        fun note(c: Context, channel: String, title: String, text: String): Notification.Builder = (if (Build.VERSION.SDK_INT >= 26) Notification.Builder(c, channel) else Notification.Builder(c).setPriority(if (channel == "replies") Notification.PRIORITY_HIGH else Notification.PRIORITY_DEFAULT).setDefaults(Notification.DEFAULT_ALL))
            .setSmallIcon(R.drawable.note).setContentTitle(title).setContentText(text).setStyle(Notification.BigTextStyle().bigText(text)).setAutoCancel(true).setColor(0xFF1C5BB8.toInt()).setShowWhen(true)
        fun post(c: Context, id: Int, n: Notification) { if (canNotify(c)) (c.getSystemService(NOTIFICATION_SERVICE) as NotificationManager).notify(id, n) }
        fun clear(c: Context, id: Int) = (c.getSystemService(NOTIFICATION_SERVICE) as NotificationManager).cancel(id)
        fun tell(c: Context, title: String, text: String, id: Int = 7) = post(c, id, note(c, "jobs", title, text).setContentIntent(open(c, 7, Intent(c, MainActivity::class.java))).build())

        @Suppress("DEPRECATION")
        fun buzz(c: Context) { val v = c.getSystemService(VIBRATOR_SERVICE) as? Vibrator ?: return; if (Build.VERSION.SDK_INT >= 26) v.vibrate(VibrationEffect.createOneShot(60, VibrationEffect.DEFAULT_AMPLITUDE)) else v.vibrate(60) }

        /** Asks the phone to wake this app for the next timed job. */
        fun plan(c: Context) {
            val am = c.getSystemService(ALARM_SERVICE) as AlarmManager; val i = wake(c)
            am.cancel(i)
            val at = if (Store.prefs.schedules) Store.timed.filter { it.on }.mapNotNull(::next).minOrNull() else null
            if (at == null) return
            if (Build.VERSION.SDK_INT >= 31 && !am.canScheduleExactAlarms()) am.setAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, at, i)
            else if (Build.VERSION.SDK_INT >= 23) am.setExactAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, at, i)
            else am.setExact(AlarmManager.RTC_WAKEUP, at, i)
        }

        /** The next time a job is due, or null when no day is chosen. */
        fun next(t: Timed): Long? {
            val c = Calendar.getInstance().apply { set(Calendar.HOUR_OF_DAY, t.at / 60); set(Calendar.MINUTE, t.at % 60); set(Calendar.SECOND, 0); set(Calendar.MILLISECOND, 0) }
            for (i in 0..7) { if (c.timeInMillis > System.currentTimeMillis() && t.days and (1 shl day(c)) != 0) return c.timeInMillis; c.add(Calendar.DAY_OF_YEAR, 1) }
            return null
        }
        /** Monday is 0. */
        fun day(c: Calendar) = (c.get(Calendar.DAY_OF_WEEK) + 5) % 7
    }
}

/** Called by the phone after a restart, after an update, and when a timed job is due. */
class Wake : BroadcastReceiver() {
    override fun onReceive(c: Context, i: Intent) {
        Store.load(c)
        when (i.action) {
            Intent.ACTION_BOOT_COMPLETED -> { App.plan(c); Hub.restarted() }
            Intent.ACTION_MY_PACKAGE_REPLACED, Intent.ACTION_TIME_CHANGED, Intent.ACTION_TIMEZONE_CHANGED -> App.plan(c)
            "due" -> Hub.due(c)
        }
    }
}

/** The buttons on this app's own notifications. */
class Act : BroadcastReceiver() {
    override fun onReceive(c: Context, i: Intent) {
        if (i.action == "practice") { PracticeActivity.answered(c, clean(RemoteInput.getResultsFromIntent(i)?.getCharSequence("text"))); return }
        val chat = Listener.chats[i.getStringExtra("chat").orEmpty()] ?: return
        when (i.action) {
            "read" -> Voice.say(c, chat.unread().ifEmpty { chat.lines.takeLast(1) }.joinToString(". ") { it.text }, chat.name + " says: ")
            "reply" -> {
                val text = clean(RemoteInput.getResultsFromIntent(i)?.getCharSequence("text"))
                if (text == "") return
                try { Listener.answer(c, chat, text); Listener.sent(c, chat, text) } catch (e: Exception) { App.tell(c, "Reply not sent", e.message.orEmpty(), chat.id) }
            }
        }
    }
}
