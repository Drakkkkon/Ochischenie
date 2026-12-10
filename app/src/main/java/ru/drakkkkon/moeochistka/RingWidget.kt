package ru.drakkkkon.moeochistka

import android.app.PendingIntent
import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProvider
import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.RectF
import android.os.Environment
import android.os.StatFs
import android.widget.RemoteViews

/** Виджет «Кольцо» для рабочего стола: занято/всего, по нажатию открывается приложение. */
class RingWidget : AppWidgetProvider() {
    override fun onUpdate(ctx: Context, mgr: AppWidgetManager, ids: IntArray) {
        val st = StatFs(Environment.getExternalStorageDirectory().path)
        val total = st.totalBytes
        val used = total - st.availableBytes
        val p = if (total > 0) used.toFloat() / total.toFloat() else 0f
        val bmp = Bitmap.createBitmap(300, 300, Bitmap.Config.ARGB_8888)
        val c = Canvas(bmp)
        val paint = Paint(Paint.ANTI_ALIAS_FLAG)
        paint.style = Paint.Style.STROKE
        paint.strokeWidth = 34f
        paint.color = Color.parseColor("#DCE5F3")
        val r = RectF(24f, 24f, 276f, 276f)
        c.drawArc(r, 0f, 360f, false, paint)
        paint.strokeCap = Paint.Cap.ROUND
        paint.color = Color.parseColor("#1F6FEB")
        c.drawArc(r, -90f, 360f * p, false, paint)
        val pi = PendingIntent.getActivity(
            ctx, 0, Intent(ctx, MainActivity::class.java),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )
        for (id in ids) {
            val v = RemoteViews(ctx.packageName, R.layout.widget_ring)
            v.setImageViewBitmap(R.id.ring, bmp)
            v.setTextViewText(R.id.used, fmt(used))
            v.setTextViewText(R.id.sub, "из ${fmt(total)}")
            v.setOnClickPendingIntent(R.id.root, pi)
            try {
                mgr.updateAppWidget(id, v)
            } catch (e: Exception) {
            }
        }
    }
}
