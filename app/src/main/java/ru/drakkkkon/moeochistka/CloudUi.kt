package ru.drakkkkon.moeochistka

import android.app.AlertDialog
import android.content.Intent
import android.graphics.Color
import android.net.Uri
import android.text.Editable
import android.text.InputType
import android.text.TextWatcher
import android.view.Gravity
import android.widget.CheckBox
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.RadioButton
import android.widget.RadioGroup
import android.widget.TextView
import android.widget.Toast
import java.io.File
import java.util.concurrent.atomic.AtomicBoolean

/** Экран «Облако: Google Диск». Выгрузка папки, автозагрузка и сверка. Ничего не удаляет и не заменяет. */
class CloudUi(private val a: MainActivity) {
    private var clientId = ""
    private var clientSecret = ""
    private var remoteLink = ""
    private var full = true
    private var busy = false
    private var status = ""
    private var cancel = AtomicBoolean(false)
    private var report: ScanReport? = null
    private var reportPair: SyncPair? = null
    private var lastRender = 0L

    private val session get() = CloudHost.session(a)

    private fun post(s: String? = null) {
        if (s != null) status = s
        val now = System.currentTimeMillis()
        if (now - lastRender < 400 && s != null && busy) return
        lastRender = now
        a.runOnUiThread { a.render() }
    }

    private fun btn(t: String, primary: Boolean = false, click: () -> Unit): TextView {
        val b = a.tv(t, 13f, if (primary) Color.WHITE else BLUE_DARK, true)
        b.gravity = Gravity.CENTER
        b.background = a.shape(if (primary) BLUE else PILL, 15)
        b.setPadding(a.dp(14), a.dp(8), a.dp(14), a.dp(8))
        b.setOnClickListener { click() }
        return b
    }

    private fun edit(hint: String, text: String, secret: Boolean, set: (String) -> Unit): EditText {
        val e = EditText(a)
        e.hint = hint
        e.setText(text)
        e.setSingleLine()
        e.textSize = 14f
        e.contentDescription = hint
        if (secret) e.inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD
        e.addTextChangedListener(object : TextWatcher {
            override fun beforeTextChanged(s: CharSequence?, st: Int, c: Int, af: Int) {}
            override fun onTextChanged(s: CharSequence?, st: Int, b: Int, c: Int) {}
            override fun afterTextChanged(s: Editable?) = set(s?.toString().orEmpty())
        })
        return e
    }

