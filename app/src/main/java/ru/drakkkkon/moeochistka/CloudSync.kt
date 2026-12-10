package ru.drakkkkon.moeochistka

import android.app.job.JobInfo
import android.app.job.JobParameters
import android.app.job.JobScheduler
import android.app.job.JobService
import android.content.ComponentName
import android.content.Context
import android.os.Environment
import android.provider.MediaStore
import java.util.concurrent.atomic.AtomicBoolean

class ScanReport(val result: CompareResult, val skipped: Int, val folders: MutableMap<String, String>) {
    val missingBytes: Long get() = result.missing.sumOf { it.size }
}

class UploadReport {
    var uploaded = 0
    var bytes = 0L
    val failed = ArrayList<String>()
    var stopped: String? = null
}

/** Сверка и догрузка. Файлы на Диске не удаляются и не заменяются. */
class SyncEngine(private val drive: DriveClient) {
    fun scan(pair: SyncPair, storageRoot: String, progress: (String) -> Unit = {}, isCancelled: () -> Boolean = { false }): ScanReport {
        CloudRules.localFolderProblem(pair.localPath, storageRoot)?.let { throw CloudException(it) }
        if (!CloudHost.hasStorageAccess()) throw CloudException("Нужен доступ ко всем файлам: разрешите его на вкладке «Обзор» (как для очистки).")
        val dir = java.io.File(pair.localPath)
        if (!dir.isDirectory) throw CloudException("Папки нет на устройстве: ${pair.localPath}")
        progress("Читаю папку на устройстве…")
        val local = CloudRules.enumerateLocal(dir, isCancelled)
        progress("Читаю папку на Диске…")
        val (remote, folders) = drive.listTree(pair.remoteId, { progress("Диск: $it") }, isCancelled)
        progress("Сравниваю…")
        val res = CloudRules.compare(local.files, remote, { CloudRules.md5(it.file) }, isCancelled)
        return ScanReport(res, local.skipped, folders)
    }

    fun upload(pair: SyncPair, files: List<LocalFile>, folders: MutableMap<String, String>, progress: (String) -> Unit = {}, isCancelled: () -> Boolean = { false }): UploadReport {
        val rep = UploadReport()
        for (f in files) {
            if (isCancelled()) break
            try {
                if (!f.file.exists()) continue
                val rel = CloudRules.relKey(f.rel)
                val slash = rel.lastIndexOf('/')
                val dir = if (slash < 0) "" else rel.substring(0, slash)
                val name = if (slash < 0) rel else rel.substring(slash + 1)
                val parent = ensureFolder(pair.remoteId, dir, folders)
                progress("Загружаю: $rel")
                drive.uploadNew(f.file, name, parent, isCancelled)
                rep.uploaded++
                rep.bytes += f.size
            } catch (e: CloudException) {
                if (e.kind in setOf("quota", "invalid_grant", "not_connected", "forbidden", "notfound", "net")) {
                    rep.stopped = e.message
                    break
                }
                rep.failed.add(f.rel + ": " + e.message)
            } catch (e: java.io.IOException) {
                rep.failed.add(f.rel + ": " + e.message)
            }
        }
        return rep
    }

    private fun ensureFolder(rootId: String, rel: String, folders: MutableMap<String, String>): String {
        if (rel.isEmpty()) return rootId
        var cur = ""
        var parent = rootId
        for (part in rel.split('/').filter { it.isNotEmpty() }) {
            cur = if (cur.isEmpty()) part else "$cur/$part"
            val id = folders[cur] ?: drive.createFolder(part, parent).also { folders[cur] = it }
            parent = id
        }
        return parent
    }
}

/** Общие объекты облака на время работы процесса. */
object CloudHost {
    @Volatile private var session: CloudSession? = null
    val running = AtomicBoolean(false)
    @Volatile var lastLog: String = ""
    @Volatile private var lastRun = 0L

    fun session(ctx: Context): CloudSession = session ?: synchronized(this) {
        session ?: CloudSession(ctx.applicationContext).also { session = it }
    }

    fun drive(ctx: Context): DriveClient {
        val s = session(ctx)
        return DriveClient(s.http, { force -> s.token(force) })
    }

    fun engine(ctx: Context) = SyncEngine(drive(ctx))

    fun storageRoot(): String = Environment.getExternalStorageDirectory().absolutePath

    /** Без доступа ко всем файлам список папки на устройстве выглядел бы пустым, а сверка давала бы неверный результат. */
    fun hasStorageAccess(): Boolean = if (android.os.Build.VERSION.SDK_INT >= 30) Environment.isExternalStorageManager() else true

