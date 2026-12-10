package ru.drakkkkon.moeochistka

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.job.JobInfo
import android.app.job.JobParameters
import android.app.job.JobScheduler
import android.app.job.JobService
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.os.Environment
import android.os.Build

/** Раз в неделю проверяет память и присылает уведомление. Ничего не удаляет сам. */
class ScheduleJob : JobService() {
    @Volatile private var stopped = false

    override fun onStartJob(params: JobParameters): Boolean {
        Thread {
            try {
                val hasAccess = if (Build.VERSION.SDK_INT >= 30) Environment.isExternalStorageManager() else true
                if (hasAccess && !stopped) {
                    Trash.purgeExpired(this)
                    val gs = Scanner.scan(this, false) { }
                    val safe = gs.filter { it.safe }.sumOf { it.total }
                    try {
                        Growth.save(this, Growth.measure())
                    } catch (e: Exception) {
                    }
                    if (safe >= 50_000_000L) Schedule.notify(this, safe)
                }
            } catch (e: Throwable) {
            }
            jobFinished(params, false)
        }.start()
        return true
    }

    override fun onStopJob(params: JobParameters): Boolean {
        stopped = true
        return true
    }
}

object Schedule {
    private const val JOB_ID = 4101
    private const val CHANNEL = "weekly"
    private const val PREFS = "schedule"

    fun enabled(ctx: Context): Boolean = ctx.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getBoolean("on", false)

    fun set(ctx: Context, on: Boolean) {
        val js = ctx.getSystemService(Context.JOB_SCHEDULER_SERVICE) as JobScheduler
        if (on) {
            val info = JobInfo.Builder(JOB_ID, ComponentName(ctx, ScheduleJob::class.java))
                .setPeriodic(7L * 24 * 3600 * 1000)
                .setRequiresBatteryNotLow(true)
                .setRequiresDeviceIdle(false)
                .setPersisted(true)
                .build()
            js.schedule(info)
        } else {
            js.cancel(JOB_ID)
        }
        ctx.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().putBoolean("on", on).apply()
    }

    fun notify(ctx: Context, bytes: Long) {
        try {
            val nm = ctx.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
            nm.createNotificationChannel(NotificationChannel(CHANNEL, "Проверка памяти", NotificationManager.IMPORTANCE_LOW))
            val pi = PendingIntent.getActivity(
                ctx, 0, Intent(ctx, MainActivity::class.java),
                PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
            )
            val n = Notification.Builder(ctx, CHANNEL)
                .setSmallIcon(R.drawable.ic_trash)
                .setContentTitle("Можно освободить ${fmt(bytes)}")
                .setContentText("Кэш и временные файлы. Ничего не удалено: решаете вы.")
                .setContentIntent(pi)
                .setAutoCancel(true)
                .build()
            nm.notify(1, n)
        } catch (e: Exception) {
            // нет разрешения на уведомления — тихо пропускаем
        }
    }
}
