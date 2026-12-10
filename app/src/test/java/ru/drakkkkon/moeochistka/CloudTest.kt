package ru.drakkkkon.moeochistka

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.net.URL
import java.security.MessageDigest

class CloudTest {
    private val id = "1AbCdEfGhIjKlMnOpQrStUvWxYz012345"
    private val root = "/storage/emulated/0"

    @Test fun parseFolderId() {
        assertEquals(id, CloudRules.parseFolderId("https://drive.google.com/drive/folders/$id"))
        assertEquals(id, CloudRules.parseFolderId("https://drive.google.com/drive/u/0/folders/$id?usp=sharing"))
        assertEquals(id, CloudRules.parseFolderId("https://drive.google.com/open?id=$id"))
        assertEquals(id, CloudRules.parseFolderId(id))
        for (bad in listOf("root", "", "http://drive.google.com/drive/folders/$id", "https://evil.example.com/drive/folders/$id", "../../x", "https://drive.google.com.evil.com/drive/folders/$id"))
            assertNull(bad, CloudRules.parseFolderId(bad))
    }

    @Test fun localFolderRules() {
        assertNull(CloudRules.localFolderProblem("$root/DCIM/Camera", root))
        assertNotNull(CloudRules.localFolderProblem(root, root))
        assertNotNull(CloudRules.localFolderProblem("$root/Android/data/com.app", root))
        assertNotNull(CloudRules.localFolderProblem("$root/.hidden", root))
        assertNotNull(CloudRules.localFolderProblem("$root/DCIM/../../data", root))
        assertNotNull(CloudRules.localFolderProblem("/data/data/com.app", root))
        assertNotNull(CloudRules.localFolderProblem("", root))
    }

    @Test fun skipRules() {
        for (n in listOf(".nomedia", "~\$doc.docx", "x.crdownload", "a.part", "Thumbs.db", ".trashed-123-a.jpg")) assertTrue(n, CloudRules.shouldSkip(n))
        for (n in listOf("a.jpg", "report.pdf", "song.mp3")) assertFalse(n, CloudRules.shouldSkip(n))
    }

    private fun lf(rel: String, size: Long) = LocalFile(rel, File("/x/$rel"), size)

    @Test fun compareGroupsFiles() {
        val l = listOf(lf("same.txt", 3), lf("missing.txt", 5), lf("diff.txt", 7), lf("sizeDiff.bin", 10), lf("nomd5.txt", 2))
        val r = listOf(
            RemoteFile("same.txt", "1", 3, "h-same.txt", false), RemoteFile("diff.txt", "2", 7, "other", false),
            RemoteFile("sizeDiff.bin", "4", 99, "x", false), RemoteFile("only.txt", "5", 1, "q", false),
            RemoteFile("doc", "6", null, null, true), RemoteFile("nomd5.txt", "7", 2, null, false),
        )
        val res = CloudRules.compare(l, r, { "h-" + it.rel })
        assertEquals(listOf("same.txt", "nomd5.txt"), res.same.map { it.rel })
        assertEquals(listOf("missing.txt"), res.missing.map { it.rel })
        assertEquals(listOf("diff.txt", "sizeDiff.bin"), res.different.map { it.first.rel })
        assertEquals(listOf("only.txt", "doc"), res.cloudOnly.map { it.rel })
    }

    @Test fun nativeDocIsNeverTheSame() {
        val res = CloudRules.compare(listOf(lf("a", 1)), listOf(RemoteFile("a", "1", null, null, true)), { "" })
        assertEquals(1, res.missing.size)
    }

