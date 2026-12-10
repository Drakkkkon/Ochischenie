package ru.drakkkkon.moeochistka

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class PolicyTest {
    private val root = "/storage/emulated/0"
    private val own = listOf("/data/user/0/ru.drakkkkon.moeochistka/cache")

    private fun ok(p: String) = Policy.canDelete(p, root, own)

    @Test fun systemPathsAreForbidden() {
        for (p in listOf("/system/bin/sh", "/data/data/com.app/files/db", "/proc/1", "/storage", "/", "/data/user/0/com.other/cache/x"))
            assertFalse(p, ok(p))
    }

    @Test fun rootAndStandardFoldersAreForbidden() {
        for (n in Policy.PROTECTED) assertFalse(n, ok("$root/$n"))
        assertFalse(ok(root))
    }

    @Test fun androidFolderOnlyAllowsAppCaches() {
        assertTrue(ok("$root/Android/data/com.app/cache"))
        assertTrue(ok("$root/Android/data/com.app/cache/img/1.tmp"))
        assertFalse(ok("$root/Android/data/com.app/files/save.db"))
        assertFalse(ok("$root/Android/data/com.app"))
        assertFalse(ok("$root/Android/obb/com.game/main.obb"))
        assertFalse(ok("$root/Android/media/com.app/x.jpg"))
        assertFalse(ok("$root/Android/data/cache"))
    }

    @Test fun ordinaryUserFilesInsideStandardFoldersAreAllowed() {
        assertTrue(ok("$root/Download/old.zip"))
        assertTrue(ok("$root/DCIM/.thumbnails/1.jpg"))
    }

    @Test fun ownCacheAllowedButNotItsParent() {
        assertTrue(ok("/data/user/0/ru.drakkkkon.moeochistka/cache/update.apk"))
        assertFalse(ok("/data/user/0/ru.drakkkkon.moeochistka/files/x"))
        assertFalse(ok("/data/user/0/ru.drakkkkon.moeochistka"))
    }

    @Test fun pathTricksAreRejected() {
        assertFalse(ok("$root/../../system/bin"))
        assertFalse(ok("/storage/emulated/01/x"))
        assertFalse(ok("/storage/emulated/0evil/x"))
    }
}
