package com.lexjunior.lexalerts.network

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Color
import androidx.camera.core.ImageProxy
import com.google.zxing.BarcodeFormat
import com.google.zxing.BinaryBitmap
import com.google.zxing.DecodeHintType
import com.google.zxing.MultiFormatReader
import com.google.zxing.PlanarYUVLuminanceSource
import com.google.zxing.common.HybridBinarizer
import com.google.zxing.qrcode.QRCodeWriter
import java.io.File
import java.io.FileOutputStream

object QrCodeHelper {

    fun generateQrBitmap(content: String, sizePx: Int = 640): Bitmap? = runCatching {
        val matrix = QRCodeWriter().encode(content, BarcodeFormat.QR_CODE, sizePx, sizePx)
        val bitmap = Bitmap.createBitmap(sizePx, sizePx, Bitmap.Config.ARGB_8888)
        for (x in 0 until sizePx) {
            for (y in 0 until sizePx) {
                bitmap.setPixel(x, y, if (matrix.get(x, y)) Color.BLACK else Color.WHITE)
            }
        }
        bitmap
    }.getOrNull()

    fun saveQrPngToCache(
        context: Context,
        content: String,
        fileName: String = "yape_apoyo_lexjunior.png"
    ): File? = runCatching {
        val bitmap = generateQrBitmap(content, 720) ?: return null
        val dir = File(context.cacheDir, "exports").apply { mkdirs() }
        val target = File(dir, fileName)
        FileOutputStream(target).use { out ->
            bitmap.compress(Bitmap.CompressFormat.PNG, 100, out)
        }
        target
    }.getOrNull()

    fun decodeQrFromImageProxy(image: ImageProxy): String? {
        return decodeFormatsFromImageProxy(image, listOf(BarcodeFormat.QR_CODE))
    }

    fun decodeAnyBarcodeFromImageProxy(image: ImageProxy): String? {
        return decodeFormatsFromImageProxy(
            image,
            listOf(
                BarcodeFormat.EAN_13,
                BarcodeFormat.EAN_8,
                BarcodeFormat.UPC_A,
                BarcodeFormat.UPC_E,
                BarcodeFormat.CODE_128,
                BarcodeFormat.CODE_39,
                BarcodeFormat.ITF,
                BarcodeFormat.QR_CODE
            )
        )
    }

    private fun decodeFormatsFromImageProxy(image: ImageProxy, formats: List<BarcodeFormat>): String? {
        return try {
            val plane = image.planes.firstOrNull() ?: return null
            val buffer = plane.buffer
            val data = ByteArray(buffer.remaining())
            buffer.get(data)

            val width = image.width
            val height = image.height
            val source = PlanarYUVLuminanceSource(
                data,
                plane.rowStride.coerceAtLeast(width),
                height,
                0,
                0,
                width,
                height,
                false
            )
            val bitmap = BinaryBitmap(HybridBinarizer(source))
            val reader = MultiFormatReader().apply {
                setHints(
                    mapOf(
                        DecodeHintType.POSSIBLE_FORMATS to formats,
                        DecodeHintType.TRY_HARDER to true
                    )
                )
            }
            reader.decode(bitmap).text
        } catch (_: Exception) {
            null
        }
    }
}
