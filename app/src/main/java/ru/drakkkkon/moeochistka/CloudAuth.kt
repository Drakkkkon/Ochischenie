package ru.drakkkkon.moeochistka

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.net.InetAddress
import java.net.ServerSocket
import java.net.SocketTimeoutException
import java.net.URLDecoder
import java.net.URLEncoder
import java.security.KeyStore
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Base64
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

object Pkce {
    fun b64Url(b: ByteArray): String = Base64.getUrlEncoder().withoutPadding().encodeToString(b)

    private fun rnd(n: Int): ByteArray = ByteArray(n).also { SecureRandom().nextBytes(it) }

    fun newPair(): Pair<String, String> {
        val v = b64Url(rnd(64))
        return v to b64Url(MessageDigest.getInstance("SHA-256").digest(v.toByteArray(Charsets.US_ASCII)))
    }

    fun newState(): String = b64Url(rnd(24))
}

class Tokens(val access: String, val refresh: String?, val expiresAt: Long)

object OAuth {
    const val AUTH = "https://accounts.google.com/o/oauth2/v2/auth"
    const val TOKEN = "https://oauth2.googleapis.com/token"
    const val REVOKE = "https://oauth2.googleapis.com/revoke"

    private fun enc(s: String) = URLEncoder.encode(s, "UTF-8")

    fun buildAuthUrl(clientId: String, redirect: String, scope: String, challenge: String, state: String): String =
        AUTH + "?client_id=" + enc(clientId) + "&redirect_uri=" + enc(redirect) + "&response_type=code&scope=" + enc(scope) +
            "&code_challenge=" + challenge + "&code_challenge_method=S256&state=" + state + "&access_type=offline&prompt=consent"

    fun parseTokens(json: String, fallbackRefresh: String?, now: Long = System.currentTimeMillis()): Tokens {
        val j = JSONObject(json)
        if (j.has("error")) {
            val kind = j.optString("error", "error")
            val desc = j.optString("error_description")
            throw CloudException(
                if (kind == "invalid_grant") "Доступ к Google Диску истёк или отозван. Подключите Диск заново."
                else "Ответ Google: $kind" + (if (desc.isNotEmpty()) " ($desc)" else ""),
                kind,
            )
        }
        val access = j.optString("access_token").ifEmpty { throw CloudException("Пустой ответ Google.") }
        val exp = j.optLong("expires_in", 3600L)
        val refresh = j.optString("refresh_token").ifEmpty { fallbackRefresh }
        return Tokens(access, refresh, now + exp * 1000L)
    }

    private fun post(http: Transport, url: String, form: Map<String, String>): String {
        val body = form.entries.joinToString("&") { enc(it.key) + "=" + enc(it.value) }.toByteArray()
        val r = try {
            http.send("POST", url, mapOf("Content-Type" to "application/x-www-form-urlencoded"), body)
        } catch (e: java.io.IOException) {
            throw CloudException("Нет связи с Google. Проверьте интернет.", "net")
        }
        return r.text
    }

    fun exchange(http: Transport, id: String, secret: String, code: String, verifier: String, redirect: String): Tokens =
        parseTokens(
            post(http, TOKEN, mapOf("client_id" to id, "client_secret" to secret, "code" to code, "code_verifier" to verifier, "redirect_uri" to redirect, "grant_type" to "authorization_code")),
            null,
        )

    fun refresh(http: Transport, id: String, secret: String, refreshToken: String): Tokens =
        parseTokens(post(http, TOKEN, mapOf("client_id" to id, "client_secret" to secret, "refresh_token" to refreshToken, "grant_type" to "refresh_token")), refreshToken)

    fun revoke(http: Transport, token: String) {
        try {
            post(http, REVOKE, mapOf("token" to token))
        } catch (e: Exception) {
        }
    }
}

/** Приём ответа Google на 127.0.0.1 на случайном порту. Слушает только само устройство, закрывается после нужного ответа. */
class LoopbackReceiver : AutoCloseable {
    private val server = ServerSocket(0, 1, InetAddress.getByName("127.0.0.1"))
    val port: Int get() = server.localPort
    val redirectUri: String get() = "http://127.0.0.1:$port/"

    companion object {
        fun parseRequestLine(line: String): Map<String, String>? {
            val parts = line.split(' ')
            if (parts.size < 2 || parts[0] != "GET" || !parts[1].startsWith("/")) return null
            val q = parts[1].indexOf('?')
            if (q < 0) return null
            val res = HashMap<String, String>()
            for (kv in parts[1].substring(q + 1).split('&')) {
                if (kv.isEmpty()) continue
                val e = kv.indexOf('=')
                val k = URLDecoder.decode(if (e < 0) kv else kv.substring(0, e), "UTF-8")
                val v = if (e < 0) "" else URLDecoder.decode(kv.substring(e + 1), "UTF-8")
                res[k] = v
            }
            return res
        }
    }

