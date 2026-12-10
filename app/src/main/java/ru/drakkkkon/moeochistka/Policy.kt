package ru.drakkkkon.moeochistka

/** Правила, что приложению можно удалять. Чистая логика без Android, чтобы её можно было проверить тестами. */
object Policy {
    val PROTECTED = setOf(
        "DCIM", "Download", "Pictures", "Music", "Movies", "Documents",
        "Alarms", "Notifications", "Podcasts", "Ringtones", "Audiobooks", "Recordings", "Android"
    )
    private val APP_CACHE = Regex("^Android/data/[^/]+/cache(/.*)?$")

    /** Медиа известных мессенджеров. Базы и резервные копии чатов не трогаем никогда. */
    private val MESSENGER_MEDIA = Regex(
        "^Android/media/(com\\.whatsapp|com\\.whatsapp\\.w4b|org\\.telegram\\.messenger|org\\.telegram\\.messenger\\.web|" +
            "org\\.thunderdog\\.challegram|com\\.viber\\.voip)/.+"
    )
    private val MESSENGER_SKIP = setOf("Databases", "databases", "Backups", "backups", "Backup", "backup")

    /** Типы файлов, которые приложение не удаляет само (программы, системные и настроечные файлы). */
    val PROTECTED_EXT = setOf(
        "so", "dex", "odex", "vdex", "art", "jar", "obb", "db", "db-wal", "db-shm", "crypt14", "crypt15"
    )

    fun isMessengerMedia(rel: String): Boolean =
        MESSENGER_MEDIA.matches(rel) && rel.split('/').none { it in MESSENGER_SKIP } && !rel.contains("/../")

    /**
     * canon — полный канонический путь, roots — корни хранилищ (память и SD-карты), own — кэш самого приложения.
     * В Android/ разрешён только кэш приложений (Android/data/<пакет>/cache) и медиа мессенджеров
     * (Android/media/<пакет>, без баз и резервных копий); остальное там и сами стандартные папки не трогаем.
     */
    fun canDelete(canon: String, roots: List<String>, own: List<String>): Boolean {
        for (o in own) if (canon.startsWith("$o/")) return true
        val root = roots.firstOrNull { canon.startsWith("$it/") } ?: return false
        val rel = canon.removePrefix("$root/")
        if (rel.isEmpty() || rel.contains("/../") || rel.endsWith("/..")) return false
        if (rel == "Android" || rel.startsWith("Android/")) return APP_CACHE.matches(rel) || isMessengerMedia(rel)
        if (!rel.contains('/') && rel in PROTECTED) return false
        val ext = rel.substringAfterLast('.', "").lowercase()
        if (ext in PROTECTED_EXT) return false
        return true
    }

    fun canDelete(canon: String, root: String, own: List<String>): Boolean = canDelete(canon, listOf(root), own)
}
