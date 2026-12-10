package ru.drakkkkon.moeochistka

import android.content.Context
import android.media.MediaScannerConnection
import java.io.File
import java.util.Random

/**
 * Корзина приложения: файлы переносятся в папку приложения на том же носителе и хранятся 30 дней.
 * Оттуда их можно вернуть на прежнее место. Список лежит в index.tsv рядом с файлами.
 */
object Trash {
    const val KEEP_MS = 30L * 24 * 3600 * 1000
    private val rnd = Random()

    class Entry(val id: String, val orig: String, val size: Long, val time: Long, val dir: File) {
        val file: File get() = File(dir, id)
        val daysLeft: Int get() = maxOf(0L, (time + KEEP_MS - System.currentTimeMillis()) / 86_400_000L).toInt()
    }

    fun dirs(ctx: Context): List<File> {
        val out = ArrayList<File>()
        try {
            for (d in ctx.getExternalFilesDirs("trash")) {
                if (d == null) continue
                d.mkdirs()
                if (d.isDirectory) out.add(d)
            }
        } catch (e: Exception) {
        }
        return out
    }

    private fun volumeRoot(p: String): String = p.substringBefore("/Android/")

    private fun dirFor(ctx: Context, f: File): File? {
        val all = dirs(ctx)
        val v = try {
            volumeRoot(f.canonicalPath)
        } catch (e: Exception) {
            return all.firstOrNull()
        }
        return all.firstOrNull { volumeRoot(it.canonicalPath) == v } ?: all.firstOrNull()
    }

    private fun index(dir: File) = File(dir, "index.tsv")

    private fun readIndex(dir: File): List<Entry> {
        val out = ArrayList<Entry>()
        try {
            val f = index(dir)
            if (!f.exists()) return out
            for (line in f.readLines()) {
                val p = line.split('\t')
                if (p.size != 4) continue
                val size = p[2].toLongOrNull() ?: continue
                val time = p[3].toLongOrNull() ?: continue
                if (!p[0].matches(Regex("[0-9a-f]{6,40}"))) continue
                if (File(dir, p[0]).isFile) out.add(Entry(p[0], p[1], size, time, dir))
            }
        } catch (e: Exception) {
        }
        return out
    }

    private fun writeIndex(dir: File, entries: List<Entry>) {
        try {
            index(dir).writeText(entries.joinToString("") { "${it.id}\t${it.orig}\t${it.size}\t${it.time}\n" })
        } catch (e: Exception) {
        }
    }

    @Synchronized
    fun list(ctx: Context): List<Entry> =
        dirs(ctx).flatMap { readIndex(it) }.sortedByDescending { it.time }

    fun total(ctx: Context): Long = list(ctx).sumOf { it.size }

    private fun move(a: File, b: File): Boolean {
        if (a.renameTo(b)) return true
        return try {
            a.inputStream().use { i -> b.outputStream().use { o -> i.copyTo(o) } }
            if (b.length() == a.length() && a.delete()) true else {
                b.delete()
                false
            }
        } catch (e: Exception) {
            b.delete()
            false
        }
    }

    /** Переносит файл в корзину. Проверка, что файл можно трогать, делается снаружи (Policy). */
    @Synchronized
    fun moveIn(ctx: Context, f: File): Boolean {
        if (!f.isFile) return false
        val d = dirFor(ctx, f) ?: return false
        val orig = try {
            f.canonicalPath
        } catch (e: Exception) {
            return false
        }
        if (orig.contains('\t') || orig.contains('\n')) return false
        val id = java.lang.Long.toHexString(System.nanoTime()) + java.lang.Integer.toHexString(rnd.nextInt(0xFFFFF) + 0x100000)
        val size = f.length()
        if (!move(f, File(d, id))) return false
        val all = ArrayList(readIndex(d))
        all.add(Entry(id, orig, size, System.currentTimeMillis(), d))
        writeIndex(d, all)
        return true
    }

    private fun drop(e: Entry) {
        val rest = readIndex(e.dir).filter { it.id != e.id }
        writeIndex(e.dir, rest)
    }

    /** Возвращает файл на прежнее место (если занято, добавляет номер). Результат: путь или null. */
    @Synchronized
    fun restore(ctx: Context, e: Entry): String? {
        val roots = try {
            Scanner.roots(ctx).map { it.canonicalPath }
        } catch (ex: Exception) {
            return null
        }
        val target = File(e.orig)
        val parent = target.parentFile ?: return null
        if (!Policy.canDelete(e.orig, roots, emptyList())) return null
        if (!parent.exists() && !parent.mkdirs()) return null
        var t = target
        var n = 1
        val base = target.name.substringBeforeLast('.', target.name)
        val ext = target.name.substringAfterLast('.', "")
        while (t.exists()) {
            t = File(parent, if (ext.isEmpty()) "$base ($n)" else "$base ($n).$ext")
            n++
        }
        if (!move(e.file, t)) return null
        drop(e)
        try {
            MediaScannerConnection.scanFile(ctx, arrayOf(t.path), null, null)
        } catch (ex: Exception) {
        }
        return t.path
    }

    @Synchronized
    fun deleteForever(e: Entry): Boolean {
        val ok = e.file.delete() || !e.file.exists()
        if (ok) drop(e)
        return ok
    }

    /** Удаляет из корзины всё, что хранится дольше 30 дней. */
    @Synchronized
    fun purgeExpired(ctx: Context): Long {
        var freed = 0L
        val now = System.currentTimeMillis()
        for (e in list(ctx)) if (now - e.time > KEEP_MS && deleteForever(e)) freed += e.size
        return freed
    }

    @Synchronized
    fun emptyAll(ctx: Context): Long {
        var freed = 0L
        for (e in list(ctx)) if (deleteForever(e)) freed += e.size
        return freed
    }
}