    /** Ждёт ответ с кодом или ошибкой и верным state. Посторонние запросы получают 404 и игнорируются. */
    fun await(timeoutMs: Long, expectedState: String?, isCancelled: () -> Boolean = { false }): Map<String, String> {
        val end = System.currentTimeMillis() + timeoutMs
        while (true) {
            if (isCancelled()) throw InterruptedException()
            val left = end - System.currentTimeMillis()
            if (left <= 0) throw CloudException("Время ожидания входа вышло.", "timeout")
            server.soTimeout = minOf(left, 1000L).toInt()
            val client = try {
                server.accept()
            } catch (e: SocketTimeoutException) {
                continue
            }
            client.use { c ->
                c.soTimeout = 3000
                val first = try {
                    c.getInputStream().bufferedReader(Charsets.US_ASCII).readLine() ?: ""
                } catch (e: Exception) {
                    ""
                }
                val q = parseRequestLine(first)
                val ours = q != null && (q.containsKey("code") || q.containsKey("error")) && (expectedState == null || q["state"] == expectedState)
                val resp = if (ours) {
                    val body = "<html><head><meta charset=\"utf-8\"><title>Моя очистка</title></head><body style=\"font-family:sans-serif;text-align:center;margin-top:20%\"><h2>Готово</h2><p>Вернитесь в «Мою очистку».</p></body></html>".toByteArray()
                    ("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: ${body.size}\r\nConnection: close\r\n\r\n").toByteArray() + body
                } else "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n".toByteArray()
                try {
                    c.getOutputStream().write(resp)
                    c.getOutputStream().flush()
                } catch (e: Exception) {
                }
                if (ours) return q!!
            }
        }
    }

    override fun close() {
        try {
            server.close()
        } catch (e: Exception) {
        }
    }
}

/** Защита секретов. На устройстве это ключ Android Keystore, который нельзя достать из программы. */
interface SecretStore {
    fun protect(data: ByteArray): ByteArray
    fun unprotect(data: ByteArray): ByteArray
}

class KeystoreStore : SecretStore {
    private val alias = "moe_cloud_v1"

    private fun key(): SecretKey {
        val ks = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (ks.getKey(alias, null) as? SecretKey)?.let { return it }
        val g = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
        g.init(
            KeyGenParameterSpec.Builder(alias, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build(),
        )
        return g.generateKey()
    }

    override fun protect(data: ByteArray): ByteArray {
        val c = Cipher.getInstance("AES/GCM/NoPadding")
        c.init(Cipher.ENCRYPT_MODE, key())
        return c.iv + c.doFinal(data)
    }

    override fun unprotect(data: ByteArray): ByteArray {
        val c = Cipher.getInstance("AES/GCM/NoPadding")
        c.init(Cipher.DECRYPT_MODE, key(), GCMParameterSpec(128, data.copyOfRange(0, 12)))
        return c.doFinal(data, 12, data.size - 12)
    }
}

class CloudSecrets(var clientId: String, var clientSecret: String, var refreshToken: String?, var scope: String, var email: String? = null) {
    fun toJson(): ByteArray = JSONObject().put("id", clientId).put("secret", clientSecret).put("rt", refreshToken ?: "").put("scope", scope).put("email", email ?: "").toString().toByteArray()

    companion object {
        fun fromJson(b: ByteArray): CloudSecrets {
            val j = JSONObject(String(b))
            return CloudSecrets(j.getString("id"), j.getString("secret"), j.optString("rt").ifEmpty { null }, j.optString("scope", CloudRules.SCOPE_FULL), j.optString("email").ifEmpty { null })
        }
    }
}

class SyncPair(val id: String, val localPath: String, val remoteId: String, val remoteName: String, var auto: Boolean)

/** Список пар «папка на устройстве ↔ папка на Диске» и настройки. Секретов здесь нет. */
class CloudConfig(val pairs: MutableList<SyncPair>, var wifiOnly: Boolean) {
    companion object {
        private fun file(ctx: Context) = File(ctx.filesDir, "cloud.json")

        fun parse(text: String): CloudConfig {
            val j = JSONObject(text)
            val arr = j.optJSONArray("pairs") ?: JSONArray()
            val list = ArrayList<SyncPair>()
            for (i in 0 until arr.length()) {
                val p = arr.getJSONObject(i)
                val rid = p.optString("rid")
                if (!CloudRules.isValidId(rid) || p.optString("path").isBlank()) continue
                list.add(SyncPair(p.optString("id"), p.getString("path"), rid, p.optString("name"), p.optBoolean("auto")))
            }
            return CloudConfig(list, j.optBoolean("wifi", true))
        }

        fun load(ctx: Context): CloudConfig = try {
            val f = file(ctx)
            if (f.exists() && f.length() < 1_000_000) parse(f.readText()) else CloudConfig(ArrayList(), true)
        } catch (e: Exception) {
            CloudConfig(ArrayList(), true)
        }
    }

