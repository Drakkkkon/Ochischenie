package ru.drakkkkon.moeochistka

import android.app.AlertDialog
import android.content.Intent
import android.net.Uri
import android.provider.Settings
import android.text.Editable
import android.text.TextUtils
import android.text.TextWatcher
import android.view.Gravity
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.Toast

/** Экран «Приложения»: поиск, реальный размер, удаление только с вашего согласия. Системные приложения не показываются. */
class AppsUi(private val a: MainActivity) {
    private var apps: List<AppsInfo.App>? = null
    private var loading = false
    private var query = ""
    private var sort = 0 // 0 размер, 1 давность, 2 имя

    fun invalidate() {
        apps = null
    }

    private fun small(t: String, active: Boolean = false, click: () -> Unit): android.widget.TextView {
        val b = a.tv(t, 13f, if (active) android.graphics.Color.WHITE else BLUE_DARK, true)
        b.gravity = Gravity.CENTER
        b.background = a.shape(if (active) BLUE else PILL, 15)
        b.setPadding(a.dp(14), a.dp(7), a.dp(14), a.dp(7))
        b.setOnClickListener { click() }
        return b
    }

    fun render(content: LinearLayout) {
        content.addView(a.tv("Приложения", 22f, INK, true), a.lp(WRAP, WRAP, 0, 4))
        content.addView(
            a.tv("Только установленные вами. Показан реальный размер: программа и её данные (кэш входит). Удаляет сама система, после вашего подтверждения. Системные приложения не показываются.", 13f, MUTED),
            a.lp(MATCH, WRAP, 0, 12),
        )
        if (!AppsInfo.hasUsageAccess(a)) {
            val c = a.whiteCard()
            c.setPadding(a.dp(18), a.dp(16), a.dp(18), a.dp(16))
            c.addView(a.tv("Нужен доступ к статистике использования", 15f, INK, true))
            c.addView(a.tv("Без него неизвестны реальные размеры данных и время последнего запуска. Разрешение даётся в системных настройках, данные не уходят с телефона.", 13f, MUTED), a.lp(MATCH, WRAP, 4, 10))
            c.addView(a.primaryButton("Открыть настройки", BLUE, android.graphics.Color.WHITE) {
                try {
                    a.startActivity(Intent(Settings.ACTION_USAGE_ACCESS_SETTINGS))
                } catch (e: Exception) {
                    Toast.makeText(a, "Не удалось открыть настройки", Toast.LENGTH_SHORT).show()
                }
            }, a.lp(MATCH, a.dp(46)))
            content.addView(c, a.lp(MATCH, WRAP, 0, 12))
        }
        val list = apps
        if (list == null) {
            if (!loading) {
                loading = true
                Thread {
                    val r = try {
                        AppsInfo.load(a)
                    } catch (e: Exception) {
                        emptyList()
                    }
                    a.runOnUiThread {
                        apps = r
                        loading = false
                        a.render()
                    }
                }.start()
            }
            val c = a.whiteCard()
            c.setPadding(a.dp(20), a.dp(20), a.dp(20), a.dp(20))
            c.addView(a.tv("Загрузка…", 16f, INK, true))
            content.addView(c, a.lp(MATCH, WRAP, 0, 12))
            return
        }
        val box = EditText(a)
        box.hint = "Поиск по названию"
        box.setSingleLine()
        box.setText(query)
        box.textSize = 15f
        box.setPadding(a.dp(14), a.dp(10), a.dp(14), a.dp(10))
        box.background = a.shape(android.graphics.Color.WHITE, 14)
        box.contentDescription = "Поиск по приложениям"
        content.addView(box, a.lp(MATCH, WRAP, 0, 8))
        val bar = LinearLayout(a)
        for ((i, t) in listOf("По размеру", "По давности", "По имени").withIndex()) {
            bar.addView(small(t, sort == i) {
                sort = i
                a.render()
            }, a.lp(WRAP, WRAP).also { it.rightMargin = a.dp(8) })
        }
        content.addView(bar, a.lp(MATCH, WRAP, 0, 10))
        val holder = LinearLayout(a)
        holder.orientation = LinearLayout.VERTICAL
        content.addView(holder, a.lp(MATCH, WRAP))
        fill(holder, list)
        box.addTextChangedListener(object : TextWatcher {
            override fun beforeTextChanged(s: CharSequence?, st: Int, c: Int, af: Int) {}
            override fun onTextChanged(s: CharSequence?, st: Int, b: Int, c: Int) {}
            override fun afterTextChanged(s: Editable?) {
                query = s?.toString()?.trim().orEmpty()
                fill(holder, list)
            }
        })
        val exact = list.any { it.exact }
        content.addView(
            a.tv(
                if (exact) "Размеры даёт система: программа + данные + кэш. Личные файлы в общих папках сюда не входят." else "Без доступа к статистике показан только размер файлов самой программы, данные не учтены.",
                12f, MUTED,
            ),
            a.lp(MATCH, WRAP, 4),
        )
    }

