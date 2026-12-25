package app.phoneagent

import android.app.Activity
import android.app.AlertDialog
import android.app.PendingIntent
import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.Bundle
import android.service.quicksettings.TileService
import android.speech.RecognizerIntent
import android.widget.ScrollView
import android.widget.Toast
import androidx.annotation.RequiresApi
import java.util.Locale

/** Listens with the phone's own speech recognition, then does what was said, or sends it as a reply. */
class SpeakActivity : Activity() {
    private val chat get() = Listener.chats[intent.getStringExtra("chat").orEmpty()]

    override fun onCreate(b: Bundle?) { super.onCreate(b); Store.load(this); if (b == null) listen() }

    private fun listen() {
        val i = Intent(RecognizerIntent.ACTION_RECOGNIZE_SPEECH).putExtra(RecognizerIntent.EXTRA_LANGUAGE_MODEL, RecognizerIntent.LANGUAGE_MODEL_FREE_FORM)
            .putExtra(RecognizerIntent.EXTRA_LANGUAGE, Store.prefs.speakLanguage.ifEmpty { Locale.getDefault().toLanguageTag() }).putExtra(RecognizerIntent.EXTRA_PROMPT, chat?.let { "Reply to ${it.name}" } ?: "What should I do?")
        try { @Suppress("DEPRECATION") startActivityForResult(i, 1) } catch (e: ActivityNotFoundException) { Toast.makeText(this, "This phone has no speech recognition. Install the Google app.", Toast.LENGTH_LONG).show(); finish() }
    }

    @Deprecated("Deprecated in Java")
    override fun onActivityResult(code: Int, result: Int, data: Intent?) {
        val text = data?.getStringArrayListExtra(RecognizerIntent.EXTRA_RESULTS)?.firstOrNull()?.trim().orEmpty(); val c = chat
        if (result != RESULT_OK || text == "") { finish(); return }
        if (c == null && Store.prefs.runSpoken) { finish(); Hub.instruct(text, true); return }
        AlertDialog.Builder(this).setTitle(if (c != null) "Send this to ${c.name}?" else "Do this?").setMessage(text).setOnCancelListener { finish() }
            .setNegativeButton("Cancel") { _, _ -> finish() }.setNeutralButton("Say it again") { _, _ -> listen() }
            .setPositiveButton(if (c != null) "Send" else "Do it") { _, _ -> finish(); if (c == null) Hub.instruct(text, true) else try { Listener.answer(this, c, text); Listener.sent(this, c, text) } catch (e: Stuck) { Toast.makeText(this, e.message, Toast.LENGTH_LONG).show() } }.show()
    }
}

/** A small window for typing a reply, for phones whose notifications have no reply box. */
class ReplyActivity : Activity() {
    override fun onCreate(b: Bundle?) {
        super.onCreate(b); Store.load(this)
        val c = Listener.chats[intent.getStringExtra("chat").orEmpty()] ?: run { finish(); return }
        val l = Look(this); val box = l.field("Your reply", lines = 2)
        setContentView(ScrollView(this).apply { setBackgroundColor(l.card); addView(l.column(12, l.text(c.name, 19f, bold = true), l.text(c.lines.lastOrNull { !it.mine }?.text.orEmpty()), box, l.row(8, l.button("Send", true) {
            val t = box.text.toString().trim(); if (t == "") return@button
            try { Listener.answer(this@ReplyActivity, c, t); Listener.sent(this@ReplyActivity, c, t); finish() } catch (e: Stuck) { Toast.makeText(this@ReplyActivity, e.message, Toast.LENGTH_LONG).show() }
        }, l.button("Read out") { Voice.say(this@ReplyActivity, c.lines.lastOrNull { !it.mine }?.text.orEmpty()) }, l.button("Cancel") { finish() })).apply { setPadding(l.dp(20), l.dp(18), l.dp(20), l.dp(18)) }) })
    }
}

/** Starts a job from its icon on the home screen. */
class JobActivity : Activity() {
    companion object { fun start(c: Context, j: Job): Intent = Intent(c, JobActivity::class.java).setAction(Intent.ACTION_VIEW).putExtra("job", j.id) }
    override fun onCreate(b: Bundle?) {
        super.onCreate(b); Store.load(this); finish()
        val j = Store.jobs.firstOrNull { it.id == intent.getStringExtra("job") }
        if (j == null) Toast.makeText(this, "This job was deleted. Remove its icon.", Toast.LENGTH_LONG).show() else if (!Hub.start(j)) Toast.makeText(this, Hub.answer, Toast.LENGTH_LONG).show()
    }
}

/** Takes text that was shared or marked in another app: as items for a job, or as an instruction. */
class ShareActivity : Activity() {
    override fun onCreate(b: Bundle?) {
        super.onCreate(b); Store.load(this)
        val text = given(); val jobs = Store.jobs.filter { it.columns.isNotEmpty() }
        if (text == "") { Toast.makeText(this, "There is no text in it.", Toast.LENGTH_LONG).show(); finish(); return }
        fun write() { finish(); MainActivity.write(this, text) }
        if (jobs.isEmpty()) { write(); return }
        AlertDialog.Builder(this).setTitle(short(text.replace('\n', ' '), 70)).setItems((jobs.map { "Add to the list of \"${it.name}\"" } + "Use it as an instruction").toTypedArray()) { _, i ->
            if (i >= jobs.size) { write(); return@setItems }
            finish(); val j = jobs[i]; val n = Learner.addRows(j, text); Store.save()
            MainActivity.show(this, j, if (n == 0) "I found no items in that text." else "$n item${if (n == 1) "" else "s"} added to the list.")
        }.setOnCancelListener { finish() }.show()
    }

    private fun given(): String {
        val t = (if (Build.VERSION.SDK_INT >= 23) intent.getCharSequenceExtra(Intent.EXTRA_PROCESS_TEXT) else null) ?: intent.getCharSequenceExtra(Intent.EXTRA_TEXT)
        if (!t.isNullOrBlank()) return t.toString().trim()
        @Suppress("DEPRECATION") val file = intent.getParcelableExtra<android.net.Uri>(Intent.EXTRA_STREAM)?.takeIf { it.scheme == "content" } ?: return ""
        return MainActivity.text(this, file).trim()
    }
}

/** The button in the quick settings, to speak an instruction from anywhere. */
@RequiresApi(24)
class Tile : TileService() {
    override fun onStartListening() { qsTile?.apply { state = if (Build.VERSION.SDK_INT >= 26 || !isLocked) android.service.quicksettings.Tile.STATE_INACTIVE else android.service.quicksettings.Tile.STATE_UNAVAILABLE; updateTile() } }
    @Suppress("DEPRECATION")
    @android.annotation.SuppressLint("StartActivityAndCollapseDeprecated")
    override fun onClick() = unlockAndRun {
        val i = Intent(this, SpeakActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        if (Build.VERSION.SDK_INT >= 34) startActivityAndCollapse(PendingIntent.getActivity(this, 9, i, PendingIntent.FLAG_IMMUTABLE)) else startActivityAndCollapse(i)
    }
}