    fun toJson(): String {
        val arr = JSONArray()
        for (p in pairs) arr.put(JSONObject().put("id", p.id).put("path", p.localPath).put("rid", p.remoteId).put("name", p.remoteName).put("auto", p.auto))
        return JSONObject().put("pairs", arr).put("wifi", wifiOnly).toString()
    }

    fun save(ctx: Context) {
        try {
            val f = file(ctx)
            val tmp = File(f.path + ".tmp")
            tmp.writeText(toJson())
            tmp.renameTo(f)
        } catch (e: Exception) {
        }
    }
}

/** Подключение к Google: вход через браузер (PKCE), хранение и обновление токена. */
class CloudSession(private val ctx: Context, val http: Transport = UrlTransport(), private val store: SecretStore = KeystoreStore()) {
    private val lock = Any()
    private var secrets: CloudSecrets? = null
    private var access: String? = null
    private var exp = 0L

    init {
        reload()
    }

    private fun file() = File(ctx.filesDir, "cloud.dat")

    fun reload() {
        synchronized(lock) {
            secrets = try {
                val f = file()
                if (f.exists() && f.length() < 100_000) CloudSecrets.fromJson(store.unprotect(f.readBytes())) else null
            } catch (e: Exception) {
                null
            }
            access = null
        }
    }

    val connected: Boolean get() = secrets?.refreshToken != null
    val current: CloudSecrets? get() = secrets

    private fun saveSecrets() {
        val s = secrets ?: return
        val f = file()
        val tmp = File(f.path + ".tmp")
        tmp.writeBytes(store.protect(s.toJson()))
        tmp.renameTo(f)
    }

    fun token(force: Boolean): String = synchronized(lock) {
        if (!force && access != null && System.currentTimeMillis() < exp - 120_000L) return access!!
        val s = secrets
        val rt = s?.refreshToken ?: throw CloudException("Google Диск не подключён.", "not_connected")
        val t = OAuth.refresh(http, s.clientId, s.clientSecret, rt)
        access = t.access
        exp = t.expiresAt
        access!!
    }

    fun connect(clientId: String, secret: String, scope: String, openBrowser: (String) -> Unit, timeoutMs: Long, isCancelled: () -> Boolean) {
        if (clientId.isBlank() || secret.isBlank()) throw CloudException("Введите Client ID и Client secret.")
        if (scope != CloudRules.SCOPE_FULL && scope != CloudRules.SCOPE_FILE) throw CloudException("Недопустимый уровень доступа.")
        val (verifier, challenge) = Pkce.newPair()
        val state = Pkce.newState()
        LoopbackReceiver().use { rx ->
            openBrowser(OAuth.buildAuthUrl(clientId.trim(), rx.redirectUri, scope, challenge, state))
            val q = rx.await(timeoutMs, state, isCancelled)
            q["error"]?.let { throw CloudException("Вход отменён или отклонён: $it", it) }
            val code = q["code"]?.takeIf { it.isNotEmpty() } ?: throw CloudException("Google не вернул код.")
            val t = OAuth.exchange(http, clientId.trim(), secret.trim(), code, verifier, rx.redirectUri)
            val rt = t.refresh ?: throw CloudException("Google не выдал постоянный доступ. Повторите подключение.")
            synchronized(lock) {
                secrets = CloudSecrets(clientId.trim(), secret.trim(), rt, scope)
                access = t.access
                exp = t.expiresAt
                saveSecrets()
            }
        }
    }

    fun saveEmail(email: String?) {
        synchronized(lock) {
            secrets?.email = email
            saveSecrets()
        }
    }

    fun disconnect() {
        val rt = secrets?.refreshToken
        if (rt != null) OAuth.revoke(http, rt)
        synchronized(lock) {
            try {
                file().delete()
            } catch (e: Exception) {
            }
            secrets = null
            access = null
        }
    }
}
