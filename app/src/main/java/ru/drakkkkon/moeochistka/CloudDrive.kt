package ru.drakkkkon.moeochistka

import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.FileInputStream
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder

class HttpResp(val code: Int, val headers: Map<String, String>, val body: ByteArray) {
    val text: String get() = String(body, Charsets.UTF_8)
}

/** Сетевой слой. В программе используется HttpURLConnection, в тестах подставляется подделка. */
interface Transport {
    fun send(method: String, url: String, headers: Map<String, String>, body: ByteArray?): HttpResp
}

class UrlTransport : Transport {
    override fun send(method: String, url: String, headers: Map<String, String>, body: ByteArray?): HttpResp {
        require(url.startsWith("https://")) { "Только https" }
        val c = URL(url).openConnection() as HttpURLConnection
        try {
            c.requestMethod = method
            c.instanceFollowRedirects = false
            c.connectTimeout = 20_000
            c.readTimeout = 120_000
            for ((k, v) in headers) c.setRequestProperty(k, v)
            if (body != null) {
                c.doOutput = true
                c.setFixedLengthStreamingMode(body.size)
                c.outputStream.use { it.write(body) }
            }
            val code = c.responseCode
            val h = HashMap<String, String>()
            for ((k, v) in c.headerFields) if (k != null && v.isNotEmpty()) h[k.lowercase()] = v[0]
            val stream = if (code >= 400) c.errorStream else c.inputStream
            val data = stream?.use { it.readBytes() } ?: ByteArray(0)
            return HttpResp(code, h, data)
        } finally {
            c.disconnect()
        }
    }
}

