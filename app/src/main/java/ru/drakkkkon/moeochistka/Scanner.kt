package ru.drakkkkon.moeochistka

import android.content.Context
import android.media.MediaScannerConnection
import android.net.Uri
import android.os.Environment
import android.os.StatFs
import android.provider.MediaStore
import java.io.File
import java.io.FileInputStream
import java.nio.file.Files
import java.security.MessageDigest

object Scanner {
    const val KIND_JUNK = 0
    const val KIND_DUP = 1
    const val KIND_BIG = 2

    private const val BIG = 100_000_000L
    private const val DUP_MIN = 100_000L
    private const val DUP_MAX = 64_000_000L
    private const val OLD_MS = 90L * 24 * 3600 * 1000
    private val JUNK_DIRS = setOf(".thumbnails", ".trash", ".Trash", ".trashed", ".cache", "LOST.DIR")
    private val PROTECTED = setOf(
        "DCIM", "Download", "Pictures", "Music", "Movies", "Documents",
        "Alarms", "Notifications", "Podcasts", "Ringtones", "Audiobooks", "Recordings"
    )
    private val TEMP_EXT = setOf("tmp", "temp", "log", "crdownload", "part")

    class Item(val file: File, val size: Long)

    class Group(val id: String, val title: String, val hint: String, val kind: Int, val safe: Boolean) {
        val items = ArrayList<Item>()
        val total: Long get() = items.sumOf { it.size }
    }

    class Storage(
        val total: Long, val free: Long,
        val photoVideo: Long, val audio: Long, val docs: Long,
        val hasCats: Boolean
    ) {
        val used: Long get() = total - free
        val apps: Long get() = maxOf(0L, used - photoVideo - audio - docs)
    }

    class DeleteResult(val count: Int, val bytes: Long, val gone: Set<String>)

    private class State(val progress: (Int) -> Unit) {
        val root: File = Environment.getExternalStorageDirectory()
        val dl: String = File(root, "Download").path + "/"
        val now: Long = System.currentTimeMillis()
        val cache = Group("cache", "Кэш и миниатюры", "Безопасно удалить, пересоздаётся само", KIND_JUNK, true)
        val temp = Group("temp", "Временные файлы", "Журналы и недокачанные файлы", KIND_JUNK, true)
        val empty = Group("empty", "Пустые папки", "Ничего не содержат", KIND_JUNK, true)
        val oldDl = Group("olddl", "Старые загрузки", "В «Загрузках» дольше 90 дней", KIND_JUNK, false)
        val apks = Group("apk", "Установочные APK", "Проверьте, нужны ли они", KIND_JUNK, false)
        val dup = Group("dup", "Дубликаты файлов", "Лишние копии, самый старый файл остаётся", KIND_DUP, false)
        val big = Group("big", "Большие файлы", "Больше 100 МБ, проверьте вручную", KIND_BIG, false)
        val cands = ArrayList<Item>()
        var count = 0
    }

    fun storage(ctx: Context, withCats: Boolean): Storage {
        val st = StatFs(Environment.getExternalStorageDirectory().path)
        val total = st.totalBytes
        val free = st.availableBytes
        if (!withCats) return Storage(total, free, 0L, 0L, 0L, false)
        val pv = sumMedia(ctx, MediaStore.Images.Media.EXTERNAL_CONTENT_URI, null) +
            sumMedia(ctx, MediaStore.Video.Media.EXTERNAL_CONTENT_URI, null)
        val au = sumMedia(ctx, MediaStore.Audio.Media.EXTERNAL_CONTENT_URI, null)
        val docs = sumMedia(
            ctx, MediaStore.Files.getContentUri("external"),
            MediaStore.Files.FileColumns.MEDIA_TYPE + "=0"
        )
        return Storage(total, free, pv, au, docs, true)
    }

    private fun sumMedia(ctx: Context, uri: Uri, selection: String?): Long {
        var sum = 0L
        try {
            ctx.contentResolver.query(uri, arrayOf(MediaStore.MediaColumns.SIZE), selection, null, null)?.use { c ->
                while (c.moveToNext()) sum += c.getLong(0)
            }
        } catch (e: Exception) {
        }
        return sum
    }

    fun scan(ctx: Context, progress: (Int) -> Unit): List<Group> {
        val st = State(progress)
        addAppCaches(ctx, st)
        walk(st.root, 0, false, st)
        findDuplicates(st)
        st.big.items.sortByDescending { it.size }
        while (st.big.items.size > 40) st.big.items.removeAt(st.big.items.size - 1)
        val all = listOf(st.cache, st.temp, st.empty, st.oldDl, st.apks, st.dup, st.big)
        return all.filter { it.items.isNotEmpty() }.sortedByDescending { it.total }
    }

    private fun addAppCaches(ctx: Context, st: State) {
        val dirs = ArrayList<File>()
        dirs.add(ctx.cacheDir)
        ctx.externalCacheDir?.let { dirs.add(it) }
        try {
            File(st.root, "Android/data").listFiles()?.forEach { app ->
                val c = File(app, "cache")
                if (c.isDirectory) dirs.add(c)
            }
        } catch (e: Exception) {
        }
        for (d in dirs) {
            val s = dirSize(d, 0)
            if (s > 0) st.cache.items.add(Item(d, s))
        }
    }

