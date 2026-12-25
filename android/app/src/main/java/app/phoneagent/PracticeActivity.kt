package app.phoneagent

import android.annotation.SuppressLint
import android.app.Activity
import android.app.Notification
import android.app.NotificationManager
import android.app.RemoteInput
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.Bundle
import android.view.View
import android.view.ViewGroup
import android.view.WindowInsets
import android.webkit.JavascriptInterface
import android.webkit.WebView
import android.widget.ArrayAdapter
import android.widget.BaseAdapter
import android.widget.CheckBox
import android.widget.LinearLayout
import android.widget.ListView
import android.widget.ScrollView
import android.widget.Spinner
import android.widget.TextView
import android.widget.Toast

/** A safe place to try everything: a form, a list, a web page and a pretend chat. Nothing here is real. */
class PracticeActivity : Activity() {
    companion object {
        /** While this page is in front, jobs may use this app like any other. */
        @Volatile var open = false; private set
        val done = java.util.Collections.synchronizedList(ArrayList<String>())
        private var last = "Form"
        private val names = listOf("Ravi Kumar", "Asha Rao", "Kiran Das", "Meena Iyer", "John Paul", "Sana Khan", "Vijay Nair", "Lakshmi Devi", "Arjun Singh", "Priya Shah")
        private fun friend(c: Context, text: String) = c.getSystemService(NOTIFICATION_SERVICE).let { m ->
            val b = App.note(c, "replies", "Practice friend", text)
            val a = Notification.Action.Builder(0, "Reply", App.act(c, 5, "practice", "", true)).addRemoteInputCompat()
            @Suppress("DEPRECATION")
            if (Build.VERSION.SDK_INT >= 24) b.setStyle(Notification.MessagingStyle("You").addMessage(text, System.currentTimeMillis(), "Practice friend"))
            (m as NotificationManager).notify("practice", 5, b.addAction(a.build()).build())
        }
        private fun Notification.Action.Builder.addRemoteInputCompat() = addRemoteInput(RemoteInput.Builder("text").setLabel("Reply").build())
        /** The pretend friend got an answer. */
        fun answered(c: Context, text: String) { done.add("reply: $text"); (c.getSystemService(NOTIFICATION_SERVICE) as NotificationManager).cancel("practice", 5); Engine.changed() }
    }

    private lateinit var l: Look
    private lateinit var page: LinearLayout
    private val refresh: () -> Unit = { said?.text = done.filter { it.startsWith("reply: ") }.joinToString("\n") }
    private var said: TextView? = null

