package com.lexjunior.lexalerts.domain.parser

import android.content.Context
import java.io.File
import java.util.Locale

data class PeruvianDictionaryData(
    val phrases: Map<String, String>,
    val dottedAbbreviations: Map<String, String>,
    val ambiguousYapeTruncations: Set<String>,
    val exactWords: Map<String, String>
)

/**
 * Carga y consulta el diccionario fonético peruano (`assets/pronunciation_pe.json`)
 * sin dependencias de `org.json` para funcionar igual en Android y pruebas unitarias JVM.
 */
object PeruvianSpeechDictionary {

    private const val ASSET_NAME = "pronunciation_pe.json"
    private val ES_PE = Locale("es", "PE")

    @Volatile
    private var cached: PeruvianDictionaryData? = null

    fun initFromAssets(context: Context) {
        if (cached != null) return
        val raw = runCatching {
            context.assets.open(ASSET_NAME).bufferedReader(Charsets.UTF_8).use { it.readText() }
        }.getOrNull() ?: return
        cached = parseJson(raw)
    }

    fun get(): PeruvianDictionaryData {
        cached?.let { return it }
        synchronized(this) {
            cached?.let { return it }
            val raw = loadFallbackRaw()
            val parsed = if (raw != null) parseJson(raw) else emptyData()
            cached = parsed
            return parsed
        }
    }

    fun exactWordCount(): Int = get().exactWords.size

    fun foldForLookup(token: String): String {
        val sb = StringBuilder(token.length)
        for (ch in token.lowercase(ES_PE)) {
            when (ch) {
                'á', 'à', 'ä', 'â' -> sb.append('a')
                'é', 'è', 'ë', 'ê' -> sb.append('e')
                'í', 'ì', 'ï', 'î' -> sb.append('i')
                'ó', 'ò', 'ö', 'ô' -> sb.append('o')
                'ú', 'ù', 'ü', 'û' -> sb.append('u')
                else -> sb.append(ch)
            }
        }
        return sb.toString()
    }

    internal fun emptyData() = PeruvianDictionaryData(
        phrases = emptyMap(),
        dottedAbbreviations = emptyMap(),
        ambiguousYapeTruncations = emptySet(),
        exactWords = emptyMap()
    )

    private fun loadFallbackRaw(): String? {
        val classpathStream = PeruvianSpeechDictionary::class.java.classLoader
            ?.getResourceAsStream(ASSET_NAME)
        if (classpathStream != null) {
            return runCatching {
                classpathStream.bufferedReader(Charsets.UTF_8).use { it.readText() }
            }.getOrNull()
        }

        val candidates = listOf(
            File("src/main/assets/$ASSET_NAME"),
            File("app/src/main/assets/$ASSET_NAME"),
            File("LexAlerts/app/src/main/assets/$ASSET_NAME")
        )
        val found = candidates.firstOrNull { it.isFile && it.canRead() } ?: return null
        return runCatching { found.readText(Charsets.UTF_8) }.getOrNull()
    }

    internal fun parseJson(raw: String): PeruvianDictionaryData {
        val reader = MiniJsonReader(raw)
        val root = reader.readRootObject()
        val phrases = root.objectMap("phrases")
        val dotted = root.objectMap("dotted_abbreviations")
        val truncs = root.stringList("ambiguous_yape_truncations").toSet()
        val exact = root.objectMap("exact_words")
        return PeruvianDictionaryData(
            phrases = phrases,
            dottedAbbreviations = dotted,
            ambiguousYapeTruncations = truncs,
            exactWords = exact
        )
    }

    private fun Map<String, Any?>.objectMap(key: String): Map<String, String> {
        val rawMap = this[key] as? Map<*, *> ?: return emptyMap()
        val out = LinkedHashMap<String, String>(rawMap.size)
        for ((k, v) in rawMap) {
            if (k is String && v is String && k.isNotBlank() && v.isNotBlank()) {
                out[foldForLookup(k)] = v
            }
        }
        return out
    }

    private fun Map<String, Any?>.stringList(key: String): List<String> {
        val rawList = this[key] as? List<*> ?: return emptyList()
        return rawList.mapNotNull { (it as? String)?.takeIf(String::isNotBlank)?.let(::foldForLookup) }
    }

    private class MiniJsonReader(private val src: String) {
        private var pos = 0

        fun readRootObject(): Map<String, Any?> {
            skipWhitespace()
            if (pos >= src.length || src[pos] != '{') return emptyMap()
            return readObject()
        }

        private fun readValue(): Any? {
            skipWhitespace()
            if (pos >= src.length) return null
            return when (val ch = src[pos]) {
                '{' -> readObject()
                '[' -> readArray()
                '"' -> readString()
                't', 'f' -> readBoolean()
                'n' -> readNull()
                else -> if (ch == '-' || ch.isDigit()) readNumberText() else null
            }
        }

        private fun readObject(): Map<String, Any?> {
            pos++ // '{'
            val map = LinkedHashMap<String, Any?>()
            skipWhitespace()
            if (pos < src.length && src[pos] == '}') {
                pos++
                return map
            }
            while (pos < src.length) {
                skipWhitespace()
                if (pos >= src.length || src[pos] != '"') break
                val key = readString()
                skipWhitespace()
                if (pos >= src.length || src[pos] != ':') break
                pos++
                val value = readValue()
                map[key] = value
                skipWhitespace()
                if (pos < src.length && src[pos] == ',') {
                    pos++
                } else if (pos < src.length && src[pos] == '}') {
                    pos++
                    break
                } else {
                    break
                }
            }
            return map
        }

        private fun readArray(): List<Any?> {
            pos++ // '['
            val list = ArrayList<Any?>()
            skipWhitespace()
            if (pos < src.length && src[pos] == ']') {
                pos++
                return list
            }
            while (pos < src.length) {
                list.add(readValue())
                skipWhitespace()
                if (pos < src.length && src[pos] == ',') {
                    pos++
                } else if (pos < src.length && src[pos] == ']') {
                    pos++
                    break
                } else {
                    break
                }
            }
            return list
        }

        private fun readString(): String {
            pos++ // opening '"'
            val sb = StringBuilder()
            while (pos < src.length) {
                val ch = src[pos++]
                when (ch) {
                    '"' -> return sb.toString()
                    '\\' -> {
                        if (pos >= src.length) break
                        when (val esc = src[pos++]) {
                            '"', '\\', '/' -> sb.append(esc)
                            'b' -> sb.append('\b')
                            'f' -> sb.append('\u000C')
                            'n' -> sb.append('\n')
                            'r' -> sb.append('\r')
                            't' -> sb.append('\t')
                            'u' -> {
                                if (pos + 4 <= src.length) {
                                    val hex = src.substring(pos, pos + 4)
                                    hex.toIntOrNull(16)?.let { sb.append(it.toChar()) }
                                    pos += 4
                                }
                            }
                            else -> sb.append(esc)
                        }
                    }
                    else -> sb.append(ch)
                }
            }
            return sb.toString()
        }

        private fun readBoolean(): Boolean {
            return if (src.startsWith("true", pos)) {
                pos += 4
                true
            } else {
                pos += 5
                false
            }
        }

        private fun readNull(): Any? {
            pos += 4
            return null
        }

        private fun readNumberText(): String {
            val start = pos
            while (pos < src.length && (src[pos].isDigit() || src[pos] in "+-.eE")) {
                pos++
            }
            return src.substring(start, pos)
        }

        private fun skipWhitespace() {
            while (pos < src.length && src[pos].isWhitespace()) {
                pos++
            }
        }
    }
}
