package io.github.feluminais.reelcabin.player

import kotlinx.serialization.Serializable
import java.util.IllformedLocaleException
import java.util.Locale
import java.util.MissingResourceException

/** Languages to prefer at startup. Null leaves the built-in player's track selection in charge. */
@Serializable
public data class PlaybackTracks(val audioLanguage: String? = null, val subtitles: String? = null) {
    internal fun mpvOptions(): Map<String, String> = buildMap {
        put("aid", "auto")
        put("alang", languageCode(audioLanguage).orEmpty())
        put("sid", if (subtitles == OFF) "no" else "auto")
        val language = languageCode(subtitles).takeUnless { subtitles == ON || subtitles == OFF }
        put("slang", language.orEmpty())
        put("subs-fallback", if (subtitles == ON || language != null) "yes" else "default")
    }

    /**
     * The number of the one of [inside] that the player would show by itself if they were in the file it opens, by the
     * rules [mpvOptions] gives it. Null for none.
     */
    internal fun subtitleAmong(inside: List<InsideSubtitle>): Int? {
        if (subtitles == OFF) return null
        val language = languageCode(subtitles).takeUnless { subtitles == ON }
        val inLanguage = if (language == null) -1 else inside.indexOfFirst { sameLanguage(it.language, language) }
        val best = if (inLanguage >= 0) inLanguage else inside.indexOfFirst { it.isDefault }
        // With a choice made, any subtitle is better than none.
        val index = if (best < 0 && (subtitles == ON || language != null)) 0 else best
        return (index + 1).takeIf { it in 1..inside.size }
    }

    public companion object {
        public const val ON: String = "on"
        public const val OFF: String = "off"

        /** Whether two codes, such as "uk" and "ukr", name one language. */
        internal fun sameLanguage(one: String?, other: String?): Boolean {
            val code = threeLetters(one) ?: return false
            return code == threeLetters(other)
        }

        private fun threeLetters(code: String?): String? {
            val short = code?.lowercase(Locale.ROOT)?.substringBefore('-') ?: return null
            BIBLIOGRAPHIC[short]?.let { return it }
            return try {
                Locale.Builder().setLanguage(short).build().isO3Language.ifEmpty { null }
            } catch (_: IllformedLocaleException) {
                null
            } catch (_: MissingResourceException) {
                short
            }
        }

        // The codes video files use for languages that have two. Java knows only the others.
        private val BIBLIOGRAPHIC = mapOf(
            "alb" to "sqi", "arm" to "hye", "baq" to "eus", "bur" to "mya", "chi" to "zho", "cze" to "ces", "dut" to "nld",
            "fre" to "fra", "geo" to "kat", "ger" to "deu", "gre" to "ell", "ice" to "isl", "mac" to "mkd", "may" to "msa",
            "per" to "fas", "rum" to "ron", "slo" to "slk", "tib" to "bod", "wel" to "cym",
        )

        private fun languageCode(code: String?): String? =
            code?.lowercase(Locale.ROOT)?.takeIf {
                it.length in 2..3 && it.all { char -> char in 'a'..'z' } && it != "ru" && it != "rus"
            }
    }
}
