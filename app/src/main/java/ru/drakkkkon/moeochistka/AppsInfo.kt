package ru.drakkkkon.moeochistka

import android.app.AppOpsManager
import android.app.usage.StorageStatsManager
import android.app.usage.UsageStatsManager
import android.content.Context
import android.content.Intent
import android.content.pm.ApplicationInfo
import android.os.Build
import android.os.Process
import android.os.storage.StorageManager
import java.io.File

/** Установленные пользователем приложения: реальный размер и давность последнего запуска. Системные приложения не показываются. */
object AppsInfo {
    /** size — программа + данные (с кэшем), если система отдала точные цифры (exact), иначе только файлы программы. */
    class App(
        val pkg: String, val label: String, val size: Long, val lastUsed: Long,
        val appBytes: Long, val dataBytes: Long, val cacheBytes: Long, val exact: Boolean,
    )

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
        val access = hasUsageAccess(ctx)
        val used = HashMap<String, Long>()
        if (access) {
            try {
                val usm = ctx.getSystemService(Context.USAGE_STATS_SERVICE) as UsageStatsManager
                val now = System.currentTimeMillis()
                for ((k, v) in usm.queryAndAggregateUsageStats(now - 365L * 86_400_000L, now)) used[k] = v.lastTimeUsed
            } catch (e: Exception) {
            }
        }
        val stats = if (access) ctx.getSystemService(Context.STORAGE_STATS_SERVICE) as? StorageStatsManager else null
        val out = ArrayList<App>()
        val seen = HashSet<String>()
        for (ri in pm.queryIntentActivities(main, 0)) {
            val ai = ri.activityInfo?.applicationInfo ?: continue
            if (ai.packageName == ctx.packageName || !seen.add(ai.packageName)) continue
            if (ai.flags and ApplicationInfo.FLAG_SYSTEM != 0) continue
            var apk = File(ai.sourceDir).length()
            ai.splitSourceDirs?.forEach { apk += File(it).length() }
            var app = apk
            var data = 0L
            var cache = 0L
            var exact = false
            if (stats != null) {
                try {
                    val s = stats.queryStatsForPackage(StorageManager.UUID_DEFAULT, ai.packageName, Process.myUserHandle())
                    app = s.appBytes
                    data = s.dataBytes
                    cache = s.cacheBytes
                    exact = true
                } catch (e: Exception) {
                }
            }
            out.add(App(ai.packageName, ai.loadLabel(pm).toString(), app + data, used[ai.packageName] ?: 0L, app, data, cache, exact))
        }
        return out
    }
}