    @Test fun enumerateSkipsJunkAndHidden() {
        val dir = java.nio.file.Files.createTempDirectory("moe_cloud").toFile()
        try {
            File(dir, "sub").mkdirs()
            File(dir, ".cache").mkdirs()
            File(dir, "a.txt").writeText("x")
            File(dir, "sub/b.txt").writeText("yy")
            File(dir, "~\$t.docx").writeText("z")
            File(dir, "p.part").writeText("z")
            File(dir, ".cache/c.txt").writeText("z")
            val scan = CloudRules.enumerateLocal(dir)
            assertEquals(listOf("a.txt", "sub/b.txt"), scan.files.map { it.rel }.sorted())
            assertTrue(scan.skipped >= 3)
            assertEquals(MessageDigest.getInstance("MD5").digest("x".toByteArray()).joinToString("") { "%02x".format(it) }, CloudRules.md5(File(dir, "a.txt")))
        } finally {
            dir.deleteRecursively()
        }
    }

    @Test fun pkceAndAuthUrl() {
        val (v, c) = Pkce.newPair()
        assertTrue(v.length >= 43)
        assertEquals(c, Pkce.b64Url(MessageDigest.getInstance("SHA-256").digest(v.toByteArray())))
        assertFalse(c.contains('='))
        assertTrue(Pkce.newState() != Pkce.newState())
        val u = OAuth.buildAuthUrl("cid", "http://127.0.0.1:5000/", CloudRules.SCOPE_FULL, "chal", "st")
        assertTrue(u.startsWith("https://accounts.google.com/"))
        assertTrue(u.contains("code_challenge_method=S256") && u.contains("state=st"))
        assertTrue(u.contains("redirect_uri=http%3A%2F%2F127.0.0.1%3A5000%2F"))
    }

    @Test fun requestLineParsing() {
        val q = LoopbackReceiver.parseRequestLine("GET /?state=abc&code=4%2F0AX HTTP/1.1")!!
        assertEquals("abc", q["state"])
        assertEquals("4/0AX", q["code"])
        assertNull(LoopbackReceiver.parseRequestLine("POST / HTTP/1.1"))
        assertNull(LoopbackReceiver.parseRequestLine("GET /favicon.ico HTTP/1.1"))
    }

    private fun get(url: String): Int {
        val c = URL(url).openConnection() as java.net.HttpURLConnection
        return try { c.responseCode } finally { c.disconnect() }
    }

    @Test fun loopbackIgnoresForeignState() {
        LoopbackReceiver().use { rx ->
            var result: Map<String, String>? = null
            val t = Thread { result = rx.await(10_000, "GOOD") }
            t.start()
            assertEquals(404, get(rx.redirectUri + "?code=EVIL&state=BAD"))
            assertEquals(404, get(rx.redirectUri + "favicon.ico"))
            assertEquals(200, get(rx.redirectUri + "?code=OK&state=GOOD"))
            t.join(5000)
            assertEquals("OK", result!!["code"])
        }
    }

    @Test fun tokenParsing() {
        val t = OAuth.parseTokens("{\"access_token\":\"a\",\"expires_in\":100}", "old", 0L)
        assertEquals("a", t.access)
        assertEquals("old", t.refresh)
        assertEquals(100_000L, t.expiresAt)
        try {
            OAuth.parseTokens("{\"error\":\"invalid_grant\"}", null)
            throw AssertionError("ожидалась ошибка")
        } catch (e: CloudException) {
            assertEquals("invalid_grant", e.kind)
        }
    }

    @Test fun uploadSessionHostCheck() {
        assertTrue(DriveClient.isAllowedSession("https://www.googleapis.com/upload/drive/v3/files?upload_id=1"))
        for (u in listOf("https://evil.example.com/upload", "http://www.googleapis.com/x", "https://googleapis.com.evil.com/x", "https://evilgoogleapis.com/x"))
            assertFalse(u, DriveClient.isAllowedSession(u))
    }

    @Test fun quotaStopsUpload() {
        val e = DriveClient.mapError(403, "{\"error\":{\"errors\":[{\"reason\":\"storageQuotaExceeded\"}]}}")
        assertEquals("quota", e.kind)
    }

    @Test fun configRoundTrip() {
        val c = CloudConfig(arrayListOf(SyncPair("p1", "$root/DCIM", id, "DCIM", true)), false)
        val back = CloudConfig.parse(c.toJson())
        assertEquals(1, back.pairs.size)
        assertEquals("$root/DCIM", back.pairs[0].localPath)
        assertTrue(back.pairs[0].auto)
        assertFalse(back.wifiOnly)
        assertEquals(0, CloudConfig.parse("{\"pairs\":[{\"id\":\"x\",\"path\":\"/a\",\"rid\":\"root\"}]}").pairs.size)
    }

