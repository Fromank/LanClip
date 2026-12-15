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
    private fun read(name: String): Any? {
        val method = Class.forName("android.content.IClipboard").methods.first { it.name == name }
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
    override fun readText(): String = try {
        val desc = read("getPrimaryClipDescription") as? ClipDescription
        if (desc == null || desc.timestamp == seen) "" else {
            seen = desc.timestamp
            val data = if (desc.hasMimeType("text/*") && !desc.sensitive()) read("getPrimaryClip") as? ClipData else null
            val text = data?.takeIf { it.itemCount > 0 && !it.description.sensitive() }
                ?.getItemAt(0)?.text?.toString().orEmpty()
            if (text.length in 1..120000) text else ""
        }
    } catch (_: Exception) { "\u0000ERROR" }
    override fun destroy() { exitProcess(0) }
}
fun ClipDescription.sensitive() = extras?.getBoolean(ClipDescription.EXTRA_IS_SENSITIVE, false) == true