    private fun openUrl(url: String) {
        try {
            a.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url)))
        } catch (e: Exception) {
            Toast.makeText(a, "Не удалось открыть браузер", Toast.LENGTH_SHORT).show()
        }
    }

    fun render(content: LinearLayout) {
        content.addView(a.tv("Облако: Google Диск", 22f, INK, true), a.lp(WRAP, WRAP, 0, 4))
        content.addView(
            a.tv(
                "Выгрузка выбранной папки на Google Диск, автоматическая загрузка новых файлов и сверка: что уже есть в облаке, а чего не хватает. " +
                    "Программа только добавляет новые файлы. Она ничего не удаляет и не заменяет ни на устройстве, ни на Диске: файлы с тем же именем, но другим содержимым только показываются в отчёте.",
                13f, MUTED,
            ),
            a.lp(MATCH, WRAP, 0, 12),
        )
        if (!session.connected) setup(content) else main(content)
    }

    private fun setup(content: LinearLayout) {
        val c = a.whiteCard()
        c.setPadding(a.dp(18), a.dp(16), a.dp(18), a.dp(16))
        c.addView(a.tv("Подключение (один раз)", 16f, INK, true))
        c.addView(
            a.tv(
                "Нужны ваши собственные ключи доступа Google. Они бесплатны и хранятся только на этом устройстве, зашифрованно (хранилище ключей Android).\n\n" +
                    "1. Откройте console.cloud.google.com (удобнее с компьютера), создайте проект.\n" +
                    "2. «API и сервисы» → «Библиотека» → включите Google Drive API.\n" +
                    "3. «Экран согласия OAuth»: тип «Внешний», добавьте свою почту тестовым пользователем. Чтобы доступ не истекал через 7 дней, переведите приложение в «В production» (будет предупреждение «непроверенное приложение»).\n" +
                    "4. «Учётные данные» → «Создать» → «Идентификатор клиента OAuth» → тип «Приложение для ПК» (Desktop).\n" +
                    "5. Скопируйте Client ID и Client secret сюда. Названия пунктов в консоли Google могут отличаться.",
                13f, MUTED,
            ),
            a.lp(MATCH, WRAP, 6, 8),
        )
        c.addView(btn("Открыть консоль Google") { openUrl("https://console.cloud.google.com/apis/credentials") }, a.lp(WRAP, WRAP, 0, 8))
        c.addView(edit("Client ID", clientId, false) { clientId = it }, a.lp(MATCH, WRAP))
        c.addView(edit("Client secret", clientSecret, true) { clientSecret = it }, a.lp(MATCH, WRAP, 0, 8))
        val g = RadioGroup(a)
        val r1 = RadioButton(a)
        r1.text = "Полный доступ к Диску (нужен, чтобы видеть уже загруженные файлы и сверять их) — рекомендуется"
        r1.textSize = 13f
        val id1 = android.view.View.generateViewId()
        r1.id = id1
        val r2 = RadioButton(a)
        r2.text = "Только файлы, созданные этой программой (сверка с чужими файлами будет неполной)"
        r2.textSize = 13f
        val id2 = android.view.View.generateViewId()
        r2.id = id2
        g.addView(r1)
        g.addView(r2)
        g.check(if (full) id1 else id2)
        g.setOnCheckedChangeListener { _, id -> full = id == id1 }
        c.addView(g, a.lp(MATCH, WRAP, 0, 10))
        c.addView(a.primaryButton(if (busy) "Ждём вход в браузере…" else "Подключить Google Диск", BLUE, Color.WHITE) { connect() }, a.lp(MATCH, a.dp(48)))
        if (status.isNotEmpty()) c.addView(a.tv(status, 13f, INK), a.lp(MATCH, WRAP, 10))
        content.addView(c, a.lp(MATCH, WRAP, 0, 12))
    }

    private fun connect() {
        if (busy) return
        busy = true
        cancel = AtomicBoolean(false)
        status = "Откроется браузер: разрешите доступ и вернитесь в приложение. Ждём до 5 минут."
        a.render()
        val id = clientId
        val sec = clientSecret
        val scope = if (full) CloudRules.SCOPE_FULL else CloudRules.SCOPE_FILE
        val my = cancel
        Thread {
            try {
                session.connect(id, sec, scope, { url ->
                    if (!url.startsWith(OAuth.AUTH + "?")) throw CloudException("Недопустимый адрес входа.")
                    a.runOnUiThread { openUrl(url) }
                }, 5 * 60_000L) { my.get() }
                val mail = CloudHost.drive(a).userEmail()
                session.saveEmail(mail)
                clientSecret = ""
                status = "Подключено."
            } catch (e: InterruptedException) {
                status = "Подключение отменено."
            } catch (e: Exception) {
                status = e.message ?: "Не удалось подключиться."
            } finally {
                busy = false
            }
            post()
        }.start()
    }

    private fun main(content: LinearLayout) {
        val s = session.current!!
        val head = a.whiteCard()
        head.setPadding(a.dp(18), a.dp(14), a.dp(18), a.dp(14))
        head.addView(a.tv("Подключено" + (if (s.email.isNullOrEmpty()) "" else ": ${s.email}"), 16f, INK, true))
        head.addView(
            a.tv(
                (if (s.scope == CloudRules.SCOPE_FULL) "Полный доступ к Диску." else "Доступ только к файлам программы.") +
                    " Автозагрузка работает в фоне раз в 15 минут и сразу после новых фото и видео, даже если приложение закрыто.",
                13f, MUTED,
            ),
            a.lp(MATCH, WRAP, 2, 6),
        )
        if (CloudHost.lastLog.isNotEmpty()) head.addView(a.tv("Последнее: " + CloudHost.lastLog, 12f, MUTED), a.lp(MATCH, WRAP, 0, 6))
        val cfg = CloudConfig.load(a)
        val wifi = CheckBox(a)
        wifi.text = "Загружать автоматически только по Wi-Fi"
        wifi.textSize = 13f
        wifi.isChecked = cfg.wifiOnly
        wifi.setOnCheckedChangeListener { _, on ->
            val c = CloudConfig.load(a)
            c.wifiOnly = on
            c.save(a)
            CloudAuto.schedule(a)
        }
        head.addView(wifi)
        head.addView(btn("Отключить Диск") {
            AlertDialog.Builder(a).setTitle("Отключить Google Диск?")
                .setMessage("Файлы на Диске и на устройстве не изменятся. Доступ программы будет отозван, ключи удалены с устройства.")
                .setNegativeButton("Нет", null)
                .setPositiveButton("Отключить") { _, _ ->
                    Thread {
                        session.disconnect()
                        CloudAuto.schedule(a)
                        report = null
                        reportPair = null
                        status = ""
                        post()
                    }.start()
                }.show()
        }, a.lp(WRAP, WRAP, 4))
        content.addView(head, a.lp(MATCH, WRAP, 0, 12))

        val add = a.whiteCard()
        add.setPadding(a.dp(18), a.dp(14), a.dp(18), a.dp(14))
        add.addView(a.tv("Добавить папку", 16f, INK, true))
        add.addView(
            a.tv("Выберите папку на устройстве. Папку на Диске укажите ссылкой или оставьте поле пустым: тогда на Диске создастся новая папка с таким же именем. Всю память, скрытые и служебные папки выбрать нельзя.", 13f, MUTED),
            a.lp(MATCH, WRAP, 2, 6),
        )
        add.addView(edit("Ссылка на папку Google Диска (необязательно)", remoteLink, false) { remoteLink = it }, a.lp(MATCH, WRAP, 0, 6))
        add.addView(btn("Выбрать папку и добавить…", true) { if (!busy) pick(File(CloudHost.storageRoot())) { addPair(it) } }, a.lp(WRAP, WRAP))
        content.addView(add, a.lp(MATCH, WRAP, 0, 12))

        for (p in cfg.pairs) {
            val c = a.whiteCard()
            c.setPadding(a.dp(18), a.dp(14), a.dp(18), a.dp(14))
            c.addView(a.tv(p.localPath.removePrefix(CloudHost.storageRoot() + "/"), 15f, INK, true))
            c.addView(a.tv("→ Google Диск: ${p.remoteName}", 13f, MUTED), a.lp(MATCH, WRAP, 2, 8))
            val row = LinearLayout(a)
            row.addView(btn("Сверить", true) { scan(p) }, a.lp(WRAP, WRAP).also { it.rightMargin = a.dp(8) })
            row.addView(btn("Открыть на Диске") { openUrl(CloudRules.folderUrl(p.remoteId)) }, a.lp(WRAP, WRAP).also { it.rightMargin = a.dp(8) })
            row.addView(btn("Убрать") {
                val cc = CloudConfig.load(a)
                cc.pairs.removeAll { it.id == p.id }
                cc.save(a)
                if (reportPair?.id == p.id) {
                    report = null
                    reportPair = null
                }
                CloudAuto.schedule(a)
                a.render()
            })
            c.addView(row)
            val auto = CheckBox(a)
            auto.text = "Автоматически загружать новые файлы"
            auto.textSize = 13f
            auto.isChecked = p.auto
            auto.setOnCheckedChangeListener { _, on ->
                val cc = CloudConfig.load(a)
                cc.pairs.firstOrNull { it.id == p.id }?.auto = on
                cc.save(a)
                CloudAuto.schedule(a)
            }
            c.addView(auto, a.lp(WRAP, WRAP, 6))
            content.addView(c, a.lp(MATCH, WRAP, 0, 10))
        }
        if (status.isNotEmpty()) {
            val c = a.whiteCard()
            c.setPadding(a.dp(18), a.dp(12), a.dp(18), a.dp(12))
            c.addView(a.tv(status, 13f, INK))
            if (busy) c.addView(btn("Остановить") { cancel.set(true) }, a.lp(WRAP, WRAP, 8))
            content.addView(c, a.lp(MATCH, WRAP, 0, 12))
        }
        val rep = report
        val rp = reportPair
        if (rep != null && rp != null) showReport(content, rp, rep)
    }

    private fun pick(dir: File, onPick: (File) -> Unit) {
        val root = File(CloudHost.storageRoot())
        val subs = dir.listFiles { f -> f.isDirectory && !f.name.startsWith(".") }?.sortedBy { it.name.lowercase() }.orEmpty()
        val names = ArrayList<String>()
        if (dir.canonicalPath != root.canonicalPath) names.add("‹ Вверх")
        names.addAll(subs.map { it.name })
        val rel = if (dir.canonicalPath == root.canonicalPath) "Внутренняя память" else dir.relativeTo(root).path
        AlertDialog.Builder(a).setTitle(rel)
            .setItems(names.toTypedArray()) { _, i ->
                val up = dir.canonicalPath != root.canonicalPath
                if (up && i == 0) pick(dir.parentFile ?: root, onPick) else pick(subs[if (up) i - 1 else i], onPick)
            }
            .setPositiveButton("Выбрать эту папку") { _, _ -> onPick(dir) }
            .setNegativeButton("Отмена", null).show()
    }

    private fun addPair(dir: File) {
        val problem = CloudRules.localFolderProblem(dir.absolutePath, CloudHost.storageRoot())
        if (problem != null) {
            status = problem
            a.render()
            return
        }
        busy = true
        status = "Проверяю папку на Диске…"
        a.render()
        val link = remoteLink
        Thread {
            try {
                val drive = CloudHost.drive(a)
                val id: String
                val name: String
                if (link.isBlank()) {
                    name = dir.name
                    id = drive.createFolder(name, "root")
                } else {
                    val pid = CloudRules.parseFolderId(link) ?: throw CloudException("Не удалось найти идентификатор папки в ссылке.")
                    val f = drive.getFolder(pid)
                    if (!f.third) throw CloudException("По этой ссылке не папка.")
                    id = f.first
                    name = f.second
                }
                val cfg = CloudConfig.load(a)
                if (cfg.pairs.any { it.localPath == dir.absolutePath }) throw CloudException("Эта папка уже добавлена.")
                cfg.pairs.add(SyncPair(java.util.UUID.randomUUID().toString().replace("-", ""), dir.absolutePath, id, name, false))
                cfg.save(a)
                remoteLink = ""
                status = "Папка добавлена. Нажмите «Сверить»."
            } catch (e: Exception) {
                status = e.message ?: "Не удалось добавить папку."
            } finally {
                busy = false
            }
            post()
        }.start()
    }

    private fun scan(p: SyncPair) {
        if (busy) return
        busy = true
        cancel = AtomicBoolean(false)
        val my = cancel
        report = null
        reportPair = p
        status = "Сверяю…"
        a.render()
        Thread {
            try {
                val rep = CloudHost.engine(a).scan(p, CloudHost.storageRoot(), { post(it) }) { my.get() }
                report = rep
                val r = rep.result
                status = "Готово: есть в облаке ${r.same.size}, не хватает ${r.missing.size} (${fmt(rep.missingBytes)}), отличаются ${r.different.size}, только в облаке ${r.cloudOnly.size}."
            } catch (e: InterruptedException) {
                status = "Остановлено."
            } catch (e: Exception) {
                status = e.message ?: "Не удалось выполнить сверку."
            } finally {
                busy = false
            }
            post()
        }.start()
    }

    private fun showReport(content: LinearLayout, p: SyncPair, rep: ScanReport) {
        val r = rep.result
        val c = a.whiteCard()
        c.setPadding(a.dp(18), a.dp(14), a.dp(18), a.dp(14))
        c.addView(a.tv("Результат сверки", 16f, INK, true))
        c.addView(
            a.tv(
                "Уже есть в облаке: ${r.same.size}\nНе хватает в облаке: ${r.missing.size} (${fmt(rep.missingBytes)})\nОтличаются по содержимому: ${r.different.size} (не заменяются)\nЕсть только в облаке: ${r.cloudOnly.size}\nПропущено скрытых и временных файлов: ${rep.skipped}",
                14f, INK,
            ),
            a.lp(MATCH, WRAP, 4, 8),
        )
        if (r.missing.isNotEmpty() && !busy) {
            c.addView(a.primaryButton("Загрузить недостающие (${r.missing.size})", BLUE, Color.WHITE) {
                AlertDialog.Builder(a).setTitle("Загрузить на Google Диск?")
                    .setMessage("${r.missing.size} файлов, ${fmt(rep.missingBytes)}. Существующие файлы затронуты не будут. Мобильный интернет может расходоваться.")
                    .setNegativeButton("Нет", null)
                    .setPositiveButton("Загрузить") { _, _ -> upload(p, rep) }.show()
            }, a.lp(MATCH, a.dp(46)))
        }
        fun list(title: String, lines: List<String>) {
            if (lines.isEmpty()) return
            c.addView(a.tv("$title (${lines.size})", 14f, INK, true), a.lp(MATCH, WRAP, 12, 4))
            c.addView(a.tv(lines.take(120).joinToString("\n") + if (lines.size > 120) "\n… и ещё ${lines.size - 120}" else "", 12f, MUTED))
        }
        list("Не хватает в облаке", r.missing.map { it.rel + "  ·  " + fmt(it.size) })
        list("Отличаются по содержимому", r.different.map { it.first.rel })
        list("Только в облаке", r.cloudOnly.map { it.rel + if (it.native) "  (документ Google)" else "" })
        content.addView(c, a.lp(MATCH, WRAP, 0, 12))
    }

    private fun upload(p: SyncPair, rep: ScanReport) {
        if (busy) return
        busy = true
        cancel = AtomicBoolean(false)
        val my = cancel
        status = "Загружаю…"
        a.render()
        Thread {
            try {
                val up = CloudHost.engine(a).upload(p, rep.result.missing, rep.folders, { post(it) }) { my.get() }
                status = "Загружено файлов: ${up.uploaded} (${fmt(up.bytes)})." +
                    (if (up.failed.isNotEmpty()) " Ошибок: ${up.failed.size}. Первая: ${up.failed[0]}" else "") +
                    (up.stopped?.let { " Остановлено: $it" } ?: "")
                report = null
            } catch (e: Exception) {
                status = e.message ?: "Ошибка загрузки."
            } finally {
                busy = false
            }
            post()
        }.start()
    }
}
