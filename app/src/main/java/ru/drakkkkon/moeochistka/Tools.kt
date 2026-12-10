package ru.drakkkkon.moeochistka

import android.Manifest
import android.app.AlertDialog
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.Color
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.Settings
import android.text.TextUtils
import android.view.Gravity
import android.view.View
import android.widget.LinearLayout
import android.widget.TextView
import android.widget.Toast
import java.io.File

/** Вкладка «Ещё»: корзина приложения, редкие приложения, рост папок, сжатие фото, расписание. */
class Tools(private val a: MainActivity) {
    var sub: String? = null

    private var apps: List<AppsInfo.App>? = null
    private var appsLoading = false
    private var growth: Growth.Report? = null
    private var growthLoading = false
    private var cands: List<File>? = null
    private var candsLoading = false
    private val cSel = HashSet<String>()
    private var cBusy = false
    private var cForever = false

    fun invalidate() {
        apps = null
        cands = null
    }

    fun render(content: LinearLayout) {
        if (sub != null) {
            val back = a.tv("‹ Ещё", 15f, BLUE_DARK, true)
            back.setPadding(0, a.dp(4), a.dp(16), a.dp(12))
            back.setOnClickListener {
                sub = null
                a.render()
            }
            content.addView(back, a.lp(WRAP, WRAP))
        }
        when (sub) {
            "trash" -> trash(content)
            "apps" -> appsScreen(content)
            "growth" -> growthScreen(content)
            "compress" -> compress(content)
            "schedule" -> schedule(content)
            else -> menu(content)
        }
    }

    private fun title(content: LinearLayout, t: String, hint: String) {
        content.addView(a.tv(t, 22f, INK, true), a.lp(WRAP, WRAP, 0, 4))
        content.addView(a.tv(hint, 13f, MUTED), a.lp(MATCH, WRAP, 0, 14))
    }

    private fun notice(content: LinearLayout, t: String, hint: String) {
        val c = a.whiteCard()
        c.setPadding(a.dp(20), a.dp(20), a.dp(20), a.dp(20))
        c.addView(a.tv(t, 16f, INK, true))
        if (hint.isNotEmpty()) c.addView(a.tv(hint, 14f, MUTED), a.lp(MATCH, WRAP, 4))
        content.addView(c, a.lp(MATCH, WRAP, 0, 12))
    }

    private fun smallButton(t: String, onClick: () -> Unit): TextView {
        val b = a.tv(t, 13f, BLUE_DARK, true)
        b.gravity = Gravity.CENTER
        b.background = a.shape(PILL, 15)
        b.setPadding(a.dp(14), a.dp(7), a.dp(14), a.dp(7))
        b.setOnClickListener { onClick() }
        return b
    }

    // ---------- меню ----------

    private fun menu(content: LinearLayout) {
        title(content, "Ещё", "Дополнительные инструменты. Всё работает на устройстве.")
        val items = listOf(
            Triple("trash", "Корзина приложения", "Удалённые файлы хранятся 30 дней и возвращаются на место"),
            Triple("apps", "Редко используемые приложения", "Что давно не запускали и сколько оно занимает"),
            Triple("growth", "Что занимает всё больше места", "Рост папок с прошлой проверки"),
            Triple("compress", "Сжатие фото", "Пережать тяжёлые JPEG без заметной потери качества"),
            Triple("schedule", "Проверка по расписанию и виджет", "Раз в неделю уведомление, ничего не удаляется само")
        )
        for ((id, t, h) in items) {
            val c = a.whiteCard()
            c.setPadding(a.dp(18), a.dp(16), a.dp(18), a.dp(16))
            c.addView(a.tv(t, 16f, INK, true))
            c.addView(a.tv(h, 13f, MUTED), a.lp(MATCH, WRAP, 2))
            c.setOnClickListener {
                sub = id
                a.render()
                a.scrollTop()
            }
            content.addView(c, a.lp(MATCH, WRAP, 0, 12))
        }
        val vols = a.storageInfo()?.extra.orEmpty()
        if (vols.isNotEmpty()) {
            val c = a.whiteCard()
            c.setPadding(a.dp(18), a.dp(14), a.dp(18), a.dp(14))
            c.addView(a.tv("Внешние носители", 16f, INK, true))
            for (v in vols) c.addView(a.tv("${v.name}: свободно ${fmt(v.free)} из ${fmt(v.total)}. Проверяется вместе с памятью.", 13f, MUTED), a.lp(MATCH, WRAP, 4))
            content.addView(c, a.lp(MATCH, WRAP, 0, 12))
        }
    }

