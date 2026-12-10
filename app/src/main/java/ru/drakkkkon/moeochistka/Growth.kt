package ru.drakkkkon.moeochistka

import android.content.Context
import android.os.Environment
import org.json.JSONArray
import org.json.JSONObject
import java.io.File

/** Снимки размеров папок: по ним видно, что выросло с прошлой проверки. Хранятся только на устройстве. */
object Growth {
    private const val PREFS = "growth"
    private const val KEY = "snaps"
    private const val MIN_GAP_MS = 12L * 3600 * 1000

    class Row(val name: String, val size: Long, val delta: Long)
    class Report(val rows: List<Row>, val baselineTime: Long?)

    fun measure(): Map<String, Long> {
        val out = LinkedHashMap<String, Long>()
        val root = Environment.getExternalStorageDirectory()
        val top = root.listFiles() ?: return out
        for (d in top) {
            if (!d.isDirectory || d.name == "Android") continue
            out[d.name] = Scanner.dirSize(d, 0)
        }
        for (sub in listOf("data", "media")) {
            File(root, "Android/$sub").listFiles()?.forEach { app ->
                if (app.isDirectory) out["Android/$sub/${app.name}"] = Scanner.dirSize(app, 0)
            }
        }
        return out
    }

    private fun load(ctx: Context): JSONArray =
        try {
            JSONArray(ctx.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getString(KEY, "[]"))
        } catch (e: Exception) {
            JSONArray()
        }

    fun save(ctx: Context, m: Map<String, Long>) {
        val arr = load(ctx)
        val now = System.currentTimeMillis()
        if (arr.length() > 0 && now - arr.getJSONObject(arr.length() - 1).optLong("t") < MIN_GAP_MS) return
        val o = JSONObject()
        o.put("t", now)
        val mm = JSONObject()
        for ((k, v) in m) mm.put(k, v)
        o.put("m", mm)
        arr.put(o)
        val keep = JSONArray()
        for (i in maxOf(0, arr.length() - 8) until arr.length()) keep.put(arr.get(i))
        ctx.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().putString(KEY, keep.toString()).apply()
    }

    /** Сравнивает текущие размеры с самым свежим снимком, которому не меньше 12 часов. */
    fun report(ctx: Context, now: Map<String, Long>): Report {
        val arr = load(ctx)
        var base: JSONObject? = null
        val t = System.currentTimeMillis()
        for (i in arr.length() - 1 downTo 0) {
            val o = arr.getJSONObject(i)
            if (t - o.optLong("t") >= MIN_GAP_MS) {
                base = o
                break
            }
        }
        val bm = base?.optJSONObject("m")
        val rows = now.map { (k, v) ->
            Row(k, v, if (bm != null) v - bm.optLong(k, 0L) else 0L)
        }
        val sorted = if (bm != null) rows.sortedByDescending { it.delta } else rows.sortedByDescending { it.size }
        return Report(sorted.take(40), base?.optLong("t"))
    }
}
