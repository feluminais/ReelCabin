package io.github.feluminais.reelcabin.player

import kotlinx.serialization.Serializable
import java.util.Locale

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

    public companion object {
        public const val ON: String = "on"
        public const val OFF: String = "off"

        private fun languageCode(code: String?): String? =
            code?.lowercase(Locale.ROOT)?.takeIf {
                it.length in 2..3 && it.all { char -> char in 'a'..'z' } && it != "ru" && it != "rus"
            }
    }
}