/** Минимальный клиент Google Drive v3. Только чтение, создание папок и загрузка новых файлов: методов удаления и замены нет намеренно. */
class DriveClient(
    private val http: Transport,
    private val token: (Boolean) -> String,
    private val sleep: (Long) -> Unit = { Thread.sleep(it) },
) {
    companion object {
        const val API = "https://www.googleapis.com/drive/v3/"
        const val UPLOAD = "https://www.googleapis.com/upload/drive/v3/files"
        const val CHUNK = 4 * 1024 * 1024
        const val SIMPLE_LIMIT = 5L * 1024 * 1024

        fun isAllowedSession(url: String): Boolean {
            if (!url.startsWith("https://")) return false
            val host = try {
                java.net.URI(url).host ?: return false
            } catch (e: Exception) {
                return false
            }
            return host == "googleapis.com" || host.endsWith(".googleapis.com")
        }

        fun mapError(code: Int, body: String): CloudException {
            var reason = ""
            try {
                val arr = JSONObject(body).optJSONObject("error")?.optJSONArray("errors")
                if (arr != null && arr.length() > 0) reason = arr.getJSONObject(0).optString("reason")
            } catch (e: Exception) {
            }
            return when (reason) {
                "storageQuotaExceeded" -> CloudException("На Google Диске закончилось место.", "quota")
                "rateLimitExceeded", "userRateLimitExceeded" -> CloudException("Google просит сделать паузу (лимит запросов).", "rate")
                "insufficientFilePermissions", "forbidden" -> CloudException("Нет прав на эту папку Диска.", "forbidden")
                else -> when (code) {
                    404 -> CloudException("Папка на Диске не найдена (или нет доступа к ней).", "notfound")
                    403 -> CloudException("Доступ запрещён" + (if (reason.isNotEmpty()) " ($reason)" else "") + ".", "forbidden")
                    401 -> CloudException("Доступ к Диску истёк. Подключите Диск заново.", "invalid_grant")
                    else -> CloudException("Ошибка Google Диска $code" + (if (reason.isNotEmpty()) " ($reason)" else "") + ".", "http")
                }
            }
        }
    }

    private fun send(method: String, url: String, extra: Map<String, String> = emptyMap(), body: ByteArray? = null, headers: ((HttpResp) -> Unit)? = null): HttpResp {
        var refreshed = false
        var attempt = 0
        while (true) {
            val h = HashMap(extra)
            h["Authorization"] = "Bearer " + token(refreshed)
            val r = try {
                http.send(method, url, h, body)
            } catch (e: IOException) {
                if (attempt < 4) {
                    sleep(delayFor(attempt++))
                    continue
                }
                throw CloudException("Нет связи с Google. Проверьте интернет.", "net")
            }
            if (r.code == 401 && !refreshed) {
                refreshed = true
                continue
            }
            if ((r.code == 429 || r.code >= 500) && attempt < 4) {
                sleep(delayFor(attempt++))
                continue
            }
            if (r.code !in 200..299 && r.code != 308) throw mapError(r.code, r.text)
            headers?.invoke(r)
            return r
        }
    }

    private fun delayFor(a: Int): Long = minOf(30_000L, 1000L shl a)

    private fun enc(s: String) = URLEncoder.encode(s, "UTF-8")

    fun getFolder(id: String): Triple<String, String, Boolean> {
        if (!CloudRules.isValidId(id)) throw CloudException("Некорректный идентификатор папки.")
        val r = send("GET", API + "files/$id?fields=id,name,mimeType&supportsAllDrives=true")
        val j = JSONObject(r.text)
        return Triple(j.getString("id"), j.optString("name"), j.optString("mimeType") == CloudRules.FOLDER_MIME)
    }

    fun userEmail(): String? = try {
        JSONObject(send("GET", API + "about?fields=user(emailAddress)").text).getJSONObject("user").getString("emailAddress")
    } catch (e: Exception) {
        null
    }

    private class Item(val id: String, val name: String, val mime: String, val size: Long?, val md5: String?)

    private fun listChildren(folderId: String): List<Item> {
        val res = ArrayList<Item>()
        var page: String? = null
        do {
            val q = enc("'$folderId' in parents and trashed=false")
            val url = API + "files?q=$q&fields=" + enc("nextPageToken,files(id,name,mimeType,size,md5Checksum)") +
                "&pageSize=1000&supportsAllDrives=true&includeItemsFromAllDrives=true" + (if (page != null) "&pageToken=" + enc(page) else "")
            val j = JSONObject(send("GET", url).text)
            val arr = j.getJSONArray("files")
            for (i in 0 until arr.length()) {
                val f = arr.getJSONObject(i)
                res.add(Item(f.getString("id"), f.optString("name"), f.optString("mimeType"), f.optString("size").toLongOrNull(), f.optString("md5Checksum").ifEmpty { null }))
            }
            page = j.optString("nextPageToken").ifEmpty { null }
        } while (page != null)
        return res
    }

    /** Обход дерева в ширину: файлы с относительными путями и идентификаторы папок. */
    fun listTree(rootId: String, onFolder: ((String) -> Unit)? = null, isCancelled: () -> Boolean = { false }, maxFiles: Int = 200_000): Pair<List<RemoteFile>, MutableMap<String, String>> {
        val files = ArrayList<RemoteFile>()
        val folders = HashMap<String, String>()
        folders[""] = rootId
        val queue = ArrayDeque<Pair<String, String>>()
        queue.add(rootId to "")
        val seen = HashSet<String>()
        seen.add(rootId)
        while (queue.isNotEmpty()) {
            if (isCancelled()) throw InterruptedException()
            val (id, rel) = queue.removeFirst()
            onFolder?.invoke(if (rel.isEmpty()) "/" else rel)
            for (it in listChildren(id)) {
                val path = if (rel.isEmpty()) it.name else rel + "/" + it.name
                if (it.mime == CloudRules.FOLDER_MIME) {
                    if (seen.add(it.id)) {
                        folders.putIfAbsent(path, it.id)
                        queue.add(it.id to path)
                    }
                } else {
                    files.add(RemoteFile(path, it.id, it.size, it.md5, it.mime.startsWith("application/vnd.google-apps.")))
                    if (files.size > maxFiles) throw CloudException("В папке на Диске слишком много файлов для сверки.")
                }
            }
        }
        return files to folders
    }

    fun createFolder(name: String, parentId: String): String {
        val meta = JSONObject().put("name", name).put("mimeType", CloudRules.FOLDER_MIME).put("parents", org.json.JSONArray().put(parentId))
        val r = send("POST", API + "files?fields=id&supportsAllDrives=true", mapOf("Content-Type" to "application/json; charset=UTF-8"), meta.toString().toByteArray())
        return JSONObject(r.text).getString("id")
    }

    /** Загружает НОВЫЙ файл в папку. Существующие файлы не трогаются. */
    fun uploadNew(file: File, name: String, parentId: String, isCancelled: () -> Boolean = { false }): String {
        if (!file.exists()) throw CloudException("Файл исчез: $name", "gone")
        val meta = JSONObject().put("name", name).put("parents", org.json.JSONArray().put(parentId)).toString()
        val len = file.length()
        if (len <= SIMPLE_LIMIT) {
            val boundary = "moe" + java.util.UUID.randomUUID().toString().replace("-", "")
            val out = ByteArrayOutputStream()
            out.write(("--$boundary\r\nContent-Type: application/json; charset=UTF-8\r\n\r\n$meta\r\n--$boundary\r\nContent-Type: application/octet-stream\r\n\r\n").toByteArray())
            out.write(file.readBytes())
            out.write("\r\n--$boundary--".toByteArray())
            val r = send("POST", "$UPLOAD?uploadType=multipart&fields=id&supportsAllDrives=true", mapOf("Content-Type" to "multipart/related; boundary=$boundary"), out.toByteArray())
            return JSONObject(r.text).getString("id")
        }
        var session: String? = null
        send(
            "POST", "$UPLOAD?uploadType=resumable&fields=id&supportsAllDrives=true",
            mapOf("Content-Type" to "application/json; charset=UTF-8", "X-Upload-Content-Length" to len.toString()), meta.toByteArray(),
        ) { session = it.headers["location"] }
        val sess = session ?: throw CloudException("Google не вернул адрес загрузки.")
        if (!isAllowedSession(sess)) throw CloudException("Недопустимый адрес загрузки.")
        var sent = 0L
        val buf = ByteArray(CHUNK)
        FileInputStream(file).use { ins ->
            while (sent < len) {
                if (isCancelled()) throw InterruptedException()
                var n = 0
                while (n < buf.size && sent + n < len) {
                    val k = ins.read(buf, n, minOf((buf.size - n).toLong(), len - sent - n).toInt())
                    if (k <= 0) break
                    n += k
                }
                if (n == 0) throw CloudException("Файл изменился во время загрузки: $name", "changed")
                val chunk = buf.copyOf(n)
                val r = send("PUT", sess, mapOf("Content-Range" to "bytes $sent-${sent + n - 1}/$len"), chunk)
                if (r.code == 308) {
                    sent += n
                    continue
                }
                return JSONObject(r.text).getString("id")
            }
        }
        throw CloudException("Загрузка не завершилась: $name")
    }
}
