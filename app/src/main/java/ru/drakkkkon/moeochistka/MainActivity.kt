package ru.drakkkkon.moeochistka

import android.Manifest
import android.app.Activity
import android.app.AlertDialog
import android.content.Intent
import android.content.pm.PackageManager
import android.content.res.ColorStateList
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Environment
import android.provider.Settings
import android.text.TextUtils
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.CheckBox
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast
import java.util.Locale

internal val BG = Color.parseColor("#F3F6FB")
internal val INK = Color.parseColor("#14213D")
internal val MUTED = Color.parseColor("#5B6678")
internal val BLUE = Color.parseColor("#1F6FEB")
internal val BLUE_DARK = Color.parseColor("#1257C4")
internal val LINE = Color.parseColor("#EDF1F7")
internal val PILL = Color.parseColor("#DDE9FD")
internal const val MATCH = ViewGroup.LayoutParams.MATCH_PARENT
internal const val WRAP = ViewGroup.LayoutParams.WRAP_CONTENT

fun fmt(b: Long): String {
    val ru = Locale.forLanguageTag("ru")
    return when {
        b >= 1_000_000_000L -> String.format(ru, "%.1f ГБ", b / 1e9)
        b >= 1_000_000L -> String.format(ru, "%d МБ", Math.round(b / 1e6))
        b >= 1_000L -> String.format(ru, "%d КБ", Math.round(b / 1e3))
        else -> "$b Б"
    }
}

class MainActivity : Activity() {
    private class Tab(val box: LinearLayout, val pill: FrameLayout, val icon: ImageView, val label: TextView)

    private var tab = 0
    private var storage: Scanner.Storage? = null
    private var groups: List<Scanner.Group> = emptyList()
    private var scanned = false
    private var scanning = false
    private var ringShown = false
    private val selected = HashSet<String>()
    private val expanded = HashSet<String>()
    private var scanLabel: TextView? = null
    private var update: Updater.Info? = null
    private var downloading = false
    private var updLabel: TextView? = null
    private var checked = false
    private val tools = Tools(this)

    private lateinit var scroll: ScrollView
    private lateinit var content: LinearLayout
    private lateinit var bar: FrameLayout
    private lateinit var barBtn: TextView
    private val tabs = ArrayList<Tab>()

    internal fun scrollTop() = scroll.scrollTo(0, 0)
    internal fun storageInfo(): Scanner.Storage? = storage
    internal fun refreshStorage() {
        try {
            storage = Scanner.storage(this, true)
        } catch (e: Exception) {
        }
    }

    internal fun dp(v: Int): Int = Math.round(v * resources.displayMetrics.density)

    internal fun tv(t: String, sp: Float, color: Int, bold: Boolean = false): TextView {
        val v = TextView(this)
        v.text = t
        v.textSize = sp
        v.setTextColor(color)
        if (bold) v.typeface = Typeface.DEFAULT_BOLD
        return v
    }

    internal fun shape(color: Int, radiusDp: Int): GradientDrawable {
        val d = GradientDrawable()
        d.setColor(color)
        d.cornerRadius = dp(radiusDp).toFloat()
        return d
    }

    internal fun lp(w: Int, h: Int, top: Int = 0, bottom: Int = 0): LinearLayout.LayoutParams {
        val p = LinearLayout.LayoutParams(w, h)
        p.topMargin = dp(top)
        p.bottomMargin = dp(bottom)
        return p
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        window.statusBarColor = BG
        window.navigationBarColor = Color.WHITE
        window.decorView.systemUiVisibility =
            View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR or View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR
        buildShell()
    }

    override fun onResume() {
        super.onResume()
        if (storage == null) storage = Scanner.storage(this, false)
        tools.invalidate()
        Thread { Trash.purgeExpired(this) }.start()
        if (hasAccess() && !scanned && !scanning) startScan() else render()
        if (!checked) {
            checked = true
            checkUpdate(false)
        }
    }

