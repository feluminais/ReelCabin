package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.net.MediaAudioTrack
import io.github.feluminais.reelcabin.net.MediaInfoReply
import io.github.feluminais.reelcabin.net.MediaSubtitleTrack
import io.github.feluminais.reelcabin.player.PlaybackTracks

/**
 * One language to pick. [code] is as in [PlaybackTracks]. [detail] is the track's own name and kind. [isDefault]: it plays
 * when nothing is picked.
 */
public data class TrackChoice(val code: String?, val detail: String? = null, val isDefault: Boolean = false)

/**
 * What a title's file offers, one entry a language. Null stands for a list the file didn't give: then every language is
 * offered. Subtitles have [PlaybackTracks.OFF] first.
 *
 * Keep in step with TitleTracksViewModel.cs.
 */
public class TrackChoices(public val audio: List<TrackChoice>?, public val subtitles: List<TrackChoice>?) {
    public companion object {
        public fun of(info: MediaInfoReply?, defaults: PlaybackTracks): TrackChoices =
            TrackChoices(audioOf(info, defaults.audioLanguage), subtitlesOf(info, defaults.subtitles))

        private fun audioOf(info: MediaInfoReply?, wanted: String?): List<TrackChoice>? {
            val tracks = info?.audioTracks.orEmpty().filter { offered(it.language) }.distinctBy { it.language?.lowercase() }
            if (tracks.isEmpty()) return null
            val plays = tracks.firstOrNull { it.language.equals(wanted, ignoreCase = true) }
                ?: tracks.firstOrNull { it.isDefault }
                ?: tracks.first()
            return tracks.map { TrackChoice(codeOf(it.language), detailOf(it), it == plays) }
        }

        private fun subtitlesOf(info: MediaInfoReply?, wanted: String?): List<TrackChoice>? {
            if (info == null || (!info.probedWithFfprobe && info.subtitleTracks.isEmpty())) return null
            val tracks = info.subtitleTracks.filter { offered(it.language) }.distinctBy { it.language?.lowercase() }
            val marked = tracks.firstOrNull { it.isDefault }
            val plays = when (wanted) {
                PlaybackTracks.OFF -> null
                PlaybackTracks.ON -> marked ?: tracks.firstOrNull()
                else -> tracks.firstOrNull { it.language.equals(wanted, ignoreCase = true) } ?: marked
            }
            return listOf(TrackChoice(PlaybackTracks.OFF, isDefault = plays == null)) +
                tracks.map { TrackChoice(codeOf(it.language), detailOf(it), it == plays) }
        }

        private fun offered(language: String?) = !language.isNullOrEmpty() && !language.equals("ru", ignoreCase = true)

        private fun codeOf(language: String?) = language.orEmpty().lowercase()

        private fun detailOf(track: MediaAudioTrack) = joined(
            track.title,
            MediaFacts.channels(track.channels, track.channelLayout),
            EXTERNAL.takeIf { track.isExternal },
        )

        private fun detailOf(track: MediaSubtitleTrack) =
            joined(track.title, FORCED.takeIf { track.isForced }, EXTERNAL.takeIf { track.isExternal })

        private fun joined(vararg parts: String?) = parts.filterNot { it.isNullOrBlank() }.joinToString(" · ").ifEmpty { null }

        internal const val EXTERNAL = "external"
        internal const val FORCED = "forced"
    }
}
