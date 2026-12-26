package io.github.feluminais.reelcabin.net

/**
 * The only names a playback at a lower quality is made of. A name from the server or a player is one of these or refused,
 * so none is ever joined to a route or a URL.
 *
 * Keep in step with QualityNames in QualityApi.cs.
 */
internal object QualityNames {
    const val PLAYLIST = "index.m3u8"
    const val INIT = "init.mp4"

    // One spelling for each number: "007" is not a name the playlist has.
    private const val NUMBER = "(?:0|[1-9][0-9]{0,5})"
    private val SESSION = Regex("[A-Za-z0-9]{1,64}")
    private val PART = Regex("""$NUMBER\.m4s""")
    private val SUBTITLE = Regex("""$NUMBER\.(?:ass|srt|sup|mks)""")

    /** Whether this can be the name of a playback: letters and digits, so it is only ever one part of a route. */
    fun isSession(name: String): Boolean = SESSION.matches(name)

    /** "12.m4s". */
    fun isPart(name: String): Boolean = PART.matches(name)

    /** "0.ass". */
    fun isSubtitle(name: String): Boolean = SUBTITLE.matches(name)
}

/**
 * Checks the playlist of a playback at a lower quality before a player gets it. A player follows whatever a playlist
 * names, to any host or file, so only the lines a server of ours writes go through.
 *
 * Keep in step with QualityPlaylist.cs.
 */
internal object QualityPlaylist {
    private const val START = "#EXTM3U"
    private const val LENGTH = "#EXTINF:"
    private val KNOWN = setOf(
        "#EXT-X-PLAYLIST-TYPE:VOD",
        "#EXT-X-INDEPENDENT-SEGMENTS",
        "#EXT-X-MAP:URI=\"${QualityNames.INIT}\"",
        "#EXT-X-ENDLIST",
    )
    private val NUMBERS = listOf("#EXT-X-VERSION:", "#EXT-X-TARGETDURATION:", "#EXT-X-MEDIA-SEQUENCE:")
    private val NUMBER = Regex("""[0-9]+(?:\.[0-9]+)?""")

    /** The same playlist, or null when any line of it is something else. */
    fun check(playlist: String): String? {
        val lines = playlist.split('\n').map { it.trimEnd('\r') }
        if (lines.first() != START) return null
        val rest = lines.drop(1).filter { it.isNotEmpty() }
        return if (rest.all(::isSafe)) (listOf(START) + rest).joinToString("") { "$it\n" } else null
    }

    private fun isSafe(line: String): Boolean =
        QualityNames.isPart(line) ||
            line in KNOWN ||
            NUMBERS.any { line.startsWith(it) && NUMBER.matches(line.substring(it.length)) } ||
            line.startsWith(LENGTH) && line.endsWith(',') && NUMBER.matches(line.substring(LENGTH.length, line.length - 1))
}
