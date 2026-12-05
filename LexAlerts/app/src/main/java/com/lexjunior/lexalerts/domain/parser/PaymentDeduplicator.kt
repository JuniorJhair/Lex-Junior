package com.lexjunior.lexalerts.domain.parser

import java.util.LinkedHashMap

class PaymentDeduplicator(
    private val windowMs: Long = 45_000L,
    private val maxEntries: Int = 256
) {
    private val recentFingerprints = object : LinkedHashMap<String, Long>(64, 0.75f, true) {
        override fun removeEldestEntry(eldest: MutableMap.MutableEntry<String, Long>?): Boolean =
            size > maxEntries
    }

    @Synchronized
    fun shouldAccept(fingerprint: String, nowMs: Long = System.currentTimeMillis()): Boolean {
        val iterator = recentFingerprints.entries.iterator()
        while (iterator.hasNext()) {
            val entry = iterator.next()
            if (nowMs - entry.value > windowMs) {
                iterator.remove()
            }
        }

        val previous = recentFingerprints[fingerprint]
        if (previous != null && (nowMs - previous) <= windowMs) {
            return false
        }
        recentFingerprints[fingerprint] = nowMs
        return true
    }

    @Synchronized
    fun clear() {
        recentFingerprints.clear()
    }
}
