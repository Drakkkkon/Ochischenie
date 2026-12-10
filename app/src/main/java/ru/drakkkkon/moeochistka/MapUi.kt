package ru.drakkkkon.moeochistka

import android.graphics.Color
import android.os.Environment
import android.text.TextUtils
import android.view.Gravity
import android.widget.LinearLayout
import android.widget.TextView
import java.io.File

/** Экран «Карта памяти»: круговая диаграмма папки и подробный список под ней. */
class MapUi(private val a: MainActivity) {
    private val root: File = Environment.getExternalStorageDirectory()
    private var dir: File = root
    private var items: List<SliceItem>? = null
    private var loading = false
    private var selected = -1
    private var gen = 0

    fun invalidate() {
        items = null
    }

    private fun load() {
        loading = true
        val my = ++gen
        val d = dir
        Thread {
            val list = ArrayList<SliceItem>()
            try {
                for (f in d.listFiles().orEmpty()) {
                    if (Scanner.isLink(f)) continue
                    val size = if (f.isDirectory) Scanner.dirSize(f, 0) else f.length()
                    if (size > 0) list.add(SliceItem(f.name, size, f.isDirectory, f.absolutePath))
                }
                if (d == root) {
                    val st = a.storageInfo() ?: Scanner.storage(a, false)
                    val rest = st.used - list.sumOf { it.size }
                    if (rest > 50_000_000L) list.add(SliceItem("Система и данные приложений", rest, false, null))
                }
            } catch (e: Exception) {
            }
            a.runOnUiThread {
                if (my == gen) {
                    items = list
                    loading = false
                    selected = -1
                    a.render()
                }
            }
        }.start()
    }

    fun render(content: LinearLayout) {
        content.addView(a.tv("Карта памяти", 22f, INK, true), a.lp(WRAP, WRAP, 0, 4))
        content.addView(a.tv("Что занимает место в папке. Нажмите на часть кольца или на строку ниже. Здесь ничего не удаляется: для удаления есть вкладки «Мусор», «Дубликаты» и «Большие».", 13f, MUTED), a.lp(MATCH, WRAP, 0, 12))
        val list = items
        if (list == null) {
            if (!loading) load()
            val c = a.whiteCard()
            c.setPadding(a.dp(20), a.dp(20), a.dp(20), a.dp(20))
            c.addView(a.tv("Измеряем папку…", 16f, INK, true))
            c.addView(a.tv("Это может занять до минуты", 13f, MUTED), a.lp(MATCH, WRAP, 4))
            content.addView(c, a.lp(MATCH, WRAP, 0, 12))
            return
        }
        val rel = if (dir == root) "Внутренняя память" else dir.relativeTo(root).path
        val crumb = a.tv(rel, 14f, INK, true)
        crumb.ellipsize = TextUtils.TruncateAt.MIDDLE
        crumb.maxLines = 2
        content.addView(crumb, a.lp(MATCH, WRAP, 0, 6))
        if (dir != root) {
            val up = a.tv("‹ Вверх", 14f, BLUE_DARK, true)
            up.setPadding(0, a.dp(2), a.dp(16), a.dp(10))
            up.setOnClickListener {
                dir = dir.parentFile ?: root
                items = null
                a.render()
            }
            content.addView(up, a.lp(WRAP, WRAP))
        }
        val slices = Donut.build(list, 10)
        if (slices.isEmpty()) {
            val c = a.whiteCard()
            c.setPadding(a.dp(20), a.dp(20), a.dp(20), a.dp(20))
            c.addView(a.tv("Папка пуста", 16f, INK, true))
            content.addView(c, a.lp(MATCH, WRAP, 0, 12))
            return
        }
        val total = list.sumOf { it.size }
        val card = a.whiteCard()
        card.setPadding(a.dp(12), a.dp(12), a.dp(12), a.dp(12))
        val dv = DonutView(a)
        dv.slices = slices
        dv.centerTitle = fmt(total)
        dv.centerSub = "всего"
        val detail = a.tv("Нажмите на часть кольца", 13f, MUTED)
        dv.onSelect = { i ->
            val s = slices[i]
            dv.centerTitle = fmt(s.size)
            dv.centerSub = "${Math.round(s.fraction * 100)}%"
            selected = i
            detail.text = s.label + ": " + fmt(s.size) + ", " + Math.round(s.fraction * 100) + "% этой папки"
            dv.invalidate()
        }
        card.addView(dv, a.lp(MATCH, WRAP))
        detail.gravity = Gravity.CENTER
        card.addView(detail, a.lp(MATCH, WRAP, 4))
        content.addView(card, a.lp(MATCH, WRAP, 0, 12))

        for ((i, s) in slices.withIndex()) {
            val c = a.whiteCard()
            c.setPadding(a.dp(14), a.dp(12), a.dp(14), a.dp(12))
            val head = LinearLayout(a)
            head.gravity = Gravity.CENTER_VERTICAL
            val sw = android.view.View(a)
            sw.background = a.shape(donutColor(s.colorIndex), 4)
            head.addView(sw, LinearLayout.LayoutParams(a.dp(14), a.dp(14)).also { it.rightMargin = a.dp(10) })
            val name = a.tv(
                (if (s.item == null) "" else if (s.item.isDir) "Папка · " else "Файл · ") + s.label, 15f, INK, true,
            )
            name.maxLines = 2
            name.ellipsize = TextUtils.TruncateAt.MIDDLE
            head.addView(name, LinearLayout.LayoutParams(0, WRAP, 1f))
            head.addView(a.tv(fmt(s.size), 14f, INK, true))
            c.addView(head)
            val hint = when {
                s.item == null -> "Все остальные элементы этой папки, каждый меньше предыдущих."
                s.item.path == null -> "Системные файлы, приложения и закрытые для просмотра данные. Их нельзя открыть и удалить отсюда."
                else -> FolderHints.describe(s.item.name, s.item.isDir)
            }
            c.addView(a.tv(hint, 12f, MUTED), a.lp(MATCH, WRAP, 4))
            c.addView(a.tv("${Math.round(s.fraction * 100)}% папки", 12f, MUTED), a.lp(MATCH, WRAP, 2))
            val si = s.item
            if (si != null && si.isDir && si.path != null) {
                val go = a.tv("Внутрь", 13f, BLUE_DARK, true)
                go.gravity = Gravity.CENTER
                go.background = a.shape(PILL, 15)
                go.setPadding(a.dp(14), a.dp(7), a.dp(14), a.dp(7))
                go.setOnClickListener {
                    dir = File(si.path)
                    items = null
                    a.render()
                    a.scrollTop()
                }
                c.addView(go, a.lp(WRAP, WRAP, 8))
            }
            content.addView(c, a.lp(MATCH, WRAP, 0, 8))
        }
        content.addView(a.tv("Размеры считаются по файлам, доступным приложению. Android/data и Android/obb на новых версиях закрыты системой, поэтому могут быть занижены.", 12f, MUTED), a.lp(MATCH, WRAP, 4))
    }
}