    // ---------- корзина ----------

    private fun trash(content: LinearLayout) {
        val list = Trash.list(a)
        title(content, "Корзина приложения", "Файлы хранятся 30 дней, потом удаляются сами. Место освобождается после очистки корзины.")
        if (list.isEmpty()) {
            notice(content, "Корзина пуста", "")
            return
        }
        val total = list.sumOf { it.size }
        content.addView(a.primaryButton("Очистить корзину · ${fmt(total)}", BLUE, Color.WHITE) {
            AlertDialog.Builder(a)
                .setTitle("Очистить корзину?")
                .setMessage("Файлов: ${list.size}, всего ${fmt(total)}. Восстановить их потом будет нельзя.")
                .setPositiveButton("Очистить") { _, _ ->
                    Thread {
                        val freed = Trash.emptyAll(a)
                        a.runOnUiThread {
                            Toast.makeText(a, "Освобождено: ${fmt(freed)}", Toast.LENGTH_LONG).show()
                            a.refreshStorage()
                            a.render()
                        }
                    }.start()
                }
                .setNegativeButton("Отмена", null)
                .show()
        }, a.lp(MATCH, a.dp(52), 0, 14))
        for (e in list.take(100)) {
            val c = a.whiteCard()
            c.setPadding(a.dp(16), a.dp(12), a.dp(16), a.dp(12))
            val name = a.tv(File(e.orig).name, 15f, INK, true)
            name.maxLines = 1
            name.ellipsize = TextUtils.TruncateAt.MIDDLE
            c.addView(name)
            val where = a.tv(File(e.orig).parent ?: "", 12f, MUTED)
            where.maxLines = 1
            where.ellipsize = TextUtils.TruncateAt.MIDDLE
            c.addView(where)
            c.addView(a.tv("${fmt(e.size)} · удалится через ${e.daysLeft} дн.", 12f, MUTED), a.lp(MATCH, WRAP, 2, 8))
            val row = LinearLayout(a)
            row.addView(smallButton("Вернуть") {
                Thread {
                    val r = Trash.restore(a, e)
                    a.runOnUiThread {
                        Toast.makeText(a, if (r != null) "Возвращено: ${File(r).name}" else "Не удалось вернуть файл", Toast.LENGTH_LONG).show()
                        a.render()
                    }
                }.start()
            })
            val sp = View(a)
            row.addView(sp, LinearLayout.LayoutParams(a.dp(10), 1))
            row.addView(smallButton("Удалить навсегда") {
                Thread {
                    Trash.deleteForever(e)
                    a.runOnUiThread {
                        a.refreshStorage()
                        a.render()
                    }
                }.start()
            })
            c.addView(row)
            content.addView(c, a.lp(MATCH, WRAP, 0, 10))
        }
        if (list.size > 100) content.addView(a.tv("И ещё ${list.size - 100} шт.", 13f, MUTED))
    }

    // ---------- приложения ----------