    private class Fake : Transport {
        val calls = ArrayList<Pair<String, String>>()
        var fail503 = 1
        override fun send(method: String, url: String, headers: Map<String, String>, body: ByteArray?): HttpResp {
            calls.add(method to url)
            if (fail503 > 0 && url.contains("uploadType=multipart")) {
                fail503--
                return HttpResp(503, emptyMap(), "{}".toByteArray())
            }
            val json = when {
                url.contains("/files?q=") -> "{\"files\":[{\"id\":\"f1\",\"name\":\"a.txt\",\"mimeType\":\"text/plain\",\"size\":\"1\",\"md5Checksum\":\"abc\"},{\"id\":\"d1\",\"name\":\"sub\",\"mimeType\":\"application/vnd.google-apps.folder\"}]}"
                url.contains("uploadType=multipart") || url.contains("files?fields=id") -> "{\"id\":\"new1\"}"
                else -> "{}"
            }
            return HttpResp(200, emptyMap(), json.toByteArray())
        }
    }

    @Test fun listAndUploadNeverDelete() {
        val f = Fake()
        val drive = DriveClient(f, { "tok" }, { })
        val (files, folders) = drive.listTree(id)
        assertTrue(files.any { it.rel == "a.txt" })
        assertTrue(folders.containsKey("sub"))
        val dir = java.nio.file.Files.createTempDirectory("moe_up").toFile()
        try {
            val p = File(dir, "n.txt")
            p.writeText("hello")
            assertEquals("new1", drive.uploadNew(p, "n.txt", id))
            assertEquals(2, f.calls.count { it.second.contains("uploadType=multipart") })
        } finally {
            dir.deleteRecursively()
        }
        assertTrue(f.calls.none { it.first == "DELETE" || it.first == "PATCH" || it.first == "PUT" })
    }

    @Test fun engineCreatesFoldersOnce() {
        val f = Fake()
        f.fail503 = 0
        val engine = SyncEngine(DriveClient(f, { "tok" }, { }))
        val dir = java.nio.file.Files.createTempDirectory("moe_eng").toFile()
        try {
            File(dir, "x.txt").writeText("1")
            File(dir, "y.txt").writeText("2")
            val pair = SyncPair("p", dir.path, id, "n", false)
            val files = listOf(LocalFile("deep/er/x.txt", File(dir, "x.txt"), 1), LocalFile("deep/er/y.txt", File(dir, "y.txt"), 1))
            val rep = engine.upload(pair, files, hashMapOf("" to id))
            assertEquals(2, rep.uploaded)
            assertEquals(2, f.calls.count { it.second.contains("files?fields=id") })
        } finally {
            dir.deleteRecursively()
        }
    }

    @Test fun donutBuild() {
        val items = (1..14).map { SliceItem("f$it", it * 100L, it % 2 == 0) } + SliceItem("zero", 0, false)
        val s = Donut.build(items, 10)
        assertEquals(11, s.size)
        assertEquals("f14", s[0].label)
        assertEquals(-1, s.last().colorIndex)
        assertTrue(s.last().label.startsWith("Прочее"))
        assertEquals(1.0, s.sumOf { it.fraction }, 1e-9)
        assertTrue(s.sumOf { it.sweep } <= 360.0)
        assertTrue(Donut.build(emptyList()).isEmpty())
        val one = Donut.build(listOf(SliceItem("only", 5, true)))
        assertEquals(1, one.size)
        assertTrue(one[0].sweep < 360.0)
    }

    @Test fun hints() {
        assertTrue(FolderHints.describe("DCIM", true).contains("камеры"))
        assertTrue(FolderHints.describe("x.apk", false).contains("Установочный"))
        assertEquals("Папка.", FolderHints.describe("Unknown", true))
    }
}
