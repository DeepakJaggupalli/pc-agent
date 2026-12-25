package app.phoneagent

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.util.Base64
import android.util.Log
import android.view.accessibility.AccessibilityEvent
import org.json.JSONArray
import org.json.JSONObject

/** Only in the test build: lets the test script see what is on the screen and set things up. */
class TestReceiver : BroadcastReceiver() {
    override fun onReceive(c: Context, i: Intent) {
        val answer = goAsync(); fun arg(n: String) = i.getStringExtra(n).orEmpty()
        Thread {
            val out = try { act(c, arg("cmd"), arg("a"), arg("b")) } catch (e: Throwable) { "ERROR " + Log.getStackTraceString(e) }
            // With the number of the question, because Android 5 mixes answers up.
            answer.resultData = Base64.encodeToString("${arg("n")} $out".toByteArray(), Base64.NO_WRAP); answer.finish()
        }.start()
    }

    companion object { private val heard = java.util.Collections.synchronizedList(ArrayList<String>()); private val clock = java.text.SimpleDateFormat("HH:mm:ss.SSS", java.util.Locale.US) }

    private fun job(name: String) = Store.jobs.first { it.name == name }
    private fun main(f: () -> Unit): String { Overlay.ui.post(f); return "ok" }

    private fun act(c: Context, cmd: String, a: String, b: String): String {
        Store.load(c)
        val s = AgentService.me
        // Between jobs the app does not follow other apps, so forget what was on the screen before.
        if (cmd == "screen" || cmd == "state") s?.tune()
        return when (cmd) {
            "state" -> JSONObject().put("busy", Engine.busy).put("status", Engine.status).put("answer", Hub.answer).put("teaching", s?.teacher != null).put("service", s != null).put("listener", Listener.me != null).put("front", s?.let { Screen.frontApp(it) }).put("jobs", JSONArray(Store.jobs.map { it.name })).toString()
            "screen" -> Screen.alone { JSONArray().also { all ->
                // Reading the keyboard's keys can block the phone, so only say that it is there.
                val (keys, others) = s!!.windows.partition { it.type == 2 }; for (k in keys) all.put(JSONObject().put("type", 2).put("app", "keyboard").put("title", "").put("nodes", JSONArray()))
                val seen = others.mapNotNull { w -> w.root?.let { Triple(w.type, w.id, Screen.read(it, w)) } }
                val under = if (android.os.Build.VERSION.SDK_INT < 22) s.rootInActiveWindow?.takeIf { r -> seen.none { it.second == r.windowId } }?.let { Triple(1, it.windowId, Screen.read(it)) } else null
                for ((type, _, win) in seen + listOfNotNull(under)) { val list = JSONArray()
                for (n in win.all) list.put(JSONObject().put("name", n.name).put("text", n.text).put("label", if (n.editable) n.label else "").put("cls", n.cls).put("id", n.id).put("box", JSONArray(listOf(n.box.left, n.box.top, n.box.right, n.box.bottom))).put("seen", n.seen).put("on", n.on).put("tap", n.tappable).put("checked", n.info.isChecked).put("edit", n.editable))
                all.put(JSONObject().put("type", type).put("app", win.app).put("title", win.title).put("nodes", list)) } }.toString() }
            "teach" -> main { val j = if (b == "second") job(a) else Job().apply { name = a; steps.clear() }; Hub.teach(j, b == "second") }
            "job" -> job(a).json().toString()
            "rows" -> { val n = Learner.addRows(job(a), b); Store.save(); "$n" }
            "change" -> { val j = job(a); val o = j.json(); val x = JSONObject(b); for (k in x.keys()) o.put(k, x.get(k)); j.load(o); Store.save(); "ok" }
            "set" -> { Store.prefs.load(JSONObject(a)); Store.save(); "ok" }
            "run" -> main { Hub.start(job(a), b.ifEmpty { "1" }.toInt() - 1) }
            "icon" -> main { c.startActivity(JobActivity.start(c, job(a)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) }
            "say" -> main { Hub.instruct(a) }
            "open" -> main { (s ?: c).startActivity(Intent(c, if (a == "Main") MainActivity::class.java else PracticeActivity::class.java).putExtra("page", a).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) }
            "practice" -> PracticeActivity.done.toList().joinToString("\n")
            "log" -> Store.history().take(60).joinToString("\n")
            "chats" -> JSONArray(Listener.recent().map { x -> JSONObject().put("name", x.name).put("app", x.pkg).put("reply", x.reply != null).put("lines", JSONArray(x.lines.map { (if (it.mine) "me: " else "") + it.text })) }).toString()
            "reply" -> { val x = Listener.find(a)!!; Listener.answer(c, x, b); Listener.sent(c, x, b); "ok" }
            "person" -> { Store.people.add(Person().from(JSONObject(a))); Store.save(); "ok" }
            // As if the chat app had opened the chat and lost the text on the way.
            "lost" -> main { Engine.run("Testing") { val p = Store.people.first { it.name == a }; val open = { Messenger.open(c, p, "sms", "") }; Messenger(s!!).press(open(), b, "Messages", p) { open() }; null } }
            "server" -> { Ai.server = a; "ok" }
            "key" -> { Store.aiKey = a; "ok" }
            "apps" -> c.packageManager.queryIntentActivities(Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER), 0).joinToString(" ") { it.activityInfo.packageName }
            // What the phone reported while a job ran, to find out what a job waits for.
            "spy" -> if (a == "on") { heard.clear(); s!!.spy = { e -> if (heard.size < 5000) heard.add("${clock.format(java.util.Date())} ${AccessibilityEvent.eventTypeToString(e.eventType)} ${e.packageName} ${e.className} ${e.contentChangeTypes}" + if (android.os.Build.VERSION.SDK_INT >= 28) " ${e.windowChanges}" else "") }; "ok" } else { s?.spy = null; heard.toList().joinToString("\n") }
            "parse" -> Commands.parse(a, { Launcher.find(c, it) != null }, Store.jobs.map { it.name }, b == "noai").toString()
            "timed" -> { Store.timed.clear(); Store.timed.add(Timed().apply { job = job(a).id; at = b.toInt(); days = 127 }); App.plan(c); "ok" }
            else -> "ERROR no such command: $cmd"
        }
    }
}