    private fun appsScreen(content: LinearLayout) {
        title(content, "Редко используемые приложения", "Только установленные вами. Сверху те, что дольше всего не запускались. Удаляет система после вашего подтверждения.")
        if (!AppsInfo.hasUsageAccess(a)) {
            val c = a.whiteCard()
            c.setPadding(a.dp(18), a.dp(16), a.dp(18), a.dp(16))
            c.addView(a.tv("Нужен доступ к статистике использования", 15f, INK, true))
            c.addView(a.tv("Без него неизвестно, когда приложения запускались. Разрешение даётся в системных настройках, данные не уходят с телефона.", 13f, MUTED), a.lp(MATCH, WRAP, 4, 10))
            c.addView(a.primaryButton("Открыть настройки", BLUE, Color.WHITE) {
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
            if (!appsLoading) {
                appsLoading = true
                Thread {
                    val r = try {
                        AppsInfo.load(a)
                    } catch (e: Exception) {
                        emptyList()
                    }
                    a.runOnUiThread {
                        apps = r
                        appsLoading = false
                        a.render()
                    }
                }.start()
            }
            notice(content, "Загрузка…", "")
            return
        }
        val now = System.currentTimeMillis()
        for (app in list.take(80)) {
            val c = a.whiteCard()
            c.setPadding(a.dp(16), a.dp(12), a.dp(16), a.dp(12))
            val row = LinearLayout(a)
            row.gravity = Gravity.CENTER_VERTICAL
            val col = LinearLayout(a)
            col.orientation = LinearLayout.VERTICAL
            col.addView(a.tv(app.label, 15f, INK, true))
            val used = if (app.lastUsed == 0L) "не запускалось за год или нет данных" else "запускалось ${(now - app.lastUsed) / 86_400_000L} дн. назад"
            col.addView(a.tv("${fmt(app.size)} · $used", 12f, MUTED))
            row.addView(col, LinearLayout.LayoutParams(0, WRAP, 1f))
            row.addView(smallButton("Удалить") {
                try {
                    a.startActivity(Intent(Intent.ACTION_DELETE, Uri.parse("package:${app.pkg}")))
                } catch (e: Exception) {
                    Toast.makeText(a, "Не удалось открыть удаление", Toast.LENGTH_SHORT).show()
                }
            })
            c.addView(row)
            content.addView(c, a.lp(MATCH, WRAP, 0, 8))
        }
        if (list.isEmpty()) notice(content, "Приложений не найдено", "")
        else content.addView(a.tv("Размер — это файлы самого приложения; данные и кэш не учтены.", 12f, MUTED), a.lp(MATCH, WRAP, 4))
    }

    // ---------- рост папок ----------

    private fun growthScreen(content: LinearLayout) {
        title(content, "Что занимает всё больше места", "Размеры папок сравниваются с прошлым снимком. Снимок делается, когда вы открываете этот экран, и раз в неделю по расписанию.")
        val g = growth
        if (g == null) {
            if (!growthLoading) {
                growthLoading = true
                Thread {
                    val now = try {
                        Growth.measure()
                    } catch (e: Exception) {
                        emptyMap()
                    }
                    val rep = Growth.report(a, now)
                    Growth.save(a, now)
                    a.runOnUiThread {
                        growth = rep
                        growthLoading = false
                        a.render()
                    }
                }.start()
            }
            notice(content, "Измеряем папки…", "Это может занять до минуты")
            return
        }
        val bt = g.baselineTime
        if (bt == null) {
            notice(content, "Первый снимок сохранён", "Сравнение появится через сутки и больше. Пока показаны самые большие папки.")
        } else {
            val days = Math.max(1L, (System.currentTimeMillis() - bt) / 86_400_000L)
            content.addView(a.tv("Рост за последние $days дн.", 13f, MUTED), a.lp(MATCH, WRAP, 0, 8))
        }
        val c = a.whiteCard()
        c.setPadding(a.dp(16), a.dp(8), a.dp(16), a.dp(8))
        for (r in g.rows.take(25)) {
            val row = LinearLayout(a)
            row.gravity = Gravity.CENTER_VERTICAL
            row.setPadding(0, a.dp(8), 0, a.dp(8))
            val n = a.tv(r.name, 13f, INK)
            n.maxLines = 2
            n.ellipsize = TextUtils.TruncateAt.MIDDLE
            row.addView(n, LinearLayout.LayoutParams(0, WRAP, 1f))
            val txt = if (bt != null && r.delta != 0L) "${if (r.delta > 0) "+" else "−"}${fmt(Math.abs(r.delta))} · ${fmt(r.size)}" else fmt(r.size)
            val col = if (bt != null && r.delta > 0) Color.parseColor("#C2410C") else MUTED
            row.addView(a.tv(txt, 13f, col, true))
            c.addView(row)
        }
        content.addView(c, a.lp(MATCH, WRAP, 0, 8))
        content.addView(smallButton("Измерить заново") {
            growth = null
            a.render()
        })
    }

    // ---------- сжатие фото ----------

    private fun compress(content: LinearLayout) {
        title(content, "Сжатие фото", "Только JPEG от 3 МБ в DCIM и Pictures. Размер до 2560 пикселей по длинной стороне, качество 82. Дата и основные метаданные сохраняются. Видео не сжимаются.")
        val list = cands
        if (list == null) {
            if (!candsLoading) {
                candsLoading = true
                Thread {
                    val r = ArrayList<File>()
                    try {
                        val root = Environment.getExternalStorageDirectory()
                        for (n in listOf("DCIM", "Pictures")) collect(File(root, n), 0, r)
                    } catch (e: Exception) {
                    }
                    r.sortByDescending { it.length() }
                    a.runOnUiThread {
                        cands = r.take(100)
                        candsLoading = false
                        a.render()
                    }
                }.start()
            }
            notice(content, "Поиск фото…", "")
            return
        }
        if (list.isEmpty()) {
            notice(content, "Тяжёлых JPEG не найдено", "")
            return
        }
        val chosen = list.filter { cSel.contains(it.path) }
        val total = chosen.sumOf { it.length() }
        val flag = a.checkBox(cForever) {
            cForever = !cForever
            a.render()
        }
        val frow = LinearLayout(a)
        frow.gravity = Gravity.CENTER_VERTICAL
        frow.addView(flag, LinearLayout.LayoutParams(a.dp(48), a.dp(48)))
        frow.addView(a.tv("Сразу удалять оригиналы (иначе они лежат в корзине 30 дней)", 13f, INK), LinearLayout.LayoutParams(0, WRAP, 1f))
        content.addView(frow, a.lp(MATCH, WRAP, 0, 8))
        if (cBusy) {
            notice(content, "Сжатие…", "Не закрывайте приложение")
        } else {
            content.addView(
                a.primaryButton(if (chosen.isEmpty()) "Отметьте фото" else "Сжать выбранное · ${chosen.size} шт., ${fmt(total)}", BLUE, Color.WHITE) {
                    if (chosen.isEmpty()) return@primaryButton
                    cBusy = true
                    a.render()
                    val todo = ArrayList(chosen)
                    val forever = cForever
                    Thread {
                        var saved = 0L
                        var ok = 0
                        for (f in todo) {
                            val s = Photos.compress(a, f, forever)
                            if (s > 0) {
                                saved += s
                                ok++
                            }
                        }
                        a.runOnUiThread {
                            cBusy = false
                            cSel.clear()
                            cands = null
                            a.refreshStorage()
                            Toast.makeText(a, "Сжато: $ok, сэкономлено ${fmt(saved)}", Toast.LENGTH_LONG).show()
                            a.render()
                        }
                    }.start()
                }, a.lp(MATCH, a.dp(50), 0, 12)
            )
        }
        for (f in list) {
            val c = a.whiteCard()
            c.setPadding(a.dp(8), a.dp(4), a.dp(16), a.dp(4))
            val row = LinearLayout(a)
            row.gravity = Gravity.CENTER_VERTICAL
            val sel = cSel.contains(f.path)
            row.addView(a.checkBox(sel) {
                if (sel) cSel.remove(f.path) else cSel.add(f.path)
                a.render()
            }, LinearLayout.LayoutParams(a.dp(48), a.dp(48)))
            val n = a.tv(f.path.removePrefix(Environment.getExternalStorageDirectory().path + "/"), 13f, INK)
            n.maxLines = 2
            n.ellipsize = TextUtils.TruncateAt.MIDDLE
            row.addView(n, LinearLayout.LayoutParams(0, WRAP, 1f))
            row.addView(a.tv(fmt(f.length()), 13f, MUTED))
            c.addView(row)
            content.addView(c, a.lp(MATCH, WRAP, 0, 6))
        }
    }

    private fun collect(d: File, depth: Int, out: MutableList<File>) {
        if (depth > 8) return
        val list = d.listFiles() ?: return
        for (f in list) {
            if (f.name.startsWith(".") || Scanner.isLink(f)) continue
            if (f.isDirectory) collect(f, depth + 1, out)
            else if (f.length() >= 3_000_000L) {
                val e = f.name.substringAfterLast('.', "").lowercase()
                if (e == "jpg" || e == "jpeg") out.add(f)
            }
        }
    }

    // ---------- расписание и виджет ----------

    private fun schedule(content: LinearLayout) {
        title(content, "Проверка по расписанию", "Раз в неделю приложение само проверяет память и, если можно освободить много места, присылает уведомление. Ничего не удаляется без вас.")
        val on = Schedule.enabled(a)
        val c = a.whiteCard()
        c.setPadding(a.dp(18), a.dp(16), a.dp(18), a.dp(16))
        c.addView(a.tv(if (on) "Включено" else "Выключено", 16f, INK, true))
        c.addView(a.tv("Корзина приложения при этом тоже очищается от файлов старше 30 дней.", 13f, MUTED), a.lp(MATCH, WRAP, 4, 12))
        c.addView(a.primaryButton(if (on) "Выключить" else "Включить", if (on) PILL else BLUE, if (on) BLUE_DARK else Color.WHITE) {
            if (!on && Build.VERSION.SDK_INT >= 33 &&
                a.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
            ) {
                a.requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), 2)
            }
            try {
                Schedule.set(a, !on)
            } catch (e: Exception) {
                Toast.makeText(a, "Не удалось изменить расписание", Toast.LENGTH_SHORT).show()
            }
            a.render()
        }, a.lp(MATCH, a.dp(48)))
        content.addView(c, a.lp(MATCH, WRAP, 0, 12))
        notice(content, "Виджет «Кольцо»", "Долгое нажатие на рабочем столе → Виджеты → «Моя очистка»: кольцо занятого места, по нажатию открывается приложение.")
    }
}
