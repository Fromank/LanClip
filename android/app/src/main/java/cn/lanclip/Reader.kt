package cn.lanclip

import android.content.ClipData
import android.content.ClipDescription
import android.os.IBinder
import kotlin.system.exitProcess

// Only used as a Shizuku UserService, never published as an Android component.
class Reader : IReader.Stub() {
    private val backend by lazy {
        val service = Class.forName("android.os.ServiceManager")
            .getMethod("getService", String::class.java).invoke(null, "clipboard")
        Class.forName("android.content.IClipboard\$Stub")
            .getMethod("asInterface", IBinder::class.java).invoke(null, service)
    }
    private val methods by lazy { Class.forName("android.content.IClipboard").methods }
    private fun read(name: String): Any? {
        val method = methods.first { it.name == name }
        // OriginOS on Android 16 adds two strings and a trailing flag.
        // Keep other vendor signatures on the original, strict path.
        val types = method.parameterTypes
        if (name == "getPrimaryClip" && types.size == 7 &&
            (0..3).all { types[it] == String::class.java } &&
            types[4] == Integer.TYPE && types[5] == Integer.TYPE && types[6] == java.lang.Boolean.TYPE) {
            return method.invoke(backend, "com.android.shell", null, null, null, 0, 0, false)
        }
        val args:List<Any?> = method.parameterTypes.mapIndexed { index, type ->
            when (type) {
                String::class.java -> if (index == 0) "com.android.shell" else null
                Int::class.javaPrimitiveType -> 0
                else -> error("Unsupported clipboard API")
            }
        }
        return method.invoke(backend, *args.toTypedArray())
    }
    private var seen = -1L
    private var failed = false
    override fun readText(): String = try {
        val desc = read("getPrimaryClipDescription") as? ClipDescription
        if (desc == null) ""
        else if (desc.timestamp == seen) {
            // Preserve failures across polls without repeatedly reading the same data.
            if (failed) "\u0000ERROR" else ""
        } else {
            seen = desc.timestamp
            failed = true
            val data = if (desc.hasMimeType("text/*") && !desc.sensitive()) {
                read("getPrimaryClip") as? ClipData ?: error("No clipboard access")
            } else null
            val text = data?.takeIf { it.itemCount > 0 && !it.description.sensitive() }
                ?.getItemAt(0)?.text?.toString().orEmpty()
            failed = false
            if (text.length in 1..120000) text else ""
        }
    } catch (_: Exception) { "\u0000ERROR" }
    override fun destroy() { exitProcess(0) }
}
fun ClipDescription.sensitive() = extras?.getBoolean(ClipDescription.EXTRA_IS_SENSITIVE, false) == true