    private fun dirSize(d: File, depth: Int): Long {
        if (depth > 8) return 0L
        val list = d.listFiles() ?: return 0L
        var s = 0L
        for (f in list) {
            if (isLink(f)) continue
            s += if (f.isDirectory) dirSize(f, depth + 1) else f.length()
        }
        return s
    }

    /** Возвращает true, если в папке есть хотя бы один файл (или содержимое неизвестно). */
    private fun walk(dir: File, depth: Int, junkDir: Boolean, st: State): Boolean {
        val list = dir.listFiles() ?: return true
        if (list.isEmpty()) return false
        var hasFiles = false
        for (f in list) {
            if (isLink(f)) {
                hasFiles = true
                continue
            }
            if (f.isDirectory) {
                if (depth == 0 && f.name == "Android") {
                    hasFiles = true
                    continue
                }
                if (depth >= 12) {
                    hasFiles = true
                    continue
                }
                val isJunk = junkDir || f.name in JUNK_DIRS
                val nonEmpty = walk(f, depth + 1, isJunk, st)
                if (nonEmpty) {
                    hasFiles = true
                } else if (!(depth == 0 && f.name in PROTECTED) && !isJunk) {
                    val prefix = f.path + "/"
                    st.empty.items.removeAll { it.file.path.startsWith(prefix) }
                    st.empty.items.add(Item(f, 0L))
                }
            } else {
                hasFiles = true
                classify(f, junkDir, st)
            }
        }
        return hasFiles
    }

    private fun classify(f: File, junkDir: Boolean, st: State) {
        val size = f.length()
        st.count++
        if (st.count % 250 == 0) st.progress(st.count)
        val item = Item(f, size)
        if (junkDir) {
            st.cache.items.add(item)
            return
        }
        val name = f.name.lowercase()
        val ext = name.substringAfterLast('.', "")
        if (ext in TEMP_EXT || name.endsWith("~")) {
            st.temp.items.add(item)
            return
        }
        if (ext == "apk") {
            st.apks.items.add(item)
            return
        }
        if (size >= BIG) st.big.items.add(item)
        if (f.path.startsWith(st.dl) && st.now - f.lastModified() > OLD_MS) st.oldDl.items.add(item)
        if (size in DUP_MIN..DUP_MAX) st.cands.add(item)
    }

    private fun findDuplicates(st: State) {
        var hashed = 0L
        val bySize = HashMap<Long, MutableList<Item>>()
        for (x in st.cands) bySize.getOrPut(x.size) { ArrayList() }.add(x)
        for (list in bySize.values) {
            if (list.size < 2) continue
            if (hashed > 3_000_000_000L) break
            val byHash = HashMap<String, MutableList<Item>>()
            for (x in list) {
                val h = hash(x.file) ?: continue
                hashed += x.size
                byHash.getOrPut(h) { ArrayList() }.add(x)
            }
            for (g in byHash.values) {
                if (g.size < 2) continue
                g.sortWith(Comparator<Item> { a, b ->
                    val c = a.file.lastModified().compareTo(b.file.lastModified())
                    if (c != 0) c else a.file.path.length.compareTo(b.file.path.length)
                })
                for (i in 1 until g.size) st.dup.items.add(g[i])
            }
        }
    }

    private fun hash(f: File): String? {
        return try {
            val md = MessageDigest.getInstance("MD5")
            FileInputStream(f).use { ins ->
                val buf = ByteArray(65536)
                while (true) {
                    val n = ins.read(buf)
                    if (n < 0) break
                    md.update(buf, 0, n)
                }
            }
            md.digest().joinToString("") { b -> "%02x".format(b) }
        } catch (e: Exception) {
            null
        }
    }

    private fun isLink(f: File): Boolean =
        try {
            Files.isSymbolicLink(f.toPath())
        } catch (e: Exception) {
            true
        }

    /** Удаляем только внутри общего хранилища и кэша самого приложения, ссылки не разворачиваем. */
    private fun allowed(ctx: Context, f: File): Boolean {
        return try {
            if (isLink(f)) return false
            val canon = f.canonicalFile.path
            val roots = ArrayList<String>()
            roots.add(Environment.getExternalStorageDirectory().canonicalFile.path)
            roots.add(ctx.cacheDir.canonicalFile.path)
            ctx.externalCacheDir?.let { roots.add(it.canonicalFile.path) }
            roots.any { canon.startsWith("$it/") }
        } catch (e: Exception) {
            false
        }
    }

    private fun remove(f: File): Boolean {
        if (isLink(f)) return f.delete()
        if (f.isDirectory) {
            val kids = f.listFiles()
            if (kids != null) for (k in kids) remove(k)
        }
        return f.delete()
    }

    fun delete(ctx: Context, items: List<Item>): DeleteResult {
        var n = 0
        var bytes = 0L
        val gone = HashSet<String>()
        for (x in items) {
            if (!allowed(ctx, x.file)) continue
            val ok = try {
                remove(x.file)
            } catch (e: Exception) {
                false
            }
            if (ok || !x.file.exists()) {
                n++
                bytes += x.size
                gone.add(x.file.path)
            }
        }
        if (gone.isNotEmpty()) {
            try {
                MediaScannerConnection.scanFile(ctx, gone.toTypedArray(), null, null)
            } catch (e: Exception) {
            }
        }
        return DeleteResult(n, bytes, gone)
    }
}
