package ru.drakkkkon.moeochistka

import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import android.content.pm.PackageManager
import android.content.pm.Signature
import android.os.Build
import org.json.JSONObject
import java.io.File
import java.net.HttpURLConnection
import java.net.URL
import java.security.MessageDigest

/** Обновление «по воздуху»: берёт последний релиз с GitHub, скачивает APK и отдаёт системному установщику. */
object Updater {
    const val REPO = "Drakkkkon/Ochischenie"
    const val ACTION = "ru.drakkkkon.moeochistka.INSTALL_RESULT"

    class Info(val version: String, val url: String, val size: Long, val sha256: String?)

    private fun hostOk(u: URL): Boolean =
        u.protocol == "https" && (u.host == "github.com" || u.host == "api.github.com" || u.host.endsWith(".githubusercontent.com"))

    private fun open(url: String): HttpURLConnection {
        val u = URL(url)
        if (!hostOk(u)) throw SecurityException("Недопустимый адрес обновления")
        return u.openConnection() as HttpURLConnection
    }

    fun check(current: String): Info? {
        val c = open("https://api.github.com/repos/$REPO/releases/latest")
        c.connectTimeout = 10000
        c.readTimeout = 10000
        c.setRequestProperty("Accept", "application/vnd.github+json")
        if (c.responseCode != 200) return null
        val j = JSONObject(c.inputStream.bufferedReader().readText())
        val tag = j.getString("tag_name").removePrefix("v")
        val assets = j.getJSONArray("assets")
        for (i in 0 until assets.length()) {
            val a = assets.getJSONObject(i)
            if (a.getString("name").endsWith(".apk")) {
                val digest = a.optString("digest", "")
                val sha = if (digest.startsWith("sha256:")) digest.removePrefix("sha256:") else null
                return if (newer(tag, current)) Info(tag, a.getString("browser_download_url"), a.getLong("size"), sha) else null
            }
        }
        return null
    }

    fun newer(a: String, b: String): Boolean {
        val x = a.split('.').map { it.toIntOrNull() ?: 0 }
        val y = b.split('.').map { it.toIntOrNull() ?: 0 }
        for (i in 0 until maxOf(x.size, y.size)) {
            val p = x.getOrElse(i) { 0 }
            val q = y.getOrElse(i) { 0 }
            if (p != q) return p > q
        }
        return false
    }

    fun download(ctx: Context, info: Info, onProgress: (Int) -> Unit): File {
        val out = File(ctx.cacheDir, "update.apk")
        val c = open(info.url)
        c.connectTimeout = 15000
        c.readTimeout = 30000
        val total = if (c.contentLengthLong > 0) c.contentLengthLong else info.size
        var done = 0L
        var last = -1
        val md = MessageDigest.getInstance("SHA-256")
        c.inputStream.use { ins ->
            if (!hostOk(c.url)) throw SecurityException("Перенаправление на недопустимый адрес")
            out.outputStream().use { os ->
                val buf = ByteArray(65536)
                while (true) {
                    val n = ins.read(buf)
                    if (n < 0) break
                    os.write(buf, 0, n)
                    md.update(buf, 0, n)
                    done += n
                    val p = if (total > 0) (done * 100 / total).toInt() else 0
                    if (p != last) {
                        last = p
                        onProgress(p)
                    }
                }
            }
        }
        val got = md.digest().joinToString("") { b -> "%02x".format(b) }
        if (info.sha256 != null && !got.equals(info.sha256, ignoreCase = true)) {
            out.delete()
            throw SecurityException("Контрольная сумма не совпала")
        }
        return out
    }

    @Suppress("DEPRECATION")
    private fun signers(p: android.content.pm.PackageInfo): Set<Signature> {
        val list: Array<Signature>? = if (Build.VERSION.SDK_INT >= 28) p.signingInfo?.apkContentsSigners else p.signatures
        return list?.toSet() ?: emptySet()
    }

    /** Возвращает текст ошибки или null, если файл можно ставить. */
    @Suppress("DEPRECATION")
    fun verify(ctx: Context, apk: File): String? {
        val pm = ctx.packageManager
        val flag = if (Build.VERSION.SDK_INT >= 28) PackageManager.GET_SIGNING_CERTIFICATES else PackageManager.GET_SIGNATURES
        val got = pm.getPackageArchiveInfo(apk.path, flag) ?: return "файл повреждён"
        if (got.packageName != ctx.packageName) return "это не наше приложение"
        val mine = pm.getPackageInfo(ctx.packageName, flag)
        val a = signers(got)
        if (a.isEmpty() || a != signers(mine)) return "подпись не совпадает с установленной"
        val newCode = if (Build.VERSION.SDK_INT >= 28) got.longVersionCode else got.versionCode.toLong()
        val oldCode = if (Build.VERSION.SDK_INT >= 28) mine.longVersionCode else mine.versionCode.toLong()
        if (newCode <= oldCode) return "версия не новее установленной"
        return null
    }

    fun install(ctx: Context, apk: File) {
        val installer = ctx.packageManager.packageInstaller
        val params = PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL)
        val id = installer.createSession(params)
        val session = installer.openSession(id)
        try {
            apk.inputStream().use { ins ->
                session.openWrite("update", 0, apk.length()).use { os ->
                    ins.copyTo(os)
                    session.fsync(os)
                }
            }
            val intent = Intent(ctx, InstallReceiver::class.java).setAction(ACTION)
            val pending = PendingIntent.getBroadcast(
                ctx, id, intent, PendingIntent.FLAG_MUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
            )
            session.commit(pending.intentSender)
        } finally {
            session.close()
        }
    }
}
