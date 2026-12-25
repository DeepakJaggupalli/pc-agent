package app.phoneagent

import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.net.Uri

/** Opens apps by the name shown under their icon, and websites. */
object Launcher {
    class App(val name: String, val pkg: String)
    private var known: List<App> = emptyList(); private var at = 0L

    @Synchronized fun apps(c: Context): List<App> {
        if (known.isNotEmpty() && System.currentTimeMillis() - at < 60_000) return known
        val pm = c.packageManager
        known = pm.queryIntentActivities(Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER), 0).map { App(it.loadLabel(pm).toString(), it.activityInfo.packageName) }.distinctBy { it.name + it.pkg }.sortedBy { it.name.lowercase() }
        at = System.currentTimeMillis()
        return known
    }

    private val short = mapOf("chrome" to "com.android.chrome", "teams" to "com.microsoft.teams", "whatsapp" to "com.whatsapp", "gmail" to "com.google.android.gm", "maps" to "com.google.android.apps.maps", "youtube" to "com.google.android.youtube", "play store" to "com.android.vending")

    fun find(c: Context, name: String): App? {
        val n = name.trim().trim('"', '.', ' ').removePrefix("the ").removeSuffix(" app")
        if (n.length < 2) return null
        val all = apps(c)
        short[n.lowercase()]?.let { p -> all.firstOrNull { it.pkg == p }?.let { return it } }
        return all.firstOrNull { it.name.equals(n, true) || it.pkg == n } ?: all.filter { it.name.startsWith(n, true) }.minByOrNull { it.name.length }
            ?: all.filter { Regex("(?i)\\b" + Regex.escape(n) + "\\b").containsMatchIn(it.name) }.minByOrNull { it.name.length }
    }

    fun home(c: Context): String = c.packageManager.resolveActivity(Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_HOME), 0)?.activityInfo?.packageName.orEmpty()

    /** False when there is no such app. Now and then Android does not list an app that is there, but it still opens it. */
    fun start(c: Context, pkg: String): Boolean {
        val i = c.packageManager.getLaunchIntentForPackage(pkg) ?: Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER).setPackage(pkg)
        return try { c.startActivity(i.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)); true } catch (e: ActivityNotFoundException) { false }
    }

    /** Back to the app a job was shown in. In this app itself, that is always the practice page. */
    fun back(c: Context, pkg: String) {
        if (pkg == c.packageName) c.startActivity(Intent(c, PracticeActivity::class.java).putExtra("back", true).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) else start(c, pkg)
    }

    /** For a message, such as "Chrome". */
    fun name(c: Context, pkg: String): String = apps(c).firstOrNull { it.pkg == pkg }?.name ?: "the app it was shown in"

    fun open(c: Context, what: String) {
        val w = what.trim().trim('"')
        if (w == "") throw Stuck("There is nothing to open.")
        if (Commands.isSite(w)) { site(c, w); return }
        val app = find(c, w) ?: throw Missing("an app or website called \"$w\"")
        if (!start(c, app.pkg)) throw Missing("a way to open ${app.name}")
    }

    fun site(c: Context, address: String) {
        val u = Uri.parse(if ("://" in address) address else "https://$address")
        if (u.scheme != "http" && u.scheme != "https") throw Stuck("\"$address\" is not a website address.")
        val i = Intent(Intent.ACTION_VIEW, u).addCategory(Intent.CATEGORY_BROWSABLE).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        val own = Store.prefs.browser
        try { c.startActivity(if (own != "") Intent(i).setPackage(own) else i) }
        catch (e: ActivityNotFoundException) { if (own == "") throw Missing("a browser"); try { c.startActivity(i) } catch (e: ActivityNotFoundException) { throw Missing("a browser") } }
    }
}
