package ru.drakkkkon.moeochistka

import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.RectF
import android.view.MotionEvent
import android.view.View

class SliceItem(val name: String, val size: Long, val isDir: Boolean, val path: String? = null)

class Slice(val item: SliceItem?, val label: String, val size: Long, val fraction: Double, val start: Double, val sweep: Double, val colorIndex: Int)

/** Расчёт круговой диаграммы: самые большие части и «Прочее». Чистая логика, проверяется тестами. */
object Donut {
    const val MAX_SWEEP = 359.9

    fun build(items: List<SliceItem>, maxSlices: Int = 10, otherLabel: String = "Прочее"): List<Slice> {
        val pos = items.filter { it.size > 0 }.sortedByDescending { it.size }
        val total = pos.sumOf { it.size }.toDouble()
        if (total <= 0.0) return emptyList()
        val shown = pos.take(maxSlices)
        val rest = pos.drop(maxSlices)
        val out = ArrayList<Slice>()
        var angle = -90.0
        fun add(item: SliceItem?, label: String, size: Long, color: Int) {
            val f = size / total
            val sw = minOf(f * 360.0, MAX_SWEEP)
            out.add(Slice(item, label, size, f, angle, sw, color))
            angle += f * 360.0
        }
        shown.forEachIndexed { i, it -> add(it, it.name, it.size, i) }
        if (rest.isNotEmpty()) add(null, "$otherLabel (${rest.size})", rest.sumOf { it.size }, -1)
        return out
    }
}

/** Пояснения к известным папкам и файлам во внутренней памяти. */
object FolderHints {
    private val DIRS = mapOf(
        "DCIM" to "Фото и видео с камеры.",
        "Download" to "Загрузки из браузера и мессенджеров. Часто там старые установщики и архивы.",
        "Pictures" to "Картинки и скриншоты.",
        "Movies" to "Видео.",
        "Music" to "Музыка.",
        "Documents" to "Документы.",
        "Android" to "Данные приложений: кэш, сохранения, медиа. На новых версиях Android часть папок закрыта от просмотра, размер может быть занижен.",
        "WhatsApp" to "Файлы и копии чатов WhatsApp.",
        "Telegram" to "Файлы и медиа из Telegram.",
        "Viber" to "Файлы Viber.",
        "Alarms" to "Мелодии будильника.",
        "Ringtones" to "Мелодии звонка.",
        "Notifications" to "Звуки уведомлений.",
        "Recordings" to "Записи диктофона.",
        "Podcasts" to "Подкасты.",
        "Audiobooks" to "Аудиокниги.",
        ".thumbnails" to "Миниатюры галереи: можно очистить, пересоздадутся.",
        "LOST.DIR" to "Восстановленные обрывки файлов.",
        "data" to "Данные установленных приложений.",
        "media" to "Медиафайлы приложений (например, мессенджеров).",
        "obb" to "Кэш игр (OBB): без него игра скачает данные заново.",
        "cache" to "Кэш: временные данные, обычно безопасно очищать.",
    )

    fun describe(name: String, isDir: Boolean): String {
        if (isDir) return DIRS[name] ?: if (name.startsWith(".")) "Скрытая служебная папка." else "Папка."
        return when (name.substringAfterLast('.', "").lowercase()) {
            "apk", "xapk", "apks" -> "Установочный файл приложения. Если приложение уже установлено, файл можно удалить."
            "zip", "rar", "7z", "tar", "gz" -> "Архив."
            "mp4", "mkv", "avi", "mov", "webm" -> "Видео."
            "jpg", "jpeg", "png", "webp", "heic", "gif" -> "Изображение."
            "mp3", "flac", "m4a", "ogg", "wav" -> "Аудио."
            "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "txt" -> "Документ."
            "iso", "img" -> "Образ диска."
            "obb" -> "Данные игры (OBB)."
            else -> "Файл."
        }
    }
}

val DONUT_COLORS = intArrayOf(
    Color.parseColor("#1F6FEB"), Color.parseColor("#12A594"), Color.parseColor("#F5A524"), Color.parseColor("#E5484D"), Color.parseColor("#8E4EC6"),
    Color.parseColor("#30A46C"), Color.parseColor("#0091FF"), Color.parseColor("#F76B15"), Color.parseColor("#D6409F"), Color.parseColor("#7C8AA0"),
)
val DONUT_OTHER: Int = Color.parseColor("#B6C0D0")

fun donutColor(i: Int): Int = if (i < 0) DONUT_OTHER else DONUT_COLORS[i % DONUT_COLORS.size]

/** Кольцевая диаграмма. Нажатие на часть выбирает её и показывает подпись в центре. */
class DonutView(context: Context) : View(context) {
    var slices: List<Slice> = emptyList()
        set(v) {
            field = v
            selected = -1
            invalidate()
        }
    var centerTitle: String = ""
    var centerSub: String = ""
    var onSelect: ((Int) -> Unit)? = null
    var selected = -1
        private set

    private val arc = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE }
    private val t1 = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = Color.parseColor("#14213D"); textAlign = Paint.Align.CENTER; isFakeBoldText = true }
    private val t2 = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = Color.parseColor("#5B6678"); textAlign = Paint.Align.CENTER }
    private val rect = RectF()

    override fun onMeasure(w: Int, h: Int) {
        val s = MeasureSpec.getSize(w)
        val side = minOf(s, (320 * resources.displayMetrics.density).toInt())
        setMeasuredDimension(s, side)
    }

    private fun geom(): Triple<Float, Float, Float> {
        val d = resources.displayMetrics.density
        val stroke = 44f * d
        val r = minOf(width, height) / 2f - stroke / 2f - 8f * d
        return Triple(width / 2f, height / 2f, r)
    }

    override fun onDraw(c: Canvas) {
        val d = resources.displayMetrics.density
        val (cx, cy, r) = geom()
        rect.set(cx - r, cy - r, cx + r, cy + r)
        arc.strokeWidth = 44f * d
        arc.color = Color.parseColor("#EDF1F7")
        c.drawArc(rect, 0f, 360f, false, arc)
        slices.forEachIndexed { i, s ->
            arc.color = donutColor(s.colorIndex)
            arc.strokeWidth = (if (i == selected) 52f else 44f) * d
            val gap = if (s.sweep > 3.0) 0.8f else 0f
            c.drawArc(rect, (s.start + gap / 2).toFloat(), (s.sweep - gap).toFloat().coerceAtLeast(0.3f), false, arc)
        }
        t1.textSize = 20f * d
        t2.textSize = 13f * d
        c.drawText(centerTitle, cx, cy + 2f * d, t1)
        c.drawText(centerSub, cx, cy + 22f * d, t2)
    }

    override fun performClick(): Boolean = super.performClick()

    override fun onTouchEvent(e: MotionEvent): Boolean {
        if (e.action != MotionEvent.ACTION_UP) return e.action == MotionEvent.ACTION_DOWN
        val (cx, cy, r) = geom()
        val dx = e.x - cx
        val dy = e.y - cy
        val dist = Math.hypot(dx.toDouble(), dy.toDouble())
        val half = 30f * resources.displayMetrics.density
        if (dist < r - half || dist > r + half) return true
        var ang = Math.toDegrees(Math.atan2(dy.toDouble(), dx.toDouble()))
        if (ang < -90.0) ang += 360.0
        val i = slices.indexOfFirst { ang >= it.start && ang < it.start + it.sweep }
        performClick()
        if (i >= 0) {
            selected = i
            invalidate()
            onSelect?.invoke(i)
        }
        return true
    }
}
