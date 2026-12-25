package app.phoneagent

import android.annotation.SuppressLint
import android.content.Context
import android.os.Build
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.AtomicFile
import android.util.Base64
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.security.GeneralSecurityException
import java.security.KeyStore
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/** Everything the app remembers. It stays in the app's private folder on the phone. */
@SuppressLint("StaticFieldLeak") // the application itself, which lives as long as the app
object Store {
    lateinit var app: Context
        private set
    val jobs = ArrayList<Job>()
    val people = ArrayList<Person>()
    val things = ArrayList<Thing>()
    val timed = ArrayList<Timed>()
    val prefs = Prefs()
    private val history = ArrayDeque<String>()
    private var ready = false
    private val file get() = AtomicFile(File(app.filesDir, "data.json"))

    @Synchronized fun load(c: Context) {
        if (ready) return
        app = c.applicationContext; ready = true
        if (!File(app.filesDir, "data.json").exists()) return
        try { restore(JSONObject(String(file.readFully()))) }
        catch (e: Exception) { File(app.filesDir, "data.json").copyTo(File(app.filesDir, "data-broken.json"), true); log("The saved data could not be read, so I started fresh: ${e.message}") }
    }

    @Synchronized fun backup(): JSONObject = JSONObject().put("app", "Phone Agent").put("prefs", prefs.json()).put("jobs", jobs.array()).put("people", people.array())
        .put("things", things.array()).put("timed", timed.array()).put("history", JSONArray(history.toList()))

    @Synchronized fun restore(o: JSONObject) {
        require(o.has("jobs") && o.has("prefs")) { "This is not a Phone Agent backup." }
        prefs.from(o.optJSONObject("prefs"))
        jobs.clear(); jobs.addAll(o.list("jobs") { Job() })
        people.clear(); people.addAll(o.list("people") { Person() })
        things.clear(); things.addAll(o.list("things") { Thing() })
        timed.clear(); timed.addAll(o.list("timed") { Timed() })
        synchronized(history) { history.clear(); history.addAll(o.optJSONArray("history")?.strings().orEmpty()) }
    }

    @Synchronized fun save() {
        val f = file; val out = f.startWrite()
        try { out.write(backup().toString().toByteArray()); f.finishWrite(out) } catch (e: java.io.IOException) { f.failWrite(out) }
    }

    fun log(text: String) {
        synchronized(history) { history.addLast(SimpleDateFormat("yyyy-MM-dd HH:mm", Locale.US).format(Date()) + "|" + text); while (history.size > 800) history.removeFirst() }
        if (ready) Engine.changed()
    }
    fun history(): List<String> = synchronized(history) { history.toList().asReversed() }
    fun forget() { synchronized(history) { history.clear() }; save() }

    // ---- the AI key, locked with a key that never leaves the phone's own key store (Android 6 and newer) ----

    private val vault get() = app.getSharedPreferences("key", Context.MODE_PRIVATE)
    var aiKey: String?
        get() {
            val v = vault.getString("ai", null) ?: return null
            if (Build.VERSION.SDK_INT < 23 || !v.startsWith("1:")) return v
            return try {
                val b = Base64.decode(v.drop(2), Base64.NO_WRAP)
                val c = Cipher.getInstance("AES/GCM/NoPadding"); c.init(Cipher.DECRYPT_MODE, lock(), GCMParameterSpec(128, b, 0, 12))
                String(c.doFinal(b, 12, b.size - 12))
            } catch (e: GeneralSecurityException) { null }
        }
        set(v) {
            val s = v?.trim().orEmpty()
            if (s == "") { vault.edit().remove("ai").apply(); return }
            vault.edit().putString("ai", if (Build.VERSION.SDK_INT < 23) s else {
                val c = Cipher.getInstance("AES/GCM/NoPadding"); c.init(Cipher.ENCRYPT_MODE, lock())
                "1:" + Base64.encodeToString(c.iv + c.doFinal(s.toByteArray()), Base64.NO_WRAP)
            }).apply()
        }

    @androidx.annotation.RequiresApi(23)
    private fun lock(): SecretKey {
        val ks = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (ks.getKey("ai", null) as? SecretKey)?.let { return it }
        return KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore").run {
            init(KeyGenParameterSpec.Builder("ai", KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT).setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).build())
            generateKey()
        }
    }
}