    private fun versionName(): String =
        try {
            packageManager.getPackageInfo(packageName, 0).versionName ?: "0"
        } catch (e: Exception) {
            "0"
        }

    private fun checkUpdate(manual: Boolean) {
        Thread {
            val info = try {
                Updater.check(versionName())
            } catch (e: Exception) {
                null
            }
            runOnUiThread {
                update = info
                if (manual) {
                    Toast.makeText(
                        this,
                        if (info != null) "Доступна версия ${info.version}" else "Установлена последняя версия",
                        Toast.LENGTH_SHORT
                    ).show()
                }
                render()
            }
        }.start()
    }

    private fun startDownload() {
        val info = update ?: return
        if (downloading) return
        if (!packageManager.canRequestPackageInstalls()) {
            Toast.makeText(this, "Разрешите установку из этого приложения и нажмите кнопку снова", Toast.LENGTH_LONG).show()
            startActivity(Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:$packageName")))
            return
        }
        downloading = true
        render()
        Thread {
            try {
                val f = Updater.download(this, info) { p -> runOnUiThread { updLabel?.text = "Загрузка: $p%" } }
                val err = Updater.verify(this, f)
                if (err != null) {
                    f.delete()
                    runOnUiThread { Toast.makeText(this, "Обновление отклонено: $err", Toast.LENGTH_LONG).show() }
                } else {
                    runOnUiThread { updLabel?.text = "Подтвердите установку в окне системы" }
                    Updater.install(this, f)
                }
            } catch (e: Exception) {
                val msg = if (e is SecurityException) "Обновление отклонено: ${e.message}" else "Не удалось скачать обновление"
                runOnUiThread { Toast.makeText(this, msg, Toast.LENGTH_LONG).show() }
            }
            runOnUiThread {
                downloading = false
                render()
            }
        }.start()
    }

    private fun updateCard(info: Updater.Info): View {
        val c = whiteCard()
        c.setPadding(dp(16), dp(14), dp(16), dp(14))
        c.addView(tv("Доступна версия ${info.version}", 16f, INK, true))
        if (downloading) {
            val l = tv("Загрузка…", 14f, MUTED)
            updLabel = l
            c.addView(l, lp(MATCH, WRAP, 4))
        } else {
            c.addView(tv("Скачаем APK, вам останется нажать «Установить»", 14f, MUTED), lp(MATCH, WRAP, 2, 10))
            c.addView(primaryButton("Скачать и установить", BLUE, Color.WHITE) { startDownload() }, lp(MATCH, dp(48)))
        }
        return c
    }

    private fun versionRow(): View {
        val t = tv("Версия ${versionName()} · Проверить обновления", 13f, BLUE_DARK)
        t.gravity = Gravity.CENTER
        t.setPadding(0, dp(16), 0, dp(8))
        t.setOnClickListener { checkUpdate(true) }
        return t
    }

    @Deprecated("Deprecated in Java")
    override fun onBackPressed() {
        if (tab == 4 && tools.sub != null) {
            tools.sub = null
            render()
        } else if (tab != 0) {
            tab = 0
            render()
        } else {
            super.onBackPressed()
        }
    }

    private fun hasAccess(): Boolean =
        if (Build.VERSION.SDK_INT >= 30) Environment.isExternalStorageManager()
        else checkSelfPermission(Manifest.permission.WRITE_EXTERNAL_STORAGE) == PackageManager.PERMISSION_GRANTED

    private fun requestAccess() {
        if (Build.VERSION.SDK_INT >= 30) {
            try {
                startActivity(
                    Intent(Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION, Uri.parse("package:$packageName"))
                )
            } catch (e: Exception) {
                startActivity(Intent(Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION))
            }
        } else {
            requestPermissions(
                arrayOf(Manifest.permission.READ_EXTERNAL_STORAGE, Manifest.permission.WRITE_EXTERNAL_STORAGE), 1
            )
        }
    }

    // ---------- каркас ----------

    private fun buildShell() {
        val root = LinearLayout(this)
        root.orientation = LinearLayout.VERTICAL
        root.setBackgroundColor(BG)

        val header = LinearLayout(this)
        header.gravity = Gravity.CENTER_VERTICAL
        header.setPadding(dp(20), dp(12), dp(20), dp(4))
        header.addView(tv("Память", 26f, INK, true), LinearLayout.LayoutParams(0, WRAP, 1f))
        val refresh = ImageView(this)
        refresh.setImageResource(R.drawable.ic_refresh)
        refresh.setColorFilter(INK)
        refresh.setPadding(dp(11), dp(11), dp(11), dp(11))
        refresh.background = shape(Color.WHITE, 22)
        refresh.contentDescription = "Обновить"
        refresh.setOnClickListener { if (hasAccess()) startScan() else requestAccess() }
        header.addView(refresh, LinearLayout.LayoutParams(dp(44), dp(44)))
        root.addView(header, LinearLayout.LayoutParams(MATCH, WRAP))

        scroll = ScrollView(this)
        content = LinearLayout(this)
        content.orientation = LinearLayout.VERTICAL
        content.setPadding(dp(20), dp(12), dp(20), dp(16))
        scroll.addView(content, FrameLayout.LayoutParams(MATCH, WRAP))
        root.addView(scroll, LinearLayout.LayoutParams(MATCH, 0, 1f))

        bar = FrameLayout(this)
        bar.setPadding(dp(20), dp(8), dp(20), dp(12))
        barBtn = tv("", 16f, Color.WHITE, true)
        barBtn.gravity = Gravity.CENTER
        barBtn.background = shape(BLUE, 26)
        barBtn.setOnClickListener { confirmDelete() }
        bar.addView(barBtn, FrameLayout.LayoutParams(MATCH, dp(52)))
        bar.visibility = View.GONE
        root.addView(bar, LinearLayout.LayoutParams(MATCH, WRAP))

        val nav = LinearLayout(this)
        nav.gravity = Gravity.CENTER
        val r = dp(24).toFloat()
        val navBg = GradientDrawable()
        navBg.setColor(Color.WHITE)
        navBg.cornerRadii = floatArrayOf(r, r, r, r, 0f, 0f, 0f, 0f)
        nav.background = navBg
        val names = listOf("Обзор", "Мусор", "Дубликаты", "Большие", "Ещё")
        val icons = listOf(R.drawable.ic_overview, R.drawable.ic_trash, R.drawable.ic_copy, R.drawable.ic_file, R.drawable.ic_more)
        for (i in names.indices) {
            val box = LinearLayout(this)
            box.orientation = LinearLayout.VERTICAL
            box.gravity = Gravity.CENTER
            val pill = FrameLayout(this)
            val icon = ImageView(this)
            icon.setImageResource(icons[i])
            pill.addView(icon, FrameLayout.LayoutParams(dp(20), dp(20), Gravity.CENTER))
            box.addView(pill, lp(dp(56), dp(30)))
            val label = tv(names[i], 12f, MUTED)
            box.addView(label, lp(WRAP, WRAP, 2))
            box.setOnClickListener {
                tab = i
                render()
                scroll.scrollTo(0, 0)
            }
            nav.addView(box, LinearLayout.LayoutParams(0, MATCH, 1f))
            tabs.add(Tab(box, pill, icon, label))
        }
        root.addView(nav, LinearLayout.LayoutParams(MATCH, dp(72)))
        setContentView(root)
    }

    private fun updateNav() {
        for (i in tabs.indices) {
            val t = tabs[i]
            val sel = i == tab
            t.pill.background = if (sel) shape(PILL, 15) else null
            val c = if (sel) BLUE_DARK else MUTED
            t.icon.setColorFilter(c)
            t.label.setTextColor(c)
            t.label.typeface = if (sel) Typeface.DEFAULT_BOLD else Typeface.DEFAULT
            t.box.contentDescription = t.label.text
        }
    }

    // ---------- сканирование ----------

    private fun startScan() {
        if (scanning) return
        scanning = true
        render()
        Thread {
            try {
                val st = Scanner.storage(this, true)
                val gs = Scanner.scan(this) { n ->
                    runOnUiThread { scanLabel?.text = "Просмотрено файлов: $n" }
                }
                runOnUiThread {
                    storage = st
                    groups = gs
                    selected.clear()
                    for (g in gs) if (g.safe) for (x in g.items) selected.add(x.file.path)
                    scanned = true
                    scanning = false
                    render()
                }
            } catch (e: Exception) {
                runOnUiThread {
                    scanning = false
                    Toast.makeText(this, "Не удалось выполнить сканирование", Toast.LENGTH_LONG).show()
                    render()
                }
            }
        }.start()
    }

    // ---------- отрисовка ----------

    internal fun render() {
        val y = scroll.scrollY
        content.removeAllViews()
        scanLabel = null
        when (tab) {
            0 -> renderOverview()
            1 -> renderReview(Scanner.KIND_JUNK, "Мусор")
            2 -> renderReview(Scanner.KIND_DUP, "Дубликаты")
            3 -> renderReview(Scanner.KIND_BIG, "Большие файлы")
            else -> tools.render(content)
        }
        updateNav()
        updateBar()
        scroll.post { scroll.scrollTo(0, y) }
    }

    internal fun whiteCard(): LinearLayout {
        val c = LinearLayout(this)
        c.orientation = LinearLayout.VERTICAL
        c.background = shape(Color.WHITE, 20)
        return c
    }

    private fun renderOverview() {
        updLabel = null
        val u = update
        if (u != null) content.addView(updateCard(u), lp(MATCH, WRAP, 0, 16))
        renderOverviewBody()
        content.addView(versionRow(), lp(MATCH, WRAP))
    }

    private fun renderOverviewBody() {
        val st = storage ?: return
        val ringBox = FrameLayout(this)
        val ring = RingView(this)
        val p = if (st.total > 0) st.used.toFloat() / st.total.toFloat() else 0f
        ring.contentDescription = "Занято ${Math.round(p * 100)} процентов памяти"
        ringBox.addView(ring, FrameLayout.LayoutParams(dp(224), dp(224), Gravity.CENTER))
        val center = LinearLayout(this)
        center.orientation = LinearLayout.VERTICAL
        center.gravity = Gravity.CENTER
        val big = tv(fmt(st.used), 34f, INK, true)
        big.gravity = Gravity.CENTER
        center.addView(big)
        center.addView(tv("занято из ${fmt(st.total)}", 14f, MUTED))
        ringBox.addView(center, FrameLayout.LayoutParams(dp(224), dp(224), Gravity.CENTER))
        content.addView(ringBox, lp(MATCH, dp(224), 0, 16))
        if (ringShown) ring.progress = p else {
            ringShown = true
            ring.animateTo(p)
        }

        if (!hasAccess()) {
            content.addView(permissionCard(), lp(MATCH, WRAP))
            return
        }
        if (scanning) {
            content.addView(scanningCard(), lp(MATCH, WRAP))
            return
        }
        if (st.hasCats) {
            val card = whiteCard()
            card.setPadding(dp(16), dp(8), dp(16), dp(8))
            card.addView(catRow(BLUE, "Фото и видео", st.photoVideo, false))
            card.addView(catRow(Color.parseColor("#F59E0B"), "Аудио", st.audio, false))
            card.addView(catRow(Color.parseColor("#0F9D8A"), "Документы и файлы", st.docs, false))
            card.addView(catRow(Color.parseColor("#8A94A6"), "Приложения и система", st.apps, true))
            content.addView(card, lp(MATCH, WRAP, 0, 16))
        }
        content.addView(junkCard(), lp(MATCH, WRAP))
    }

    private fun catRow(color: Int, name: String, value: Long, last: Boolean): View {
        val wrap = LinearLayout(this)
        wrap.orientation = LinearLayout.VERTICAL
        val row = LinearLayout(this)
        row.gravity = Gravity.CENTER_VERTICAL
        val dot = View(this)
        val d = GradientDrawable()
        d.shape = GradientDrawable.OVAL
        d.setColor(color)
        dot.background = d
        val dl = LinearLayout.LayoutParams(dp(12), dp(12))
        dl.rightMargin = dp(12)
        row.addView(dot, dl)
        row.addView(tv(name, 15f, INK), LinearLayout.LayoutParams(0, WRAP, 1f))
        row.addView(tv(fmt(value), 15f, INK, true))
        wrap.addView(row, LinearLayout.LayoutParams(MATCH, dp(48)))
        if (!last) {
            val line = View(this)
            line.setBackgroundColor(LINE)
            wrap.addView(line, LinearLayout.LayoutParams(MATCH, dp(1)))
        }
        return wrap
    }

    internal fun primaryButton(text: String, bg: Int, fg: Int, onClick: () -> Unit): TextView {
        val b = tv(text, 16f, fg, true)
        b.gravity = Gravity.CENTER
        b.background = shape(bg, 26)
        b.setOnClickListener { onClick() }
        return b
    }

    private fun permissionCard(): View {
        val c = whiteCard()
        c.setPadding(dp(20), dp(20), dp(20), dp(20))
        c.addView(tv("Нужен доступ к файлам", 18f, INK, true))
        c.addView(
            tv(
                "Чтобы найти мусор и дубликаты, разрешите приложению доступ ко всем файлам. " +
                    "Всё работает на устройстве, ничего не отправляется в интернет.",
                14f, MUTED
            ), lp(MATCH, WRAP, 8, 16)
        )
        c.addView(primaryButton("Разрешить доступ", BLUE, Color.WHITE) { requestAccess() }, lp(MATCH, dp(52)))
        return c
    }

    private fun scanningCard(): View {
        val c = whiteCard()
        c.setPadding(dp(20), dp(20), dp(20), dp(20))
        c.addView(tv("Сканирование…", 18f, INK, true))
        val l = tv("Просмотрено файлов: 0", 14f, MUTED)
        scanLabel = l
        c.addView(l, lp(MATCH, WRAP, 6))
        return c
    }

    private fun junkCard(): View {
        val safeTotal = groups.filter { it.safe }.sumOf { it.total }
        val c = LinearLayout(this)
        c.orientation = LinearLayout.VERTICAL
        c.background = shape(BLUE, 24)
        c.setPadding(dp(20), dp(20), dp(20), dp(20))
        val top = LinearLayout(this)
        top.gravity = Gravity.CENTER_VERTICAL
        val iconBox = FrameLayout(this)
        iconBox.background = shape(Color.parseColor("#33FFFFFF"), 16)
        val ic = ImageView(this)
        ic.setImageResource(R.drawable.ic_trash)
        ic.setColorFilter(Color.WHITE)
        iconBox.addView(ic, FrameLayout.LayoutParams(dp(26), dp(26), Gravity.CENTER))
        val il = LinearLayout.LayoutParams(dp(48), dp(48))
        il.rightMargin = dp(14)
        top.addView(iconBox, il)
        val col = LinearLayout(this)
        col.orientation = LinearLayout.VERTICAL
        val title = if (safeTotal > 0) "Найдено ${fmt(safeTotal)} мусора" else "Мусора не найдено"
        col.addView(tv(title, 18f, Color.WHITE, true))
        col.addView(tv("Кэш, временные файлы, пустые папки", 14f, Color.WHITE))
        top.addView(col, LinearLayout.LayoutParams(0, WRAP, 1f))
        c.addView(top, lp(MATCH, WRAP, 0, 14))
        if (safeTotal > 0) {
            c.addView(primaryButton("Очистить сейчас", Color.WHITE, BLUE_DARK) {
                tab = 1
                render()
                scroll.scrollTo(0, 0)
            }, lp(MATCH, dp(52)))
        } else {
            c.addView(primaryButton("Проверить ещё раз", Color.WHITE, BLUE_DARK) { startScan() }, lp(MATCH, dp(52)))
        }
        return c
    }

    private fun renderReview(kind: Int, title: String) {
        content.addView(tv(title, 22f, INK, true), lp(WRAP, WRAP, 0, 12))
        if (!hasAccess()) {
            content.addView(permissionCard(), lp(MATCH, WRAP))
            return
        }
        if (scanning) {
            content.addView(scanningCard(), lp(MATCH, WRAP))
            return
        }
        val gs = groups.filter { it.kind == kind && it.items.isNotEmpty() }
        if (gs.isEmpty()) {
            val c = whiteCard()
            c.setPadding(dp(20), dp(20), dp(20), dp(20))
            c.addView(tv("Здесь пока пусто", 16f, INK, true))
            c.addView(tv("Ничего подходящего не найдено. Нажмите ↻ вверху, чтобы проверить заново.", 14f, MUTED), lp(MATCH, WRAP, 4))
            content.addView(c, lp(MATCH, WRAP))
            return
        }
        if (kind == Scanner.KIND_JUNK) {
            content.addView(
                tv("Отмеченное удаляется после подтверждения. Загрузки и APK по умолчанию не отмечены.", 13f, MUTED),
                lp(MATCH, WRAP, 0, 12)
            )
        }
        for (g in gs) content.addView(groupCard(g), lp(MATCH, WRAP, 0, 12))
    }

    internal fun checkBox(checked: Boolean, onToggle: () -> Unit): CheckBox {
        val cb = CheckBox(this)
        cb.buttonTintList = ColorStateList.valueOf(BLUE)
        cb.isChecked = checked
        cb.setOnClickListener { onToggle() }
        return cb
    }

    private fun groupCard(g: Scanner.Group): View {
        val card = whiteCard()
        val head = LinearLayout(this)
        head.gravity = Gravity.CENTER_VERTICAL
        head.setPadding(dp(8), dp(8), dp(16), dp(8))
        val allSel = g.items.all { selected.contains(it.file.path) }
        head.addView(checkBox(allSel) {
            if (allSel) for (x in g.items) selected.remove(x.file.path)
            else for (x in g.items) selected.add(x.file.path)
            render()
        }, LinearLayout.LayoutParams(dp(48), dp(48)))
        val col = LinearLayout(this)
        col.orientation = LinearLayout.VERTICAL
        col.addView(tv(g.title, 16f, INK, true))
        col.addView(tv("${g.hint} · ${g.items.size} шт.", 13f, MUTED))
        head.addView(col, LinearLayout.LayoutParams(0, WRAP, 1f))
        val open = expanded.contains(g.id)
        val right = LinearLayout(this)
        right.orientation = LinearLayout.VERTICAL
        right.gravity = Gravity.END
        right.addView(tv(fmt(g.total), 15f, INK, true))
        right.addView(tv(if (open) "Скрыть" else "Показать", 13f, BLUE_DARK))
        head.addView(right)
        head.setOnClickListener {
            if (open) expanded.remove(g.id) else expanded.add(g.id)
            render()
        }
        card.addView(head, LinearLayout.LayoutParams(MATCH, WRAP))
        if (open) {
            val rootPath = Environment.getExternalStorageDirectory().path + "/"
            val sorted = g.items.sortedByDescending { it.size }
            val shown = sorted.take(150)
            for (x in shown) {
                val line = View(this)
                line.setBackgroundColor(LINE)
                card.addView(line, LinearLayout.LayoutParams(MATCH, dp(1)))
                val row = LinearLayout(this)
                row.gravity = Gravity.CENTER_VERTICAL
                row.setPadding(dp(8), dp(2), dp(16), dp(2))
                val path = x.file.path
                val isSel = selected.contains(path)
                row.addView(checkBox(isSel) {
                    if (isSel) selected.remove(path) else selected.add(path)
                    render()
                }, LinearLayout.LayoutParams(dp(48), dp(48)))
                val name = tv(path.removePrefix(rootPath), 13f, INK)
                name.maxLines = 2
                name.ellipsize = TextUtils.TruncateAt.MIDDLE
                row.addView(name, LinearLayout.LayoutParams(0, WRAP, 1f))
                val sz = tv(fmt(x.size), 13f, MUTED)
                val sl = LinearLayout.LayoutParams(WRAP, WRAP)
                sl.leftMargin = dp(8)
                row.addView(sz, sl)
                card.addView(row, LinearLayout.LayoutParams(MATCH, WRAP))
            }
            if (sorted.size > shown.size) {
                val more = tv("И ещё ${sorted.size - shown.size} шт. (выбор группы относится ко всем)", 13f, MUTED)
                more.setPadding(dp(16), dp(8), dp(16), dp(12))
                card.addView(more)
            }
        }
        return card
    }

    // ---------- удаление ----------

    private fun kindOfTab(): Int = when (tab) {
        1 -> Scanner.KIND_JUNK
        2 -> Scanner.KIND_DUP
        else -> Scanner.KIND_BIG
    }

    private fun selectedItems(): List<Scanner.Item> {
        if (tab == 0 || tab == 4) return emptyList()
        val kind = kindOfTab()
        val seen = HashSet<String>()
        val out = ArrayList<Scanner.Item>()
        for (g in groups) if (g.kind == kind) for (x in g.items) {
            if (selected.contains(x.file.path) && seen.add(x.file.path)) out.add(x)
        }
        return out
    }

    private fun updateBar() {
        if (tab == 0 || tab == 4 || !hasAccess() || scanning) {
            bar.visibility = View.GONE
            return
        }
        val items = selectedItems()
        bar.visibility = View.VISIBLE
        if (items.isEmpty()) {
            barBtn.text = "Отметьте, что удалить"
            barBtn.alpha = 0.4f
            barBtn.isEnabled = false
        } else {
            barBtn.text = "Удалить выбранное · ${fmt(items.sumOf { it.size })}"
            barBtn.alpha = 1f
            barBtn.isEnabled = true
        }
    }

    private fun confirmDelete() {
        val items = selectedItems()
        if (items.isEmpty()) return
        val keep = items.filter { it.trash }
        val direct = items.size - keep.size
        val b = AlertDialog.Builder(this).setTitle("Удалить выбранное?")
        if (keep.isEmpty()) {
            b.setMessage("Объектов: ${items.size}, всего ${fmt(items.sumOf { it.size })}.\nЭто кэш и временные файлы: они пересоздаются сами.")
                .setPositiveButton("Удалить") { _, _ -> doDelete(items, true) }
        } else {
            b.setMessage(
                "Объектов: ${items.size}, всего ${fmt(items.sumOf { it.size })}.\n\n" +
                    "«В корзину»: файлы хранятся 30 дней в корзине приложения (вкладка «Ещё»), их можно вернуть; место освободится после очистки корзины.\n" +
                    "«Навсегда»: восстановить будет нельзя." +
                    if (direct > 0) "\nКэш и временные файлы ($direct) удаляются сразу в любом случае." else ""
            )
                .setPositiveButton("В корзину") { _, _ -> doDelete(items, false) }
                .setNeutralButton("Навсегда") { _, _ -> doDelete(items, true) }
        }
        b.setNegativeButton("Отмена", null).show()
    }

    private fun doDelete(items: List<Scanner.Item>, forever: Boolean) {
        scanning = true
        render()
        Thread {
            val res = Scanner.delete(this, items, forever)
            val st = try {
                Scanner.storage(this, true)
            } catch (e: Exception) {
                null
            }
            runOnUiThread {
                for (g in groups) g.items.removeAll { res.gone.contains(it.file.path) }
                selected.removeAll(res.gone)
                if (st != null) storage = st
                scanning = false
                val msg = if (res.toTrash) "В корзине: ${fmt(res.bytes)}. Вернуть или очистить — вкладка «Ещё»" else "Освобождено: ${fmt(res.bytes)}"
                Toast.makeText(this, msg, Toast.LENGTH_LONG).show()
                render()
            }
        }.start()
    }
}
