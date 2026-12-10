package ru.drakkkkon.moeochistka

import android.app.AppOpsManager
import android.app.usage.UsageStatsManager
import android.content.Context
import android.content.Intent
import android.content.pm.ApplicationInfo
import android.os.Build
import android.os.Process
import java.io.File

/** Установленные пользователем приложения: размер и давность последнего запуска. Системные приложения не показываются. */
object AppsInfo {
    class App(val pkg: String, val label: String, val size: Long, val lastUsed: Long)

    fun hasUsageAccess(ctx: Context): Boolean =
        try {
            val ops = ctx.getSystemService(Context.APP_OPS_SERVICE) as AppOpsManager
            val mode = if (Build.VERSION.SDK_INT >= 29)
                ops.unsafeCheckOpNoThrow(AppOpsManager.OPSTR_GET_USAGE_STATS, Process.myUid(), ctx.packageName)
            else
                @Suppress("DEPRECATION") ops.checkOpNoThrow(AppOpsManager.OPSTR_GET_USAGE_STATS, Process.myUid(), ctx.packageName)
            mode == AppOpsManager.MODE_ALLOWED
        } catch (e: Exception) {
            false
        }

    fun load(ctx: Context): List<App> {
        val pm = ctx.packageManager
        val main = Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER)
        val used = HashMap<String, Long>()
        if (hasUsageAccess(ctx)) {
            try {
                val usm = ctx.getSystemService(Context.USAGE_STATS_SERVICE) as UsageStatsManager
                val now = System.currentTimeMillis()
                for ((k, v) in usm.queryAndAggregateUsageStats(now - 365L * 86_400_000L, now)) used[k] = v.lastTimeUsed
            } catch (e: Exception) {
            }
        }
        val out = ArrayList<App>()
        val seen = HashSet<String>()
        for (ri in pm.queryIntentActivities(main, 0)) {
            val ai = ri.activityInfo?.applicationInfo ?: continue
            if (ai.packageName == ctx.packageName || !seen.add(ai.packageName)) continue
            if (ai.flags and ApplicationInfo.FLAG_SYSTEM != 0) continue
            var size = File(ai.sourceDir).length()
            ai.splitSourceDirs?.forEach { size += File(it).length() }
            out.add(App(ai.packageName, ai.loadLabel(pm).toString(), size, used[ai.packageName] ?: 0L))
        }
        return out.sortedWith(compareBy<App> { if (it.lastUsed == 0L) 0L else it.lastUsed }.thenByDescending { it.size })
    }
}