    override fun onCreate(b: Bundle?) {
        super.onCreate(b); Store.load(this); l = Look(this)
        page = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setBackgroundColor(l.back) }
        setContentView(page)
        if (Build.VERSION.SDK_INT >= 30) { window.setDecorFitsSystemWindows(false); page.setOnApplyWindowInsetsListener { v, i -> val x = i.getInsets(WindowInsets.Type.systemBars() or WindowInsets.Type.displayCutout() or WindowInsets.Type.ime()); v.setPadding(x.left, x.top, x.right, x.bottom); WindowInsets.CONSUMED } }
        l.bars(window)
        show(intent.getStringExtra("page") ?: last)
    }
    override fun onNewIntent(i: Intent) { super.onNewIntent(i); if (!i.getBooleanExtra("back", false)) show(i.getStringExtra("page") ?: last) }
    override fun onStart() { super.onStart(); Engine.listeners.add(refresh) }
    override fun onStop() { Engine.listeners.remove(refresh); super.onStop() }
    override fun onResume() { super.onResume(); open = true }
    override fun onPause() { open = false; super.onPause() }

    private fun show(name: String) {
        page.removeAllViews(); done.clear(); said = null; last = name
        page.addView(l.column(10, l.row(12, l.title("Practice"), l.button("Show a job here", true) {
            if (AgentService.me == null) Toast.makeText(this, Hub.SWITCH_ON, Toast.LENGTH_LONG).show() else Hub.teach(Job().apply { this.name = Hub.fresh("Practice"); steps.clear() })
        }), l.row(6, *listOf("Form", "List", "Web page", "Chat").map { n -> l.button(n, n == name.substringBefore(',')) { show(n) } }.toTypedArray())).apply { setPadding(l.dp(16), l.dp(12), l.dp(16), l.dp(10)) })
        val body = when (name.substringBefore(',')) { "List" -> list(name.endsWith("leave")); "Web page" -> web(); "Chat" -> chat(); else -> form() }
        page.addView(body, LinearLayout.LayoutParams(-1, 0, 1f))
    }

    /** Like many apps, it empties its boxes a moment after saving. */
    private fun form(): View {
        val name = l.field("Full name"); val city = l.field("City"); val out = l.note("")
        val sizes = listOf("Small", "Medium", "Large")
        val size = Spinner(this).apply { adapter = ArrayAdapter(this@PracticeActivity, android.R.layout.simple_spinner_dropdown_item, sizes); minimumHeight = l.dp(48) }
        val gift = CheckBox(this).apply { text = "Gift wrap"; textSize = 16f; setTextColor(l.ink); minHeight = l.dp(48) }
        val save = l.button("Save order", true) {
            val line = listOf(name.text, city.text, sizes[size.selectedItemPosition], if (gift.isChecked) "gift" else "plain").joinToString(", ")
            done.add(line); out.text = done.joinToString("\n") { "Saved: $it" }
            Overlay.ui.postDelayed({ name.setText(""); city.setText(""); size.setSelection(0); gift.isChecked = false; name.requestFocus() }, 700)
        }
        return ScrollView(this).apply { addView(l.column(12, name, city, l.column(0, l.note("Size"), size), gift, l.row(8, save), out).apply { setPadding(l.dp(16), 0, l.dp(16), l.dp(16)) }) }
    }

    private class Order(val no: Int, val text: String) { var ok = false }
    private fun list(leave: Boolean): View {
        val all = ArrayList((0 until 25).map { Order(101 + it, "${names[it % names.size]}, ${it % 4 + 1} chairs") })
        val v = ListView(this).apply { divider = null }
        v.adapter = object : BaseAdapter() {
            override fun getCount() = all.size
            override fun getItem(i: Int) = all[i]
            override fun getItemId(i: Int) = all[i].no.toLong()
            override fun getView(i: Int, old: View?, up: ViewGroup): View {
                val o = all[i]
                return l.column(4, l.text("Order ${o.no}", 16f, bold = true), l.note(o.text), if (o.ok) l.text("Approved", 15f, l.accent).apply { minHeight = l.dp(48) } else l.row(8, l.button("Approve") {
                    done.add("${o.no}")
                    Overlay.ui.postDelayed({ if (leave) all.remove(o) else o.ok = true; notifyDataSetChanged() }, 400)
                })).apply { setPadding(l.dp(16), l.dp(10), l.dp(16), l.dp(10)) }
            }
        }
        return v
    }

    /** The web page tells the app what was pressed, so it can be shown and checked. */
    private class Bridge { @JavascriptInterface fun done(s: String) { done.add(s) } }
    @SuppressLint("SetJavaScriptEnabled", "AddJavascriptInterface") // only this built-in page is ever shown here
    private fun web(): View = WebView(this).apply {
        settings.javaScriptEnabled = true; addJavascriptInterface(Bridge(), "app")
        loadDataWithBaseURL(null, assets.open("practice.html").use { it.readBytes().decodeToString() }, "text/html", "utf-8", null)
    }

    private fun chat(): View {
        val out = l.text(""); said = out
        return ScrollView(this).apply { addView(l.column(12, l.note("A pretend friend writes to you, so you can try reading out and replying. Nothing is sent anywhere."),
            l.row(8, l.button("Let the friend write", true) { friend(this@PracticeActivity, "Hello! Are you coming at 5?") }), l.head("Your replies"), out).apply { setPadding(l.dp(16), 0, l.dp(16), l.dp(16)) }) }
    }
}
