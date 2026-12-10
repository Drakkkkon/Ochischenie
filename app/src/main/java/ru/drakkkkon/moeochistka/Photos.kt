package ru.drakkkkon.moeochistka

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Color
import android.media.ExifInterface
import java.io.File
import java.io.FileOutputStream

/** Работа с фотографиями: «отпечаток» для поиска похожих и сжатие JPEG. */
object Photos {
    val IMAGE_EXT = setOf("jpg", "jpeg", "png", "webp")

    class Sig(val hash: Long, val w: Int, val h: Int)

    private fun lum(p: Int): Int = (Color.red(p) * 299 + Color.green(p) * 587 + Color.blue(p) * 114) / 1000

    /** dHash 9x8: сравнение соседних пикселей по яркости. Устойчив к сжатию и небольшим правкам. */
    fun signature(f: File): Sig? {
        return try {
            val o = BitmapFactory.Options()
            o.inJustDecodeBounds = true
            BitmapFactory.decodeFile(f.path, o)
            val w = o.outWidth
            val h = o.outHeight
            if (w <= 0 || h <= 0) return null
            var s = 1
            while (w / (s * 2) >= 64 && h / (s * 2) >= 64) s *= 2
            val o2 = BitmapFactory.Options()
            o2.inSampleSize = s
            val b = BitmapFactory.decodeFile(f.path, o2) ?: return null
            val sm = Bitmap.createScaledBitmap(b, 9, 8, true)
            if (sm !== b) b.recycle()
            var hash = 0L
            var bit = 0
            for (y in 0 until 8) for (x in 0 until 8) {
                if (lum(sm.getPixel(x, y)) > lum(sm.getPixel(x + 1, y))) hash = hash or (1L shl bit)
                bit++
            }
            sm.recycle()
            Sig(hash, w, h)
        } catch (e: Throwable) {
            null
        }
    }

    fun similar(a: Sig, b: Sig): Boolean {
        if (java.lang.Long.bitCount(a.hash xor b.hash) > 6) return false
        val ra = a.w.toDouble() / a.h
        val rb = b.w.toDouble() / b.h
        return Math.abs(ra - rb) / ra < 0.03
    }

    private val EXIF_TAGS = listOf(
        ExifInterface.TAG_ORIENTATION, ExifInterface.TAG_DATETIME, ExifInterface.TAG_DATETIME_ORIGINAL,
        ExifInterface.TAG_MAKE, ExifInterface.TAG_MODEL, ExifInterface.TAG_GPS_LATITUDE, ExifInterface.TAG_GPS_LATITUDE_REF,
        ExifInterface.TAG_GPS_LONGITUDE, ExifInterface.TAG_GPS_LONGITUDE_REF, ExifInterface.TAG_GPS_ALTITUDE,
        ExifInterface.TAG_GPS_ALTITUDE_REF, ExifInterface.TAG_EXPOSURE_TIME, ExifInterface.TAG_F_NUMBER,
        ExifInterface.TAG_ISO_SPEED_RATINGS
    )

    /**
     * Пережимает JPEG (длинная сторона до 2560 пикселей, качество 82). Оригинал уходит в корзину приложения
     * (или удаляется, если forever), на его месте остаётся сжатая копия с теми же датой и основными метаданными.
     * Возвращает сэкономленные байты или -1, если сжимать не стоит или не получилось.
     */
    fun compress(ctx: Context, f: File, forever: Boolean): Long {
        var tmp: File? = null
        var side: File? = null
        if (!Scanner.Guard(ctx).ok(f) || !f.isFile) return -1
        try {
            val before = f.length()
            val o = BitmapFactory.Options()
            o.inJustDecodeBounds = true
            BitmapFactory.decodeFile(f.path, o)
            if (o.outWidth <= 0 || o.outHeight <= 0) return -1
            var s = 1
            while (maxOf(o.outWidth, o.outHeight) / s > 2560 * 2) s *= 2
            val o2 = BitmapFactory.Options()
            o2.inSampleSize = s
            var bmp = BitmapFactory.decodeFile(f.path, o2) ?: return -1
            val longSide = maxOf(bmp.width, bmp.height)
            if (longSide > 2560) {
                val k = 2560.0 / longSide
                val scaled = Bitmap.createScaledBitmap(bmp, Math.round(bmp.width * k).toInt(), Math.round(bmp.height * k).toInt(), true)
                if (scaled !== bmp) bmp.recycle()
                bmp = scaled
            }
            tmp = File(ctx.cacheDir, "compress_" + System.nanoTime() + ".jpg")
            FileOutputStream(tmp).use { bmp.compress(Bitmap.CompressFormat.JPEG, 82, it) }
            bmp.recycle()
            if (tmp.length() <= 0 || tmp.length() > before * 0.85) {
                tmp.delete()
                return -1
            }
            try {
                val src = ExifInterface(f.path)
                val dst = ExifInterface(tmp.path)
                for (t in EXIF_TAGS) src.getAttribute(t)?.let { dst.setAttribute(t, it) }
                dst.setAttribute(ExifInterface.TAG_ORIENTATION, src.getAttribute(ExifInterface.TAG_ORIENTATION) ?: "1")
                dst.saveAttributes()
            } catch (e: Exception) {
            }
            val stamp = f.lastModified()
            val after = tmp.length()
            // рядом с оригиналом (тот же носитель), чтобы подмена была быстрой
            side = File(f.parentFile, ".compress_" + System.nanoTime() + ".tmp")
            tmp.inputStream().use { i -> side.outputStream().use { out -> i.copyTo(out) } }
            tmp.delete()
            if (side.length() != after) {
                side.delete()
                return -1
            }
            val moved = if (forever) f.delete() else Trash.moveIn(ctx, f)
            if (!moved) {
                side.delete()
                return -1
            }
            if (!side.renameTo(f)) {
                side.inputStream().use { i -> f.outputStream().use { out -> i.copyTo(out) } }
                side.delete()
            }
            f.setLastModified(stamp)
            return before - after
        } catch (e: Throwable) {
            tmp?.delete()
            side?.delete()
            return -1
        }
    }
}