    fun log(s: String) {
        lastLog = java.text.SimpleDateFormat("HH:mm", java.util.Locale.getDefault()).format(java.util.Date()) + "  " + s
    }

    /** Догружает недостающие файлы во всех папках с автозагрузкой. Только добавляет, ничего не заменяет. */
    fun autoRun(ctx: Context, isCancelled: () -> Boolean): Boolean {
        if (!running.compareAndSet(false, true)) return true
        try {
            if (System.currentTimeMillis() - lastRun < 60_000L) return true
            lastRun = System.currentTimeMillis()
            val s = session(ctx)
            if (!s.connected || !hasStorageAccess()) return true
            val cfg = CloudConfig.load(ctx)
            val engine = engine(ctx)
            for (p in cfg.pairs.filter { it.auto }) {
                if (isCancelled()) return false
                try {
                    val rep = engine.scan(p, storageRoot(), {}, isCancelled)
                    if (rep.result.missing.isNotEmpty()) {
                        val up = engine.upload(p, rep.result.missing, rep.folders, {}, isCancelled)
                        log(up.stopped?.let { "Автозагрузка остановлена: $it" } ?: "Автозагрузка: загружено ${up.uploaded}" + (if (up.failed.isNotEmpty()) ", ошибок ${up.failed.size}" else ""))
                    }
                } catch (e: InterruptedException) {
                    return false
                } catch (e: Exception) {
                    log("Автозагрузка: " + (e.message ?: "ошибка"))
                }
            }
            return true
        } finally {
            running.set(false)
        }
    }
}

/** Периодическая и срабатывающая на новые фото и видео автозагрузка. Работает без запущенного приложения. */
class CloudJob : JobService() {
    @Volatile private var stopped = false

    override fun onStartJob(params: JobParameters): Boolean {
        stopped = false
        Thread {
            var done = true
            try {
                done = CloudHost.autoRun(this) { stopped }
            } catch (e: Throwable) {
            }
            if (params.jobId == CloudAuto.TRIGGER_ID) CloudAuto.rearmTrigger(this)
            jobFinished(params, !done && !stopped)
        }.start()
        return true
    }

    override fun onStopJob(params: JobParameters): Boolean {
        stopped = true
        return true
    }
}

object CloudAuto {
    const val PERIODIC_ID = 4102
    const val TRIGGER_ID = 4103

    fun anyAuto(ctx: Context): Boolean = CloudConfig.load(ctx).pairs.any { it.auto } && CloudHost.session(ctx).connected

    /** Включает или выключает фоновую автозагрузку по текущему списку папок. */
    fun schedule(ctx: Context) {
        val js = ctx.getSystemService(Context.JOB_SCHEDULER_SERVICE) as JobScheduler
        if (!anyAuto(ctx)) {
            js.cancel(PERIODIC_ID)
            js.cancel(TRIGGER_ID)
            return
        }
        val net = if (CloudConfig.load(ctx).wifiOnly) JobInfo.NETWORK_TYPE_UNMETERED else JobInfo.NETWORK_TYPE_ANY
        val comp = ComponentName(ctx, CloudJob::class.java)
        js.schedule(
            JobInfo.Builder(PERIODIC_ID, comp).setPeriodic(15L * 60 * 1000).setRequiredNetworkType(net).setRequiresBatteryNotLow(true).setPersisted(true).build(),
        )
        rearmTrigger(ctx)
    }

    /** Задание по новым фото и видео срабатывает один раз, поэтому после каждого запуска его ставят заново. */
    fun rearmTrigger(ctx: Context) {
        if (!anyAuto(ctx)) return
        val js = ctx.getSystemService(Context.JOB_SCHEDULER_SERVICE) as JobScheduler
        val net = if (CloudConfig.load(ctx).wifiOnly) JobInfo.NETWORK_TYPE_UNMETERED else JobInfo.NETWORK_TYPE_ANY
        val comp = ComponentName(ctx, CloudJob::class.java)
        val tr = JobInfo.Builder(TRIGGER_ID, comp).setRequiredNetworkType(net).setRequiresBatteryNotLow(true)
        for (uri in listOf(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, MediaStore.Video.Media.EXTERNAL_CONTENT_URI))
            tr.addTriggerContentUri(JobInfo.TriggerContentUri(uri, JobInfo.TriggerContentUri.FLAG_NOTIFY_FOR_DESCENDANTS))
        tr.setTriggerContentUpdateDelay(15_000L)
        tr.setTriggerContentMaxDelay(120_000L)
        js.schedule(tr.build())
    }
}
