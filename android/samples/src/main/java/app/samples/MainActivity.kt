package app.samples

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.util.Log
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.LinearLayout
import android.widget.TextView
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.recyclerview.widget.LinearLayoutManager
import androidx.recyclerview.widget.RecyclerView
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

class Order(val no: Int) { val text = "${listOf("Ravi", "Asha", "Kiran", "Meena")[no % 4]}, ${no % 3 + 1} lamps" }

/** A message that pops up over everything for some seconds, like those of chat apps. */
class Pop : BroadcastReceiver() {
    @Suppress("DEPRECATION")
    override fun onReceive(c: Context, i: Intent) {
        val m = c.getSystemService(NotificationManager::class.java); if (i.hasExtra("off")) { m.cancelAll(); return }
        if (Build.VERSION.SDK_INT >= 26) m.createNotificationChannel(NotificationChannel("chat", "Messages", NotificationManager.IMPORTANCE_HIGH))
        val open = PendingIntent.getActivity(c, 0, Intent(c, MainActivity::class.java).putExtra("page", "message"), PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        val n = if (Build.VERSION.SDK_INT >= 26) Notification.Builder(c, "chat") else Notification.Builder(c).setPriority(Notification.PRIORITY_HIGH).setDefaults(Notification.DEFAULT_ALL)
        m.cancelAll(); m.notify(SystemClock.uptimeMillis().toInt(), n.setSmallIcon(android.R.drawable.sym_action_chat).setContentTitle("Meena Iyer").setContentText("Are you coming?").setContentIntent(open).setAutoCancel(true).build())
    }
}

/** Pages like those in everyday apps: a RecyclerView and Jetpack Compose. What was done is written to the log. */
class MainActivity : ComponentActivity() {
    private var round = 0
    override fun onCreate(b: Bundle?) { super.onCreate(b); show(intent) }
    override fun onNewIntent(intent: Intent) { super.onNewIntent(intent); show(intent) }
    private fun done(s: String) { Log.i("SAMPLE", s) }

    private fun show(i: Intent) {
        val p = i.getStringExtra("page") ?: "form"; round++; done("open $p")
        // Stops with a fault after a while, when another app is in front.
        if (p == "crash") Handler(Looper.getMainLooper()).postDelayed({ error("on purpose") }, 16_000)
        if (p.startsWith("recycler")) setContentView(recycler(p.endsWith("leave")))
        else setContent { MaterialTheme { Surface(Modifier.fillMaxSize()) { key(round) { if (p.startsWith("list")) Orders(p.endsWith("leave")) else Form() } } } }
    }

    private class Line(val box: LinearLayout, val name: TextView, val about: TextView, val act: TextView) : RecyclerView.ViewHolder(box)
    private fun recycler(leave: Boolean): View {
        val all = (301..330).map(::Order).toMutableList(); val ok = HashSet<Int>(); val px = resources.displayMetrics.density
        return RecyclerView(this).apply {
            layoutManager = LinearLayoutManager(context); fitsSystemWindows = true
            adapter = object : RecyclerView.Adapter<Line>() {
                override fun getItemCount() = all.size
                override fun onCreateViewHolder(up: ViewGroup, type: Int): Line {
                    val c = up.context; val name = TextView(c).apply { textSize = 17f }; val about = TextView(c)
                    val act = TextView(c).apply { textSize = 16f; gravity = Gravity.CENTER; minHeight = (48 * px).toInt(); setTextColor(0xFF1C5BB8.toInt()) }
                    val box = LinearLayout(c).apply { setPadding((16 * px).toInt(), (10 * px).toInt(), (16 * px).toInt(), (10 * px).toInt()); addView(LinearLayout(c).apply { orientation = LinearLayout.VERTICAL; addView(name); addView(about) }, LinearLayout.LayoutParams(0, -2, 1f)); addView(act); layoutParams = ViewGroup.LayoutParams(-1, -2) }
                    return Line(box, name, about, act)
                }
                override fun onBindViewHolder(r: Line, at: Int) {
                    val o = all[at]; r.name.text = "Order ${o.no}"; r.about.text = o.text; r.act.text = if (o.no in ok) "Packed" else "Pack"
                    r.act.setOnClickListener(if (o.no in ok) null else View.OnClickListener {
                        done("pack ${o.no}")
                        postDelayed({ val i = all.indexOf(o); if (leave) { all.removeAt(i); notifyItemRemoved(i) } else { ok.add(o.no); notifyItemChanged(i) } }, 350)
                    })
                    r.act.isClickable = o.no !in ok
                }
            }
        }
    }

    @Composable
    private fun Orders(leave: Boolean) {
        val all = remember { mutableStateListOf<Order>().apply { addAll((401..430).map(::Order)) } }; val ok = remember { mutableStateListOf<Int>() }; val later = rememberCoroutineScope()
        LazyColumn(Modifier.fillMaxSize().safeDrawingPadding()) {
            items(all, key = { it.no }) { o ->
                Row(Modifier.fillMaxWidth().padding(16.dp), horizontalArrangement = Arrangement.SpaceBetween) {
                    Column { Text("Order ${o.no}"); Text(o.text) }
                    if (o.no in ok) Text("Sent") else Button(onClick = { done("send ${o.no}"); later.launch { delay(350); if (leave) all.remove(o) else ok.add(o.no) } }) { Text("Send out") }
                }
            }
        }
    }

    @Composable
    private fun Form() {
        var name by remember { mutableStateOf("") }; var city by remember { mutableStateOf("") }; val saved = remember { mutableStateListOf<String>() }; val later = rememberCoroutineScope()
        Column(Modifier.fillMaxSize().safeDrawingPadding().padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            OutlinedTextField(name, { name = it }, Modifier.fillMaxWidth(), label = { Text("Full name") }, singleLine = true)
            OutlinedTextField(city, { city = it }, Modifier.fillMaxWidth(), label = { Text("City") }, singleLine = true)
            Button(onClick = { val line = "$name, $city"; done("save $line"); saved.add(line); later.launch { delay(600); name = ""; city = "" } }) { Text("Save customer") }
            for (s in saved) Text("Saved: $s")
        }
    }
}
