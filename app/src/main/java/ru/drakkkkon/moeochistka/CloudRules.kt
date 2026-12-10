package ru.drakkkkon.moeochistka

import java.io.File
import java.io.FileInputStream
import java.nio.file.Files
import java.security.MessageDigest

class CloudException(message: String, val kind: String = "error") : Exception(message)

class LocalFile(val rel: String, val file: File, val size: Long)

class RemoteFile(val rel: String, val id: String, val size: Long?, val md5: String?, val native: Boolean)

class CompareResult {
    /** Есть на Диске и совпадает (размер и MD5). */
    val same = ArrayList<LocalFile>()

    /** Нет на Диске. */
    val missing = ArrayList<LocalFile>()

    /** Файл с таким путём есть, но содержимое другое. Не заменяется. */
    val different = ArrayList<Pair<LocalFile, RemoteFile>>()

    /** Есть на Диске, нет на устройстве (включая документы Google). */
    val cloudOnly = ArrayList<RemoteFile>()
}

class LocalScan(val files: List<LocalFile>, val skipped: Int)

/** Правила и сверка для выгрузки на Google Диск. Чистая логика без Android: проверяется тестами. Ничего не удаляет и не заменяет. */
object CloudRules {
    const val SCOPE_FULL = "https://www.googleapis.com/auth/drive"
    const val SCOPE_FILE = "https://www.googleapis.com/auth/drive.file"
    const val FOLDER_MIME = "application/vnd.google-apps.folder"

    private val ID_RE = Regex("^[A-Za-z0-9_-]{10,100}$")
    private val SKIP_EXT = setOf("tmp", "temp", "crdownload", "part", "partial", "download", "lock", "pending", "trashed")

    fun isValidId(id: String?): Boolean = id != null && ID_RE.matches(id)

    /** Идентификатор папки из ссылки Google Диска или из самого идентификатора. «root» не принимается. */
    fun parseFolderId(input: String?): String? {
        if (input.isNullOrBlank()) return null
        val s = input.trim()
        if (isValidId(s)) return s
        val m = Regex("^https://drive\\.google\\.com(/[^?#]*)?(\\?[^#]*)?(#.*)?$").find(s) ?: return null
        val path = m.groupValues[1]
        val query = m.groupValues[2]
        Regex("/folders/([A-Za-z0-9_-]+)").find(path)?.let { if (isValidId(it.groupValues[1])) return it.groupValues[1] }
        Regex("[?&]id=([A-Za-z0-9_-]+)").find(query)?.let { if (isValidId(it.groupValues[1])) return it.groupValues[1] }
        return null
    }

    fun folderUrl(id: String): String = "https://drive.google.com/drive/folders/$id"

    /** Почему папку нельзя выгружать (null, если можно). Только внутри общего хранилища, не корень и не служебная папка Android. */
    fun localFolderProblem(path: String, storageRoot: String): String? {
        if (path.isBlank()) return "Папка не выбрана."
        val canon = try {
            File(path).canonicalPath
        } catch (e: Exception) {
            return "Некорректный путь."
        }
        val root = try {
            File(storageRoot).canonicalPath
        } catch (e: Exception) {
            storageRoot
        }
        if (canon == root) return "Всю память выгружать нельзя: выберите конкретную папку (DCIM, Documents и т. п.)."
        if (!canon.startsWith("$root/")) return "Можно выбрать только папку во внутренней памяти."
        val rel = canon.removePrefix("$root/")
        val first = rel.substringBefore('/')
        if (first == "Android") return "Служебную папку Android выгружать нельзя."
        if (rel.split('/').any { it.startsWith(".") }) return "Скрытые папки выгружать нельзя."
        return null
    }

    /** Скрытые, временные и служебные файлы не выгружаются. */
    fun shouldSkip(name: String): Boolean {
        if (name.startsWith(".") || name.startsWith("~$")) return true
        if (name == "desktop.ini" || name == "Thumbs.db") return true
        val ext = name.substringAfterLast('.', "").lowercase()
        return ext in SKIP_EXT
    }

    fun relKey(rel: String): String = rel.replace('\\', '/').trim('/')

    fun enumerateLocal(root: File, isCancelled: () -> Boolean = { false }): LocalScan {
        val files = ArrayList<LocalFile>()
        var skipped = 0
        val stack = ArrayDeque<File>()
        stack.add(root)
        while (stack.isNotEmpty()) {
            if (isCancelled()) throw InterruptedException()
            val dir = stack.removeLast()
            val list = dir.listFiles() ?: continue
            for (f in list) {
                try {
                    if (Files.isSymbolicLink(f.toPath())) {
                        skipped++
                        continue
                    }
                    if (f.isDirectory) {
                        if (f.name.startsWith(".")) skipped++ else stack.add(f)
                    } else if (f.isFile) {
                        if (shouldSkip(f.name)) {
                            skipped++
                            continue
                        }
                        files.add(LocalFile(relKey(f.relativeTo(root).path), f, f.length()))
                    }
                } catch (e: Exception) {
                    skipped++
                }
            }
        }
        return LocalScan(files, skipped)
    }

    fun md5(f: File): String {
        val md = MessageDigest.getInstance("MD5")
        FileInputStream(f).use { ins ->
            val buf = ByteArray(1 shl 16)
            while (true) {
                val n = ins.read(buf)
                if (n <= 0) break
                md.update(buf, 0, n)
            }
        }
        return md.digest().joinToString("") { "%02x".format(it) }
    }

    /** Сверка по относительным путям: размер, затем MD5 (если Диск её отдаёт). Только раскладывает файлы по группам. */
    fun compare(local: List<LocalFile>, remote: List<RemoteFile>, md5: (LocalFile) -> String = { md5(it.file) }, isCancelled: () -> Boolean = { false }): CompareResult {
        val map = HashMap<String, MutableList<RemoteFile>>()
        for (r in remote) map.getOrPut(r.rel) { ArrayList() }.add(r)
        val res = CompareResult()
        val localRels = HashSet<String>()
        for (lf in local) {
            if (isCancelled()) throw InterruptedException()
            localRels.add(lf.rel)
            val cands = map[lf.rel]?.filter { !it.native }.orEmpty()
            if (cands.isEmpty()) {
                res.missing.add(lf)
                continue
            }
            var h: String? = null
            val same = cands.any { x ->
                if (x.size != null && x.size != lf.size) return@any false
                if (x.md5.isNullOrEmpty()) return@any true
                if (h == null) h = md5(lf)
                x.md5.equals(h, ignoreCase = true)
            }
            if (same) res.same.add(lf) else res.different.add(lf to cands[0])
        }
        for (r in remote) if (r.rel !in localRels) res.cloudOnly.add(r)
        return res
    }
}
