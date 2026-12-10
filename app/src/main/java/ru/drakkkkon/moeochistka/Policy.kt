package ru.drakkkkon.moeochistka

/** Правила, что приложению можно удалять. Чистая логика без Android, чтобы её можно было проверить тестами. */
object Policy {
    val PROTECTED = setOf(
        "DCIM", "Download", "Pictures", "Music", "Movies", "Documents",
        "Alarms", "Notifications", "Podcasts", "Ringtones", "Audiobooks", "Recordings", "Android"
    )
    private val APP_CACHE = Regex("^Android/data/[^/]+/cache(/.*)?$")

    /**
     * canon — полный канонический путь, root — общее хранилище, own — кэш самого приложения.
     * В Android/ разрешён только кэш приложений (Android/data/<пакет>/cache); остальное там
     * (data, obb, media, файлы приложений) и сами стандартные папки не трогаем.
     */
    fun canDelete(canon: String, root: String, own: List<String>): Boolean {
        for (o in own) if (canon.startsWith("$o/")) return true
        if (!canon.startsWith("$root/")) return false
        val rel = canon.removePrefix("$root/")
        if (rel.isEmpty() || rel.contains("/../") || rel.endsWith("/..")) return false
        if (rel == "Android" || rel.startsWith("Android/")) return APP_CACHE.matches(rel)
        if (!rel.contains('/') && rel in PROTECTED) return false
        return true
    }
}
