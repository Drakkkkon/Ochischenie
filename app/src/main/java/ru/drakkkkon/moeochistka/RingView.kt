package ru.drakkkkon.moeochistka

import android.animation.ValueAnimator
import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.RectF
import android.view.View

class RingView(context: Context) : View(context) {
    private val track = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        color = Color.parseColor("#DCE5F3")
    }
    private val arc = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeCap = Paint.Cap.ROUND
        color = Color.parseColor("#1F6FEB")
    }
    private val rect = RectF()

    var progress: Float = 0f
        set(value) {
            field = value
            invalidate()
        }

    fun animateTo(target: Float) {
        ValueAnimator.ofFloat(0f, target).apply {
            duration = 900
            addUpdateListener { progress = it.animatedValue as Float }
            start()
        }
    }

    override fun onDraw(canvas: Canvas) {
        val w = 22f * resources.displayMetrics.density
        track.strokeWidth = w
        arc.strokeWidth = w
        val pad = w / 2f + 2f
        rect.set(pad, pad, width - pad, height - pad)
        canvas.drawArc(rect, 0f, 360f, false, track)
        canvas.drawArc(rect, -90f, 360f * progress, false, arc)
    }
}
