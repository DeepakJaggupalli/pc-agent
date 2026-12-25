package app.phoneagent

import android.content.Context
import android.media.AudioDeviceInfo
import android.media.AudioManager
import android.os.Build
import android.speech.tts.TextToSpeech
import java.util.Locale

/** Speaks with the phone's own voice, in the language of the text. */
object Voice {
    private var tts: TextToSpeech? = null
    private var ready = false
    private val waiting = ArrayList<String>()
    private val scripts = listOf('\u0900'..'\u097F' to "hi", '\u0C00'..'\u0C7F' to "te", '\u0B80'..'\u0BFF' to "ta", '\u0C80'..'\u0CFF' to "kn", '\u0D00'..'\u0D7F' to "ml", '\u0980'..'\u09FF' to "bn", '\u0A80'..'\u0AFF' to "gu", '\u0A00'..'\u0A7F' to "pa", '\u0B00'..'\u0B7F' to "or", '\u0600'..'\u06FF' to "ur")

    fun language(text: String): Locale? {
        val letters = text.count { it.isLetter() }
        return scripts.firstOrNull { (r, _) -> text.count { it in r } * 3 > letters && letters > 0 }?.let { Locale(it.second, "IN") }
    }

    fun say(c: Context, text: String, before: String = "") {
        if (text.isBlank()) return
        val whole = before + text
        Overlay.ui.post {
            val t = tts
            if (t != null && ready) { speak(t, whole); return@post }
            waiting.add(whole)
            if (t == null) tts = TextToSpeech(c.applicationContext) { ok -> Overlay.ui.post { ready = ok == TextToSpeech.SUCCESS; if (ready) waiting.forEach { speak(tts!!, it) } else { Store.log("This phone has no voice. Install \"Speech Services by Google\"."); tts = null }; waiting.clear() } }
        }
    }

    private fun speak(t: TextToSpeech, text: String) {
        val l = language(text) ?: Locale.getDefault()
        t.language = if (t.isLanguageAvailable(l) >= TextToSpeech.LANG_AVAILABLE) l else Locale.ENGLISH
        t.setSpeechRate(Store.prefs.voiceSpeed / 100f)
        for (part in text.chunked(3500)) t.speak(part, TextToSpeech.QUEUE_ADD, null, "say")
    }

    fun quiet() { tts?.stop() }

    /** Whether to read a new message out now. */
    @Suppress("DEPRECATION")
    fun mayRead(c: Context): Boolean {
        val a = c.getSystemService(Context.AUDIO_SERVICE) as AudioManager
        if (Store.prefs.readAloud == 0 || a.mode != AudioManager.MODE_NORMAL) return false // never during a call
        if (Store.prefs.readAloud == 2) return a.ringerMode == AudioManager.RINGER_MODE_NORMAL || phones(a)
        return phones(a)
    }

    @Suppress("DEPRECATION")
    private fun phones(a: AudioManager): Boolean {
        if (Build.VERSION.SDK_INT < 23) return a.isWiredHeadsetOn || a.isBluetoothA2dpOn
        val near = setOf(AudioDeviceInfo.TYPE_WIRED_HEADSET, AudioDeviceInfo.TYPE_WIRED_HEADPHONES, AudioDeviceInfo.TYPE_BLUETOOTH_A2DP, AudioDeviceInfo.TYPE_BLUETOOTH_SCO, 22 /* USB headset */, 23 /* hearing aid */, 26 /* Bluetooth LE headset */)
        return a.getDevices(AudioManager.GET_DEVICES_OUTPUTS).any { it.type in near }
    }
}