    private fun fill(holder: LinearLayout, all: List<AppsInfo.App>) {
        holder.removeAllViews()
        val q = query.lowercase()
        var list = all.filter { q.isEmpty() || it.label.lowercase().contains(q) || it.pkg.lowercase().contains(q) }
        list = when (sort) {
            1 -> list.sortedWith(compareBy<AppsInfo.App> { it.lastUsed }.thenByDescending { it.size })
            2 -> list.sortedBy { it.label.lowercase() }
            else -> list.sortedByDescending { it.size }
        }
        val total = list.sumOf { it.size }
        holder.addView(a.tv("Найдено: ${list.size}, вместе ${fmt(total)}", 13f, MUTED), a.lp(MATCH, WRAP, 0, 8))
        val now = System.currentTimeMillis()
        for (app in list.take(100)) {
            val c = a.whiteCard()
            c.setPadding(a.dp(16), a.dp(12), a.dp(16), a.dp(12))
            val row = LinearLayout(a)
            row.gravity = Gravity.CENTER_VERTICAL
            val col = LinearLayout(a)
            col.orientation = LinearLayout.VERTICAL
            val name = a.tv(app.label, 15f, INK, true)
            name.maxLines = 1
            name.ellipsize = TextUtils.TruncateAt.END
            col.addView(name)
            val used = if (app.lastUsed == 0L) "не запускалось за год или нет данных" else "запускалось ${(now - app.lastUsed) / 86_400_000L} дн. назад"
            val sizes = if (app.exact) "${fmt(app.size)} (программа ${fmt(app.appBytes)}, данные ${fmt(app.dataBytes)}, из них кэш ${fmt(app.cacheBytes)})" else "≈${fmt(app.size)} (только программа)"
            col.addView(a.tv(sizes, 12f, MUTED))
            col.addView(a.tv(used, 12f, MUTED))
            row.addView(col, LinearLayout.LayoutParams(0, WRAP, 1f))
            row.addView(small("Удалить") { confirm(app) })
            c.addView(row)
            holder.addView(c, a.lp(MATCH, WRAP, 0, 8))
        }
        if (list.isEmpty()) holder.addView(a.tv("Ничего не найдено", 14f, MUTED), a.lp(MATCH, WRAP, 8))
        if (list.size > 100) holder.addView(a.tv("Показаны первые 100. Уточните поиск.", 12f, MUTED), a.lp(MATCH, WRAP, 4))
    }

    private fun confirm(app: AppsInfo.App) {
        AlertDialog.Builder(a)
            .setTitle("Удалить «${app.label}»?")
            .setMessage("Освободится около ${fmt(app.size)}. Данные этого приложения на устройстве тоже будут удалены. Дальше система попросит подтверждение ещё раз.")
            .setNegativeButton("Нет", null)
            .setPositiveButton("Продолжить") { _, _ ->
                try {
                    a.startActivity(Intent(Intent.ACTION_DELETE, Uri.parse("package:${app.pkg}")))
                } catch (e: Exception) {
                    Toast.makeText(a, "Не удалось открыть удаление", Toast.LENGTH_SHORT).show()
                }
            }
            .show()
    }
}
