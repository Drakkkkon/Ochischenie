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
    private const val MONTH_MS = 30L * 24 * 3600 * 1000
    private const val FRESH_MS = 7L * 24 * 3600 * 1000
    private const val MAX_PHOTOS = 1200
    private val THUMB_DIRS = setOf(".thumbnails")
    private val TRASH_DIRS = setOf(".trash", ".Trash", ".trashed", ".cache", "LOST.DIR")
    private val TEMP_EXT = setOf("tmp", "temp")
    private val LOG_EXT = setOf("log", "crdownload", "part")
    private val SHOT_EXT = setOf("png", "jpg", "jpeg", "webp", "mp4")
    private val MESSENGER_PKGS = listOf(
        "com.whatsapp", "com.whatsapp.w4b", "org.telegram.messenger", "org.telegram.messenger.web",
        "org.thunderdog.challegram", "com.viber.voip"
    )

    class Item(val file: File, val size: Long, val keepDir: Boolean = false, var trash: Boolean = false)

    class Group(val id: String, val title: String, val hint: String, val kind: Int, val safe: Boolean) {
        val items = ArrayList<Item>()
        val total: Long get() = items.sumOf { it.size }
    }

    class Volume(val name: String, val total: Long, val free: Long)

    class Storage(
        val total: Long, val free: Long,
        val photoVideo: Long, val audio: Long, val docs: Long,
        val hasCats: Boolean,
        val extra: List<Volume> = emptyList()
    ) {
        val used: Long get() = total - free
        val apps: Long get() = maxOf(0L, used - photoVideo - audio - docs)
    }

    class DeleteResult(val count: Int, val bytes: Long, val gone: Set<String>, val toTrash: Boolean)

    private class Photo(val item: Item, val sig: Photos.Sig)

    private class State(val progress: (Int) -> Unit) {
        var root: File = Environment.getExternalStorageDirectory()
        var prefix: String = root.path + "/"
        var dl: String = File(root, "Download").path + "/"
        val now: Long = System.currentTimeMillis()
        val cache = Group("cache", "Кэш приложений и миниатюры", "Пересоздаётся само", KIND_JUNK, true)
        val temp = Group("temp", "Временные файлы", ".tmp и .temp старше 7 дней", KIND_JUNK, true)
        val empty = Group("empty", "Пустые папки", "Старше 7 дней, не скрытые", KIND_JUNK, true)
        val msgr = Group("msgr", "Файлы мессенджеров", "WhatsApp, Telegram, Viber: медиа старше 30 дней", KIND_JUNK, false)
        val shots = Group("shots", "Старые скриншоты", "Старше 30 дней", KIND_JUNK, false)
        val trash = Group("trash", "Корзины и восстановленное", "Проверьте: это может быть ваша корзина", KIND_JUNK, false)
        val logs = Group("logs", "Журналы и недокачанные файлы", ".log, .part, .crdownload: проверьте", KIND_JUNK, false)
        val zero = Group("zero", "Пустые файлы (0 байт)", "Обычно это сбой при копировании или загрузке", KIND_JUNK, false)
        val oldDl = Group("olddl", "Старые загрузки", "В «Загрузках» дольше 90 дней", KIND_JUNK, false)
        val apks = Group("apk", "Установочные APK", "Проверьте, нужны ли они", KIND_JUNK, false)
        val dup = Group("dup", "Дубликаты файлов", "Лишние копии, самый старый файл остаётся", KIND_DUP, false)
        val similar = Group("similar", "Похожие фото", "Серии и почти одинаковые снимки, лучший остаётся", KIND_DUP, false)
        val big = Group("big", "Большие файлы", "Больше 100 МБ, проверьте вручную", KIND_BIG, false)
        val cands = ArrayList<Item>()
        val photos = ArrayList<Item>()
        var count = 0

        fun useRoot(r: File) {
            root = r
            prefix = r.path + "/"
            dl = File(r, "Download").path + "/"
        }
    }

    /** Корни хранилищ: основная память и подключённые SD-карты или флешки (если приложению видны). */
    fun roots(ctx: Context): List<File> {
        val primary = Environment.getExternalStorageDirectory()
        val out = arrayListOf(primary)
        try {
            val pc = primary.canonicalPath
            for (d in ctx.getExternalFilesDirs(null)) {
                if (d == null) continue
                val i = d.path.indexOf("/Android/data/")
                if (i <= 0) continue
                val r = File(d.path.substring(0, i))
                if (r.isDirectory && r.canRead() && r.canonicalPath != pc && out.none { it.canonicalPath == r.canonicalPath }) out.add(r)
            }
        } catch (e: Exception) {
        }
        return out
    }

    fun storage(ctx: Context, withCats: Boolean): Storage {
        val st = StatFs(Environment.getExternalStorageDirectory().path)
        val total = st.totalBytes
        val free = st.availableBytes
        val extra = ArrayList<Volume>()
        try {
            for ((i, r) in roots(ctx).withIndex()) {
                if (i == 0) continue
                val s = StatFs(r.path)
                extra.add(Volume(r.name.ifEmpty { "SD-карта" }, s.totalBytes, s.availableBytes))
            }
        } catch (e: Exception) {
        }
        if (!withCats) return Storage(total, free, 0L, 0L, 0L, false, extra)
        val pv = sumMedia(ctx, MediaStore.Images.Media.EXTERNAL_CONTENT_URI, null) +
            sumMedia(ctx, MediaStore.Video.Media.EXTERNAL_CONTENT_URI, null)
        val au = sumMedia(ctx, MediaStore.Audio.Media.EXTERNAL_CONTENT_URI, null)
        val docs = sumMedia(
            ctx, MediaStore.Files.getContentUri("external"),
            MediaStore.Files.FileColumns.MEDIA_TYPE + "=0"
        )
        return Storage(total, free, pv, au, docs, true, extra)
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

    /** deep = false: быстрый режим для фоновой проверки (без дубликатов и похожих фото). */
    fun scan(ctx: Context, deep: Boolean = true, progress: (Int) -> Unit): List<Group> {
        val st = State(progress)
        val rs = roots(ctx)
        for ((i, r) in rs.withIndex()) {
            st.useRoot(r)
            if (i == 0) addAppCaches(ctx, st)
            scanMessengers(st)
            walk(r, 0, 0, st)
        }
        if (deep) {
            findDuplicates(st)
            findSimilar(st)
        }
        st.big.items.sortByDescending { it.size }
        while (st.big.items.size > 40) st.big.items.removeAt(st.big.items.size - 1)
        val all = listOf(
            st.cache, st.temp, st.empty, st.msgr, st.shots, st.trash, st.logs, st.zero, st.oldDl, st.apks,
            st.dup, st.similar, st.big
        )
        for (g in all) if (!g.safe) for (x in g.items) x.trash = true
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
            if (s > 0) st.cache.items.add(Item(d, s, true))
        }
    }

    /** Медиа мессенджеров из Android/media/<пакет>: только старше 30 дней, без баз и резервных копий. */
    private fun scanMessengers(st: State) {
        for (pkg in MESSENGER_PKGS) {
            val base = File(st.root, "Android/media/$pkg")
            if (base.isDirectory) walkMessenger(base, 0, st)
        }
    }

    private fun walkMessenger(dir: File, depth: Int, st: State) {
        if (depth > 10) return
        val list = dir.listFiles() ?: return
        for (f in list) {
            if (isLink(f)) continue
            val rel = f.path.removePrefix(st.prefix)
            if (f.isDirectory) {
                if (f.name in setOf("Databases", "databases", "Backups", "backups", "Backup", "backup")) continue
                walkMessenger(f, depth + 1, st)
            } else if (!f.name.startsWith(".") && Policy.isMessengerMedia(rel) && st.now - f.lastModified() > MONTH_MS) {
                st.msgr.items.add(Item(f, f.length()))
            }
        }
    }

    fun dirSize(d: File, depth: Int): Long {
        if (depth > 8) return 0L
        val list = d.listFiles() ?: return 0L
        var s = 0L
        for (f in list) {
            if (isLink(f)) continue
            s += if (f.isDirectory) dirSize(f, depth + 1) else f.length()
        }
        return s
    }

    /** junk: 0 обычная папка, 1 миниатюры, 2 корзины/восстановленное. Возвращает true, если в папке есть файлы. */
    private fun walk(dir: File, depth: Int, junk: Int, st: State): Boolean {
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
                val kind = if (junk != 0) junk else if (f.name in THUMB_DIRS) 1 else if (f.name in TRASH_DIRS) 2 else 0
                val nonEmpty = walk(f, depth + 1, kind, st)
                if (nonEmpty) {
                    hasFiles = true
                } else if (kind == 0 && !(depth == 0 && f.name in Policy.PROTECTED) && !f.name.startsWith(".") &&
                    st.now - f.lastModified() > FRESH_MS
                ) {
                    val prefix = f.path + "/"
                    st.empty.items.removeAll { it.file.path.startsWith(prefix) }
                    st.empty.items.add(Item(f, 0L))
                }
            } else {
                hasFiles = true
                classify(f, junk, st)
            }
        }
        return hasFiles
    }

    private fun classify(f: File, junk: Int, st: State) {
        val size = f.length()
        st.count++
        if (st.count % 250 == 0) st.progress(st.count)
        val item = Item(f, size)
        if (junk == 1) {
            st.cache.items.add(item)
            return
        }
        if (junk == 2) {
            st.trash.items.add(item)
            return
        }
        val name = f.name.lowercase()
        val ext = name.substringAfterLast('.', "")
        val rel = f.path.removePrefix(st.prefix)
        val age = st.now - f.lastModified()
        if (ext in TEMP_EXT) {
            if (age > FRESH_MS) st.temp.items.add(item) else st.logs.items.add(item)
            return
        }
        if (ext in LOG_EXT || name.endsWith("~")) {
            st.logs.items.add(item)
            return
        }
        if (ext == "apk") {
            st.apks.items.add(item)
            return
        }
        if (size == 0L && !name.startsWith(".")) {
            st.zero.items.add(item)
            return
        }
        // старые «легальные» папки мессенджеров в корне памяти
        if (age > MONTH_MS && !name.startsWith(".") &&
            (rel.startsWith("WhatsApp/Media/") || rel.startsWith("Telegram/") || rel.startsWith("Viber/media/") || rel.startsWith("Download/Telegram/"))
        ) {
            st.msgr.items.add(item)
            return
        }
        if (age > MONTH_MS && ext in SHOT_EXT && f.path.lowercase().contains("/screenshots/")) {
            st.shots.items.add(item)
            return
        }
        if (size >= BIG) st.big.items.add(item)
        if (f.path.startsWith(st.dl) && age > OLD_MS) st.oldDl.items.add(item)
        if (size in DUP_MIN..DUP_MAX) st.cands.add(item)
        if (ext in Photos.IMAGE_EXT && size in 30_000L..30_000_000L && (rel.startsWith("DCIM/") || rel.startsWith("Pictures/"))) {
            st.photos.add(item)
        }
    }

    private fun findDuplicates(st: State) {
        var hashed = 0L
        val bySize = HashMap<Long, MutableList<Item>>()
        for (x in st.cands) bySize.getOrPut(x.size) { ArrayList() }.add(x)
        for (list in bySize.values) {
            if (list.size < 2) continue
            if (hashed > 3_000_000_000L) break
            val quick = HashMap<String, MutableList<Item>>()
            for (x in list) {
                val q = hash(x.file, 65536L) ?: continue
                quick.getOrPut(q) { ArrayList() }.add(x)
            }
            val byHash = HashMap<String, MutableList<Item>>()
            for (cand in quick.values) {
                if (cand.size < 2) continue
                for (x in cand) {
                    val h = hash(x.file, Long.MAX_VALUE) ?: continue
                    hashed += x.size
                    byHash.getOrPut(h) { ArrayList() }.add(x)
                }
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

    /** Похожие фото: сравниваем «отпечатки», в каждой группе оставляем самый большой файл. */
    private fun findSimilar(st: State) {
        val already = HashSet<String>()
        for (x in st.dup.items) already.add(x.file.path)
        val photos = ArrayList<Photo>()
        val src = st.photos.filter { it.file.path !in already }.sortedByDescending { it.file.lastModified() }.take(MAX_PHOTOS)
        var n = 0
        for (it in src) {
            n++
            if (n % 20 == 0) st.progress(st.count + n)
            val sig = Photos.signature(it.file) ?: continue
            photos.add(Photo(it, sig))
        }
        val parent = IntArray(photos.size) { it }
        fun find(x: Int): Int {
            var r = x
            while (parent[r] != r) r = parent[r]
            var c = x
            while (parent[c] != r) {
                val nx = parent[c]
                parent[c] = r
                c = nx
            }
            return r
        }
        for (i in photos.indices) for (j in i + 1 until photos.size) {
            if (Photos.similar(photos[i].sig, photos[j].sig)) {
                val a = find(i)
                val b = find(j)
                if (a != b) parent[a] = b
            }
        }
        val clusters = HashMap<Int, MutableList<Photo>>()
        for (i in photos.indices) clusters.getOrPut(find(i)) { ArrayList() }.add(photos[i])
        for (c in clusters.values) {
            if (c.size < 2 || c.size > 40) continue
            c.sortWith(Comparator<Photo> { a, b ->
                val s = b.item.size.compareTo(a.item.size)
                if (s != 0) s else a.item.file.lastModified().compareTo(b.item.file.lastModified())
            })
            for (i in 1 until c.size) st.similar.items.add(c[i].item)
        }
    }

    private fun hash(f: File, limit: Long): String? {
        return try {
            val md = MessageDigest.getInstance("MD5")
            FileInputStream(f).use { ins ->
                val buf = ByteArray(65536)
                var left = limit
                while (left > 0) {
                    val n = ins.read(buf, 0, minOf(buf.size.toLong(), left).toInt())
                    if (n < 0) break
                    md.update(buf, 0, n)
                    left -= n
                }
            }
            md.digest().joinToString("") { b -> "%02x".format(b) }
        } catch (e: Exception) {
            null
        }
    }

    internal fun isLink(f: File): Boolean =
        try {
            Files.isSymbolicLink(f.toPath())
        } catch (e: Exception) {
            true
        }

    /** Проверка «можно ли трогать файл» по правилам Policy. Корни хранилищ считаются один раз. */
    class Guard(ctx: Context) {
        private val roots: List<String> = try {
            roots(ctx).map { it.canonicalPath }
        } catch (e: Exception) {
            emptyList()
        }
        private val own: List<String> = try {
            val l = ArrayList<String>()
            l.add(ctx.cacheDir.canonicalFile.path)
            ctx.externalCacheDir?.let { l.add(it.canonicalFile.path) }
            l
        } catch (e: Exception) {
            emptyList()
        }

        fun ok(f: File): Boolean =
            try {
                !isLink(f) && Policy.canDelete(f.canonicalFile.path, roots, own)
            } catch (e: Exception) {
                false
            }
    }

    private fun remove(f: File, keepSelf: Boolean): Boolean {
        if (isLink(f)) return f.delete()
        if (f.isDirectory) {
            val kids = f.listFiles()
            if (kids != null) for (k in kids) remove(k, false)
        }
        return if (keepSelf) true else f.delete()
    }

    /** forever = false: файлы пользователя уходят в корзину приложения, кэш и пустые папки удаляются сразу. */
    fun delete(ctx: Context, items: List<Item>, forever: Boolean): DeleteResult {
        var n = 0
        var bytes = 0L
        var movedToTrash = false
        val gone = HashSet<String>()
        val guard = Guard(ctx)
        for (x in items) {
            if (!guard.ok(x.file)) continue
            val useTrash = x.trash && !forever && x.file.isFile
            val ok = try {
                if (useTrash) Trash.moveIn(ctx, x.file) else remove(x.file, x.keepDir)
            } catch (e: Exception) {
                false
            }
            if (ok || (!useTrash && (!x.file.exists() || x.keepDir))) {
                n++
                bytes += x.size
                gone.add(x.file.path)
                if (useTrash) movedToTrash = true
            }
        }
        if (gone.isNotEmpty()) {
            try {
                MediaScannerConnection.scanFile(ctx, gone.toTypedArray(), null, null)
            } catch (e: Exception) {
            }
        }
        return DeleteResult(n, bytes, gone, movedToTrash)
    }
}
