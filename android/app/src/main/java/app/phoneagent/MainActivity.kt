package app.phoneagent

import android.Manifest
import android.app.Activity
import android.app.AlertDialog
import android.app.TimePickerDialog
import android.content.ActivityNotFoundException
import android.content.ClipboardManager
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.content.pm.ShortcutInfo
import android.content.pm.ShortcutManager
import android.content.res.ColorStateList
import android.content.res.Configuration
import android.graphics.drawable.Icon
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.ContactsContract
import android.provider.Settings
import android.text.InputType
import android.view.Gravity
import android.view.View
import android.view.WindowInsets
import android.view.inputmethod.InputMethodManager
import android.widget.CheckBox
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.RadioButton
import android.widget.RadioGroup
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast
import androidx.annotation.RequiresApi
import org.json.JSONException
import org.json.JSONObject
import java.io.IOException
import java.lang.ref.WeakReference
import java.util.Locale

/** All the pages. */
class MainActivity : Activity() {
    companion object {
        @Volatile var inFront = false; private set
        /** The owner went to the settings to switch something on; come back when that is done. */
        @Volatile var settingUp = false
        private var me: WeakReference<MainActivity>? = null
        private var wanted: Job? = null
        private var news = ""
        /** The instruction being written, and whether it came from another app. */
        private var draft = ""
        private var given = false

        fun hide() { Overlay.ui.post { me?.get()?.let { if (inFront) it.moveTaskToBack(true) } } }
        fun write(c: Context, text: String) { draft = text; given = true; show(c, null) }
        fun text(c: Context, u: Uri): String = try { c.contentResolver.openInputStream(u)?.use { it.readBytes().decodeToString() }.orEmpty().removePrefix("\uFEFF") } catch (e: IOException) { "" } catch (e: SecurityException) { "" }
        fun show(c: Context, j: Job?, text: String = "") { Overlay.ui.post { wanted = j; news = text; (AgentService.me ?: c).startActivity(Intent(c, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP)) } }
    }

    private lateinit var l: Look
    private lateinit var root: LinearLayout
    private lateinit var scroll: ScrollView
    private var tab = 0
    private val stack = ArrayList<() -> View>()
    private val lives = ArrayList<() -> Unit>()
    private var queued = false
    private val changed: () -> Unit = { if (!queued) { queued = true; Overlay.ui.postDelayed({ queued = false; for (r in lives.toList()) r() }, 80) } }
    private val answers = HashMap<Int, (Intent?) -> Unit>()

    override fun onCreate(b: Bundle?) { super.onCreate(b); Store.load(this); me = WeakReference(this); tab = b?.getInt("tab") ?: 0; build() }
    override fun onSaveInstanceState(b: Bundle) { super.onSaveInstanceState(b); b.putInt("tab", tab) }
    override fun onStart() { super.onStart(); Engine.listeners.add(changed) }
    override fun onStop() { Engine.listeners.remove(changed); Store.save(); super.onStop() }
    override fun onPause() { inFront = false; super.onPause() }
    override fun onResume() {
        super.onResume(); inFront = true; settingUp = false; Hub.seen()
        val j = wanted; val g = given; wanted = null; given = false
        if (j != null) { if (j !in Store.jobs) Store.jobs.add(0, j); tab = 1; stack.clear(); val note = news; news = ""; stack.add { job(j, note) } } else if (g) { tab = 0; stack.clear() }
        draw(j != null || g)
    }
    override fun onConfigurationChanged(c: Configuration) { super.onConfigurationChanged(c); build(); draw(false) }

    @Deprecated("Deprecated in Java")
    override fun onBackPressed() { if (stack.isNotEmpty()) back() else if (tab != 0) { tab = 0; draw() } else moveTaskToBack(true) }

    // ---- the frame ----

    private fun build() {
        l = Look(this)
        root = LinearLayout(this).apply { id = R.id.own_page; orientation = LinearLayout.VERTICAL; setBackgroundColor(l.back) }
        scroll = ScrollView(this).apply { isFillViewport = true; clipToPadding = false }
        root.addView(scroll, LinearLayout.LayoutParams(-1, 0, 1f))
        root.addView(View(this).apply { setBackgroundColor(l.line) }, LinearLayout.LayoutParams(-1, 1))
        root.addView(LinearLayout(this).apply { tag = "tabs"; setBackgroundColor(l.card) })
        setContentView(root)
        if (Build.VERSION.SDK_INT >= 30) {
            window.setDecorFitsSystemWindows(false)
            root.setOnApplyWindowInsetsListener { v, i ->
                val x = i.getInsets(WindowInsets.Type.systemBars() or WindowInsets.Type.displayCutout() or WindowInsets.Type.ime()); v.setPadding(x.left, x.top, x.right, x.bottom)
                root.findViewWithTag<View>("tabs")?.visibility = if (i.isVisible(WindowInsets.Type.ime())) View.GONE else View.VISIBLE
                WindowInsets.CONSUMED
            }
        }
        l.bars(window, l.card)
    }

    private fun draw(top: Boolean = true) {
        lives.clear()
        val y = if (top) 0 else scroll.scrollY
        val page = if (stack.isNotEmpty()) stack[stack.size - 1].invoke() else when (tab) { 0 -> doPage(); 1 -> teachPage(); 2 -> replyPage(); else -> morePage() }
        page.setPadding(l.dp(20), l.dp(20), l.dp(20), l.dp(28))
        scroll.removeAllViews()
        // Lines stay readable on a tablet.
        val wide = l.dp(680); val room = resources.displayMetrics.widthPixels
        scroll.addView(FrameLayout(this).apply { addView(page, FrameLayout.LayoutParams(if (room > wide) wide else -1, -2, Gravity.CENTER_HORIZONTAL)) })
        scroll.post { scroll.scrollTo(0, y) }
        val bar = root.findViewWithTag<LinearLayout>("tabs"); bar.removeAllViews()
        val names = listOf("Do" to R.drawable.tab_do, "Teach" to R.drawable.tab_teach, "Replies" to R.drawable.tab_replies, "More" to R.drawable.tab_more)
        for ((i, n) in names.withIndex()) {
            val on = i == tab; val color = if (on) l.accent else l.soft
            bar.addView(l.text(n.first, 12f, color, on).apply {
                gravity = Gravity.CENTER; minHeight = l.dp(60); setPadding(0, l.dp(8), 0, l.dp(6)); background = l.press(android.graphics.drawable.ColorDrawable(0)); isSelected = on
                val d = getDrawable(n.second)!!.mutate(); d.setTintList(ColorStateList.valueOf(color)); d.setBounds(0, 0, l.dp(24), l.dp(24)); setCompoundDrawables(null, d, null, null); compoundDrawablePadding = l.dp(2)
                isClickable = true; isFocusable = true; contentDescription = n.first + if (on) ", selected" else ""
                setOnClickListener { keysAway(); tab = i; stack.clear(); draw() }
            }, LinearLayout.LayoutParams(0, -2, 1f))
        }
    }

    private fun open(page: () -> View) { keysAway(); stack.add(page); draw() }
    private fun back() { keysAway(); stack.removeAt(stack.size - 1); Store.save(); draw() }
    private fun keysAway() { currentFocus?.let { (getSystemService(INPUT_METHOD_SERVICE) as InputMethodManager).hideSoftInputFromWindow(it.windowToken, 0); it.clearFocus() } }
    /** A part of a page that follows what is going on. */
    private fun live(make: () -> View?): View { val f = FrameLayout(this); val r = { f.removeAllViews(); val v = make(); f.visibility = if (v == null) View.GONE else View.VISIBLE; if (v != null) f.addView(v) }; r(); lives.add(r); return f }
    private fun toast(s: String) = Toast.makeText(this, s, Toast.LENGTH_LONG).show()
    private fun sure(title: String, text: String, yes: String, then: () -> Unit) { AlertDialog.Builder(this).setTitle(title).setMessage(text).setPositiveButton(yes) { _, _ -> then() }.setNegativeButton("Cancel", null).show() }
    private fun head(title: String, up: String = "Back"): View = l.column(6, l.text("‹ $up", 15f, l.accent, true).apply { minHeight = l.dp(44); gravity = Gravity.CENTER_VERTICAL; isClickable = true; isFocusable = true; background = l.press(android.graphics.drawable.ColorDrawable(0)); setOnClickListener { back() } }, l.title(title))
    private fun choice(options: List<String>, now: Int, changed: (Int) -> Unit) = RadioGroup(this).apply {
        for ((i, o) in options.withIndex()) addView(RadioButton(this@MainActivity).apply { id = i + 1; text = o; textSize = 16f; setTextColor(l.ink); minHeight = l.dp(44) })
        check(now + 1); setOnCheckedChangeListener { _, id -> changed(id - 1) }
    }
    private fun labelled(name: String, v: View) = l.column(6, l.note(name), v.apply { contentDescription = null; if (this is EditText) hint = name })
    private fun ask(i: Intent, then: (Intent?) -> Unit) { val code = 100 + answers.size; answers[code] = then; try { @Suppress("DEPRECATION") startActivityForResult(i, code) } catch (e: ActivityNotFoundException) { toast("There is no app for this on the phone.") } }
    @Deprecated("Deprecated in Java")
    override fun onActivityResult(code: Int, result: Int, data: Intent?) { super.onActivityResult(code, result, data); if (result == RESULT_OK) answers[code]?.invoke(data) }
    override fun onRequestPermissionsResult(code: Int, p: Array<out String>, r: IntArray) { super.onRequestPermissionsResult(code, p, r); if (r.any { it != PackageManager.PERMISSION_GRANTED } && !(Build.VERSION.SDK_INT >= 23 && p.any { shouldShowRequestPermissionRationale(it) })) appInfo(); draw(false) }

    // ---- setting up ----

    private fun appInfo() = startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:$packageName")))
    private fun hands() {
        settingUp = true; val me = ComponentName(this, AgentService::class.java).flattenToString()
        startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS).putExtra(":settings:fragment_args_key", me).putExtra(":settings:show_fragment_args", Bundle().apply { putString(":settings:fragment_args_key", me) }))
        toast("Choose Phone Agent and switch it on. It may be under \"Downloaded apps\".")
    }
    private fun ears() {
        val me = ComponentName(this, Listener::class.java).flattenToString()
        try { startActivity(if (Build.VERSION.SDK_INT >= 30) Intent(Settings.ACTION_NOTIFICATION_LISTENER_DETAIL_SETTINGS).putExtra(Settings.EXTRA_NOTIFICATION_LISTENER_COMPONENT_NAME, me) else Intent("android.settings.ACTION_NOTIFICATION_LISTENER_SETTINGS")) }
        catch (e: ActivityNotFoundException) { startActivity(Intent("android.settings.ACTION_NOTIFICATION_LISTENER_SETTINGS")) }
    }

    private fun part(title: String, about: String, on: Boolean, button: String, act: () -> Unit) = l.panel(l.text((if (on) "✓  " else "") + title, 16f, if (on) l.soft else l.ink, true), if (on) null else l.note(about), if (on) null else l.row(8, l.button(button, true, act)))
    private fun handsPart() = l.panel(l.text("Let me see and tap", 17f, bold = true), l.note("In the accessibility settings, choose Phone Agent and switch it on. Without this I can only open apps."), l.row(8, l.button("Switch on", true, ::hands), if (Build.VERSION.SDK_INT >= 33) l.button("The switch is grey") { grey() } else null))
    private fun grey() = AlertDialog.Builder(this).setTitle("If the switch is grey").setMessage("Android protects this switch for apps that do not come from the Play Store.\n\n1. Try to switch it on once, and close the message.\n2. Open App info and tap the three dots at the top.\n3. Choose \"Allow restricted settings\".\n4. Go back and switch it on.\n\nIf your company manages this phone, its IT team decides whether this is allowed.").setPositiveButton("Open App info") { _, _ -> appInfo() }.setNegativeButton("Close", null).show()

    private fun setup(): View = l.column(12, head("Set up", "More"),
        live { l.column(12,
            if (AgentService.me == null) handsPart() else part("I can see and tap", "", true, "") {},
            part("Tell me about replies", "Lets me see the notifications of your chat apps, tell you who answered, and send your reply.", Listener.me != null, "Switch on", ::ears),
            if (Build.VERSION.SDK_INT >= 33) part("Show notifications", "So I can tell you when a job is finished or someone answers.", App.canNotify(this), "Allow") { requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), 1) } else null,
            if (Build.VERSION.SDK_INT >= 23) part("Find people in my contacts", "So \"Message Ravi\" finds Ravi's number by itself. You can also type numbers instead.", People.mayRead(this), "Allow") { requestPermissions(arrayOf(Manifest.permission.READ_CONTACTS), 2) } else null) })

    // ---- Do ----

    private fun doPage(): View {
        val box = l.field("Type an instruction, or press Speak", draft, 2) { draft = it }
        fun go() { val t = box.text.toString(); keysAway(); if (t.isBlank()) toast("Type what I should do first.") else { box.setText(""); Hub.instruct(t) } }
        return l.column(14, l.title("What should I do?"),
            live { if (AgentService.me == null) handsPart() else null },
            box, l.row(8, l.button("Do it", true, ::go), l.button("Speak") { startActivity(Intent(this, SpeakActivity::class.java)) }),
            live { if (!Engine.busy) null else l.panel(l.text(Engine.status.ifEmpty { "Working" }), l.row(8, l.button("Stop") { Engine.stop() })) },
            live { if (Hub.answer == "" || Engine.busy) null else l.panel(l.text(Hub.answer).apply { setTextIsSelectable(true) }, l.row(8, l.button("Read it out") { Voice.say(this, Hub.answer) }, if (Hub.did.isEmpty()) null else l.button("Keep these steps as a job", act = ::keep), l.button("Clear") { Hub.answer = ""; Voice.quiet(); changed() })) },
            l.head("For example").apply { setPadding(0, l.dp(8), 0, 0) },
            *listOf("Message Ravi: I will be 10 minutes late", "Open chrome and teams", "Open chrome, check demo courses").map { x -> l.item(x, "") { box.setText(x); box.setSelection(x.length) } }.toTypedArray(),
            live { val h = Store.history().take(8); if (h.isEmpty()) null else l.column(8, l.head("Lately").apply { setPadding(0, l.dp(8), 0, 0) }, *h.map(::happened).toTypedArray()) })
    }
    private fun happened(line: String): View { val at = line.substringBefore('|'); return l.note("${at.substringAfter(' ')}   ${line.substringAfter('|')}") }

    private fun keep() {
        val j = Job().apply { name = Hub.fresh("My job"); steps.addAll(Hub.did.map { it.copy() }) }
        Store.jobs.add(0, j); Hub.did = emptyList(); Store.save(); tab = 1; open { job(j) }
    }

    // ---- Teach ----

    private fun teachPage(): View {
        val name = l.field("Name, such as \"Approve orders\"")
        return l.column(14, l.title("Show a job once"), l.note("Do it once while I watch. I learn the taps and typing, then do the 2nd, 3rd and all the rest."),
            live { if (AgentService.me == null) handsPart() else null },
            l.panel(l.text("A new job", 17f, bold = true), name, l.row(8, l.button("Show me", true) {
                if (AgentService.me == null) { toast(Hub.SWITCH_ON); return@button }
                val j = Job().apply { this.name = Hub.fresh(name.text.toString().trim().ifEmpty { "New job" }); steps.clear() }
                keysAway(); Hub.teach(j)
            }, l.button("Practice first") { startActivity(Intent(this, PracticeActivity::class.java)) }), l.note("Go to the app you need, do the job for one item, then press Done in the strip at the top. Tap one thing at a time.")),
            live { if (Store.jobs.isEmpty()) null else l.column(10, l.head("My jobs"), *Store.jobs.map { j -> l.item(j.name, about(j)) { open { job(j) } } }.toTypedArray()) })
    }

    private fun about(j: Job): String {
        val n = j.steps.count { it.on }; val steps = "$n step${if (n == 1) "" else "s"}"
        return steps + when { n == 0 -> ""; j.untilDone -> ", until the list is finished"; j.done >= j.total -> ", all ${j.total} done"; else -> ", ${j.done} of ${j.total} done" }
    }

    private fun job(j: Job, note: String = ""): View {
        val from = l.field("From", "${(if (j.done >= j.total) 0 else j.done) + 1}", type = InputType.TYPE_CLASS_NUMBER).apply { minWidth = l.dp(72); gravity = Gravity.CENTER }
        return l.column(14, head(j.name, "My jobs"),
            if (note == "") null else l.panel(l.text(note)),
            l.field("Name", j.name) { j.name = it.trim().ifEmpty { "New job" } },
            l.panel(l.row(8, l.button(if (j.done in 1 until j.total) "Do the rest" else "Do it now", true) { keysAway(); Store.save(); val n = (from.text.toString().toIntOrNull() ?: 1) - 1
                if (n >= j.total) toast("There is no item ${n + 1} yet. Add it to the list first.") else Hub.start(j, n.coerceAtLeast(0)).let { if (!it) toast(Hub.answer) } },
                l.text("from item").apply { minHeight = l.dp(48); gravity = Gravity.CENTER_VERTICAL }, from),
                l.row(8, l.button("Show the next one too") { keysAway(); Hub.teach(j, true) }, l.button("Show it again") { sure("Learn it again?", "This replaces the steps and the list of \"${j.name}\".", "Learn again") { Hub.teach(j) } })),
            if (j.columns.isNotEmpty()) items(j) else l.panel(l.toggle("Keep going until there are no more items", j.untilDone) { j.untilDone = it },
                l.note("Or how many in total, including the ones you showed"), l.number("How many", j.times) { j.times = it.coerceIn(1, 9999) }),
            l.toggle("Let me check the first one before you do the rest", j.checkFirst) { j.checkFirst = it },
            l.head("Steps"), *j.steps.mapIndexed { i, st -> l.item("${i + 1}. ${st.describe()}", listOfNotNull(if (st.on) null else "Switched off", if (st.askFirst) "Asks first" else null).joinToString(", ")) { open { step(j, st) } } }.toTypedArray(),
            l.row(8, l.button("Add a step") { open { newStep(j) } }, l.button("Do it at a set time") { val t = Timed().apply { job = j.id }; Store.timed.add(t); open { timed(t) } }, if (Build.VERSION.SDK_INT >= 26) l.button("Put it on the home screen") { pin(j) } else null),
            l.row(8, l.button("Copy") { val c = j.copy(); c.id = Job().id; c.name = Hub.fresh(j.name); Store.jobs.add(0, c); stack.clear(); open { job(c) } },
                l.button("Delete") { sure("Delete this job?", "\"${j.name}\" and its list will be removed.", "Delete") { Store.jobs.remove(j); Store.timed.removeAll { it.job == j.id }; App.plan(this); back() } }).apply { setPadding(0, l.dp(10), 0, 0) })
    }

    @RequiresApi(26)
    private fun pin(j: Job) {
        val m = getSystemService(ShortcutManager::class.java)
        if (m == null || !m.isRequestPinShortcutSupported) { toast("The home screen of this phone does not allow it."); return }
        Store.save()
        m.requestPinShortcut(ShortcutInfo.Builder(this, j.id).setShortLabel(short(j.name, 24)).setIcon(Icon.createWithResource(this, R.drawable.icon)).setIntent(JobActivity.start(this, j)).build(), null)
    }

    private fun items(j: Job): View = l.panel(l.text("The list", 17f, bold = true), l.note(j.columns.joinToString(", ") + " change each time."),
        *j.rows.take(100).mapIndexed { i, r -> l.item("${i + 1}. " + j.columns.joinToString(", ") { r[it].orEmpty().ifEmpty { "-" } }, if (i < j.done) "Done" else "") { open { row(j, r) } } }.toTypedArray(),
        if (j.rows.size > 100) l.note("and ${j.rows.size - 100} more") else null,
        l.note("You can also share text or a CSV file from another app to Phone Agent."),
        l.row(8, l.button("Add an item") { val r = LinkedHashMap<String, String>(); for (c in j.columns) r[c] = ""; j.rows.add(r); open { row(j, r) } },
            l.button("Paste a list") { val t = (getSystemService(CLIPBOARD_SERVICE) as ClipboardManager).primaryClip?.takeIf { it.itemCount > 0 }?.getItemAt(0)?.coerceToText(this)?.toString().orEmpty(); added(j, t, "Copy the rows in your sheet first, then press this.") },
            l.button("From a file") { ask(Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*").putExtra(Intent.EXTRA_MIME_TYPES, arrayOf("text/*", "application/csv", "application/vnd.ms-excel"))) { d -> d?.data?.let { u -> added(j, text(u), "I found no rows in that file. Save the sheet as CSV first.") } } }),
        if (j.rows.size > j.done) l.row(8, l.button("Remove the items not done yet") { sure("Remove them?", "${j.rows.size - j.done} items that are not done yet will be removed from the list.", "Remove") { while (j.rows.size > j.done) j.rows.removeAt(j.rows.size - 1); Store.save(); draw(false) } }) else null)

    private fun added(j: Job, t: String, none: String) { val n = Learner.addRows(j, t); if (n == 0) toast(none) else { Store.save(); toast("$n added."); draw(false) } }
    private fun text(u: Uri) = text(this, u)

    private fun row(j: Job, r: LinkedHashMap<String, String>): View = l.column(14, head("Item ${j.rows.indexOfFirst { it === r } + 1}", j.name),
        *j.columns.map { c -> labelled(c, l.field(c, r[c].orEmpty()) { r[c] = it }) }.toTypedArray(),
        l.note("Leave a box empty to use the same as the first time. Write - for nothing."),
        l.row(8, l.button("Next item", true) { val i = j.rows.indexOfFirst { it === r }; val n = j.rows.getOrNull(i + 1) ?: LinkedHashMap<String, String>().also { x -> for (c in j.columns) x[c] = ""; j.rows.add(x) }; stack.removeAt(stack.size - 1); open { row(j, n) } },
            l.button("Remove this item") { val i = j.rows.indexOfFirst { it === r }; if (i >= 0) { j.rows.removeAt(i); if (i < j.done) j.done-- }; back() }))

    private fun step(j: Job, st: Step): View {
        val t = st.target; val words = st.kind !in setOf(Kind.TAP, Kind.HOLD)
        return l.column(14, head("Step ${j.steps.indexOf(st) + 1}", j.name), l.note(st.describe()),
            if (words) labelled(st.kind.label, l.field(st.kind.label, st.text, 2) { st.text = it }) else null,
            if (words && st.kind == Kind.MESSAGE) l.note("Write it as \"Name: message\".") else null,
            if (words) l.note("You can use {n} for the item number, {date}, {time}, {today}, {summary}" + (if (j.columns.isEmpty()) "" else ", " + j.columns.joinToString(", ") { "{$it}" }) + ".") else null,
            if (t != null && !words && !t.spot) l.panel(l.text("For the next items, use", 16f, bold = true), choice(Follow.entries.filter { it != Follow.PLACE || t.inRow }.map { it.label }, st.follow.ordinal) { st.follow = Follow.entries[it] }) else null,
            l.toggle("Do this step", st.on) { st.on = it }, l.toggle("Ask me before this step", st.askFirst) { st.askFirst = it },
            l.row(8, l.button("Move up") { move(j, st, -1) }, l.button("Move down") { move(j, st, 1) }, l.button("Remove") { j.steps.remove(st); back() }))
    }
    private fun move(j: Job, st: Step, by: Int) { val i = j.steps.indexOf(st); if (i + by in j.steps.indices) { j.steps.removeAt(i); j.steps.add(i + by, st); draw(false) } }
    private fun newStep(j: Job): View = l.column(10, head("Add a step", j.name), l.note("It goes to the end. Move it up afterwards if needed. Taps and typing are learned by showing them."),
        *Kind.entries.filter { it !in setOf(Kind.TAP, Kind.HOLD, Kind.TYPE) }.map { k -> l.item(k.label, "") { val st = Step(k); j.steps.add(st); stack.removeAt(stack.size - 1); open { step(j, st) } } }.toTypedArray())

    // ---- Replies ----

    private fun replyPage(): View {
        val p = Store.prefs; val who = l.field("Name"); val what = l.field("Message", lines = 2)
        return l.column(14, l.title("Replies"), l.note("I tell you when someone answers, read it out, and send your reply."),
            live { if (Listener.me != null) null else part("Tell me about replies", "Lets me see the notifications of your chat apps. In the next screen, switch on Phone Agent.", false, "Switch on", ::ears) },
            live { val c = Listener.recent().take(8); if (c.isEmpty()) null else l.column(10, l.head("New messages"), *c.map { x -> l.item(x.name, short(x.lines.lastOrNull()?.let { (if (it.mine) "You: " else "") + it.text }.orEmpty(), 90)) { open { chat(x) } } }.toTypedArray()) },
            l.panel(l.text("Write to someone", 17f, bold = true), who, what, l.row(8, l.button("Send", true) { val a = who.text.toString().trim(); val b = what.text.toString().trim(); if (a == "" || b == "") toast("Fill in the name and the message.") else { keysAway(); what.setText(""); Hub.instruct("Message $a: $b") } })),
            l.toggle("Tell me when people I watch write", p.watch) { p.watch = it }, l.toggle("Tell me about everyone", p.watchEveryone) { p.watchEveryone = it },
            l.panel(l.text("Read new messages out loud", 16f, bold = true), choice(listOf("Only when I press Read out", "When headphones are connected", "Always"), p.readAloud) { p.readAloud = it }),
            l.panel(l.toggle("Answer for me when I'm busy", p.autoReply) { p.autoReply = it; draw(false) }, if (p.autoReply) l.field("What I should answer", p.autoText, 2) { p.autoText = it } else null,
                l.note("Only to people I watch, never in groups, and at most once an hour to each.")),
            l.head("People"), *Store.people.map { x -> l.item(x.name.ifEmpty { "No name yet" }, listOf(x.phone, x.email, if (x.watch) "watched" else "").filter { it != "" }.joinToString(", ")) { open { person(x) } } }.toTypedArray(),
            l.row(8, l.button("Add a person") { val x = Person(); Store.people.add(x); open { person(x) } }, l.button("From my contacts") { ask(Intent(Intent.ACTION_PICK, ContactsContract.CommonDataKinds.Phone.CONTENT_URI)) { d -> picked(d?.data) } }))
    }
    private fun picked(u: Uri?) {
        contentResolver.query(u ?: return, arrayOf(ContactsContract.CommonDataKinds.Phone.DISPLAY_NAME, ContactsContract.CommonDataKinds.Phone.NUMBER), null, null, null)?.use { c ->
            if (c.moveToFirst()) { val x = Person().apply { name = c.getString(0).orEmpty(); phone = People.number(this@MainActivity, c.getString(1).orEmpty()) }; Store.people.add(x); Store.save(); open { person(x) } }
        }
    }
    private fun chat(x: Chat): View {
        val box = l.field("Your reply", lines = 2)
        return l.column(14, head(x.name, "Replies"), live { l.panel(*x.lines.takeLast(12).map { l.text((if (it.mine) "You: " else if (it.from != "" && it.from != x.name) "${it.from}: " else "") + it.text, 16f, if (it.mine) l.soft else l.ink) }.toTypedArray()) },
            l.row(8, l.button("Read out") { Voice.say(this, x.lines.filter { !it.mine }.takeLast(3).joinToString(". ") { it.text }, "${x.name} says: ") }, if (x.open == null) null else l.button("Open the chat") { try { x.open?.send() } catch (e: android.app.PendingIntent.CanceledException) { Launcher.start(this, x.pkg) } }),
            if (x.reply == null) null else box, if (x.reply == null) null else l.row(8, l.button("Send", true) { val t = box.text.toString().trim(); if (t != "") try { Listener.answer(this, x, t); Listener.sent(this, x, t); box.setText("") } catch (e: Stuck) { toast(e.message.orEmpty()) } }, l.button("Speak a reply") { startActivity(Intent(this, SpeakActivity::class.java).putExtra("chat", x.key)) }))
    }
    private fun person(x: Person): View = l.column(14, head(x.name.ifEmpty { "New person" }, "Replies"),
        labelled("Name, as in the chat app", l.field("", x.name) { x.name = it.trim() }),
        labelled("Phone number with country code, such as +91", l.field("", x.phone, type = InputType.TYPE_CLASS_PHONE) { x.phone = it.trim() }),
        labelled("E-mail address used in Teams", l.field("", x.email, type = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_EMAIL_ADDRESS) { x.email = it.trim() }),
        l.panel(l.text("Write to them on", 16f, bold = true), choice(listOf("Ask me", "WhatsApp", "Teams", "Text message"), listOf("", "whatsapp", "teams", "sms").indexOf(x.via).coerceAtLeast(0)) { x.via = listOf("", "whatsapp", "teams", "sms")[it] }),
        l.toggle("Tell me when they write", x.watch) { x.watch = it }, l.toggle("Send to them without asking me first", x.trusted) { x.trusted = it },
        l.row(8, l.button("Remove") { Store.people.remove(x); back() }))

    // ---- More ----

    private fun morePage(): View = l.column(10, l.title("More"),
        l.item("Set up", "What I am allowed to do") { open(::setup) },
        l.item("Things to open", "Opened one after another when you say \"Open my things\", or after a restart") { open(::things) },
        l.item("Timed jobs", "Do a job at a set time") { open(::timedJobs) },
        l.item("AI for free instructions", if (Store.aiKey == null) "Off. Needs your own key" else "On") { open(::ai) },
        l.item("Safety", "When I ask, wait or stop") { open(::safety) },
        l.item("Speed and taps", "For slow phones and unusual apps") { open(::speed) },
        l.item("Voice", "Speaking and listening") { open(::voice) },
        l.item("History", Hub.summary()) { open(::history) },
        l.item("Backup", "Save or load your jobs, people and settings") { open(::backup) },
        l.note("Phone Agent ${packageManager.getPackageInfo(packageName, 0).versionName}").apply { setPadding(0, l.dp(8), 0, 0) })

    private fun things(): View = l.column(12, head("Things to open", "More"), l.toggle("Open them after the phone is restarted", Store.prefs.openAtStart) { Store.prefs.openAtStart = it },
        *Store.things.map { t -> l.panel(l.text(t.name.ifEmpty { t.open }, 16f, bold = true), l.row(8, l.button("Up") { val i = Store.things.indexOf(t); if (i > 0) { Store.things.removeAt(i); Store.things.add(i - 1, t); draw(false) } }, l.button("Remove") { Store.things.remove(t); draw(false) })) }.toTypedArray(),
        l.row(8, l.button("Add an app", true) { open { pickApp { a -> Store.things.add(Thing().apply { name = a.name; open = a.pkg }); back() } } }, l.button("Open them now") { Store.save(); Hub.things(); if (AgentService.me == null) toast(Hub.SWITCH_ON) }),
        l.field("Or a website, such as example.com", type = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_URI).let { f -> l.column(8, f, l.row(8, l.button("Add the website") { val w = f.text.toString().trim(); if (Commands.isSite(w)) { Store.things.add(Thing().apply { name = w; open = w }); draw() } else toast("That is not a website address.") })) })
    private fun pickApp(then: (Launcher.App) -> Unit): View = l.column(8, head("Choose an app"), *Launcher.apps(this).map { a -> l.item(a.name, "") { then(a) } }.toTypedArray())

    private val days = listOf("Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun")
    private fun clock(m: Int) = String.format(Locale.getDefault(), "%02d:%02d", m / 60, m % 60)
    private fun timedJobs(): View = l.column(12, head("Timed jobs", "More"), l.note("The phone must be unlocked. If it is locked, I start as soon as you unlock it. You get 15 seconds to skip it."), l.toggle("Timed jobs are on", Store.prefs.schedules) { Store.prefs.schedules = it; App.plan(this) },
        *Store.timed.mapNotNull { t -> val j = Store.jobs.firstOrNull { it.id == t.job } ?: return@mapNotNull null; l.item("${clock(t.at)}  ${j.name}", if (!t.on) "Switched off" else days.filterIndexed { i, _ -> t.days and (1 shl i) != 0 }.joinToString(", ").ifEmpty { "No days chosen" }) { open { timed(t) } } }.toTypedArray(),
        l.row(8, l.button("Add", true) { if (Store.jobs.isEmpty()) toast("Teach me a job first.") else { val t = Timed().apply { job = Store.jobs[0].id }; Store.timed.add(t); open { timed(t) } } }))
    private fun timed(t: Timed): View = l.column(14, head("Timed job", "Back"),
        l.panel(l.text("Which job", 16f, bold = true), choice(Store.jobs.map { it.name }, Store.jobs.indexOfFirst { it.id == t.job }) { t.job = Store.jobs[it].id }),
        l.panel(l.text("At ${clock(t.at)}", 20f, bold = true), l.row(8, l.button("Change the time") { TimePickerDialog(this, { _, h, m -> t.at = h * 60 + m; t.last = ""; App.plan(this); draw(false) }, t.at / 60, t.at % 60, android.text.format.DateFormat.is24HourFormat(this)).show() })),
        l.panel(l.text("On these days", 16f, bold = true), l.row(4, *days.mapIndexed { i, d -> CheckBox(this).apply { text = d; textSize = 15f; setTextColor(l.ink); minHeight = l.dp(44); isChecked = t.days and (1 shl i) != 0; setOnCheckedChangeListener { _, on -> t.days = if (on) t.days or (1 shl i) else t.days and (1 shl i).inv(); App.plan(this@MainActivity) } } }.toTypedArray())),
        l.toggle("On", t.on) { t.on = it; App.plan(this) }, l.row(8, l.button("Remove") { Store.timed.remove(t); App.plan(this); back() })).also { App.plan(this) }

    private fun ai(): View {
        val p = Store.prefs; val key = l.field(if (Store.aiKey == null) "Paste your key" else "A key is saved. Paste a new one to replace it", type = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD)
        val models = listOf("claude-opus-5-6" to "Opus 5.6, the best", "claude-sonnet-5-6" to "Sonnet 5.6, half the price", "claude-haiku-5-5" to "Haiku 5.5, the cheapest")
        return l.column(14, head("AI for free instructions", "More"), l.toggle("Use AI for instructions I don't understand on my own", p.useAi) { p.useAi = it },
            l.note("Create a key at platform.claude.com under API keys. It is paid by use, and kept on this phone. For each AI step, the text (or a picture) of the screen is sent to Anthropic."), key,
            l.row(8, l.button("Save the key", true) { val k = key.text.toString().trim(); if (k == "") toast("Paste the key first.") else { Store.aiKey = k; keysAway(); toast("Saved."); draw(false) } },
                l.button("Check it") { if (Store.aiKey == null) toast("Save a key first.") else { toast("Checking"); Thread { val r = Ai.check(); runOnUiThread { toast(r) } }.start() } }, if (Store.aiKey == null) null else l.button("Remove the key") { Store.aiKey = null; draw(false) }),
            l.panel(l.text("Model", 16f, bold = true), choice(models.map { it.second }, models.indexOfFirst { it.first == p.aiModel }.coerceAtLeast(0)) { p.aiModel = models[it].first }),
            if (Build.VERSION.SDK_INT >= 30) l.toggle("Let the AI see pictures of the screen when text is not enough", p.aiPictures) { p.aiPictures = it } else null,
            l.toggle("Let the AI use payment and banking apps", p.aiPayments, "Best left off. Your own taught jobs are not affected.") { p.aiPayments = it }, labelled("Most steps for one instruction", l.number("", p.aiSteps) { p.aiSteps = it.coerceIn(1, 500) }))
    }
    private fun safety(): View { val p = Store.prefs; return l.column(14, head("Safety", "More"), l.toggle("Ask me before sending messages, and before the AI presses buttons such as Submit, Delete or Pay", p.askBeforeSending) { p.askBeforeSending = it },
        labelled("Words on buttons that need a question first", l.field("", p.sensitiveWords, 2) { p.sensitiveWords = it }), l.toggle("Wait while I touch the screen", p.pauseOnTouch) { p.pauseOnTouch = it }, l.toggle("Volume keys stop a job", p.volumeStops) { p.volumeStops = it },
        l.note("Stop is always in the strip on the screen, too. Passwords are never saved: I stop and let you type them.")) }
    private fun speed(): View { val p = Store.prefs; return l.column(14, head("Speed and taps", "More"), labelled("Pause between steps, in thousandths of a second", l.number("", p.stepDelay) { p.stepDelay = it.coerceIn(0, 60_000) }), labelled("Look for a button for up to this many seconds", l.number("", p.findSeconds) { p.findSeconds = it.coerceIn(2, 600) }),
        if (Build.VERSION.SDK_INT >= 24) l.toggle("Tap like a finger", p.fingerTaps, "Try this when an app does not react to my taps.") { p.fingerTaps = it } else null, l.toggle("Show the strip at the top", p.barAtTop) { p.barAtTop = it },
        l.panel(l.text("Open websites in", 16f, bold = true), browsers().let { b -> choice(listOf("The phone's default browser") + b.map { it.name }, b.indexOfFirst { it.pkg == p.browser } + 1) { p.browser = if (it == 0) "" else b[it - 1].pkg } })) }
    private fun browsers(): List<Launcher.App> { val web = packageManager.queryIntentActivities(Intent(Intent.ACTION_VIEW, Uri.parse("https://example.com")).addCategory(Intent.CATEGORY_BROWSABLE), if (Build.VERSION.SDK_INT >= 23) PackageManager.MATCH_ALL else 0).map { it.activityInfo.packageName }.toSet(); return Launcher.apps(this).filter { it.pkg in web }.distinctBy { it.pkg } }
    private fun voice(): View { val p = Store.prefs; return l.column(14, head("Voice", "More"), l.toggle("Do what I say straight away, without pressing Do it", p.runSpoken) { p.runSpoken = it }, labelled("Language I speak, such as en-IN, hi-IN or te-IN. Empty means the phone's language", l.field("", p.speakLanguage, type = InputType.TYPE_CLASS_TEXT) { p.speakLanguage = it.trim() }),
        labelled("Reading speed, 100 is normal", l.number("", p.voiceSpeed) { p.voiceSpeed = it.coerceIn(30, 300) }), l.row(8, l.button("Try the voice") { Voice.say(this, "Hello, this is how I read your messages.") }, l.button("Be quiet") { Voice.quiet() }),
        labelled("Tell me about messages from these apps", l.field("", p.watchApps, 3) { p.watchApps = it }), l.row(8, l.button("Add an app") { open { pickApp { a -> p.watchApps = p.watchApps.trim().trimEnd(',') + ", " + a.pkg; back() } } })) }
    private fun history(): View = l.column(8, head("History", "More"), l.text(Hub.summary()), l.row(8, l.button("Clear") { sure("Clear the history?", "Your jobs stay.", "Clear") { Store.forget(); draw() } }), *Store.history().take(200).map { l.note(it.replace("|", "   ")) }.toTypedArray())
    private fun backup(): View = l.column(14, head("Backup", "More"), l.note("The file holds your jobs, lists, people and settings, not your AI key."), l.row(8, l.button("Save a backup", true) { ask(Intent(Intent.ACTION_CREATE_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("application/json").putExtra(Intent.EXTRA_TITLE, "phone-agent-backup.json")) { d -> d?.data?.let(::saveTo) } },
        l.button("Load a backup") { ask(Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*")) { d -> d?.data?.let(::loadFrom) } }))
    private fun saveTo(u: Uri) = try { contentResolver.openOutputStream(u, "wt")?.use { it.write(Store.backup().toString(1).toByteArray()) }; toast("Saved.") } catch (e: IOException) { toast("I could not save it: ${e.message}") }
    private fun loadFrom(u: Uri) { val t = text(u); sure("Load this backup?", "It replaces your jobs, people and settings.", "Load") { try { Store.restore(JSONObject(t)); Store.save(); App.plan(this); toast("Loaded."); draw() } catch (e: JSONException) { toast("This is not a Phone Agent backup.") } catch (e: IllegalArgumentException) { toast(e.message.orEmpty()) } } }
}
