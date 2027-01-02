package io.github.feluminais.reelcabin.net

import kotlinx.serialization.KSerializer
import kotlinx.serialization.Serializable
import kotlinx.serialization.descriptors.PrimitiveKind
import kotlinx.serialization.descriptors.PrimitiveSerialDescriptor
import kotlinx.serialization.descriptors.SerialDescriptor
import kotlinx.serialization.encoding.Decoder
import kotlinx.serialization.encoding.Encoder
import kotlinx.serialization.json.Json

// The JSON the server's /api/v1 sends and takes. Keep in step with the C# records named after each class, whose
// samples are tests/fixtures/api/<Type>.json: ApiModelsTest decodes every one. Times and dates stay as the server's
// ISO-8601 text. Classes whose text holds a secret (a password, a token, an invite) are plain classes, so no
// toString prints it.

/** Reads what the server sends: keys this version doesn't know are skipped, and a missing nullable is null. */
public val ApiJson: Json = Json {
    ignoreUnknownKeys = true
    explicitNulls = false
}

/** An enum sent by name. A name this version doesn't know reads as [unknown]. */
public abstract class NamedEnumSerializer<E : Enum<E>>(
    name: String,
    private val members: List<E>,
    private val unknown: E,
) : KSerializer<E> {
    override val descriptor: SerialDescriptor = PrimitiveSerialDescriptor("io.github.feluminais.reelcabin.net.$name", PrimitiveKind.STRING)

    override fun serialize(encoder: Encoder, value: E) {
        encoder.encodeString(value.name)
    }

    override fun deserialize(decoder: Decoder): E {
        val name = decoder.decodeString()
        return members.firstOrNull { it != unknown && it.name == name } ?: unknown
    }
}

/** An enum sent as its number in the C# declaration. A number this version doesn't know reads as [unknown]. */
public abstract class NumberedEnumSerializer<E : Enum<E>>(
    name: String,
    private val members: List<E>,
    private val unknown: E,
    private val wire: (E) -> Int,
) : KSerializer<E> {
    override val descriptor: SerialDescriptor = PrimitiveSerialDescriptor("io.github.feluminais.reelcabin.net.$name", PrimitiveKind.INT)

    override fun serialize(encoder: Encoder, value: E) {
        encoder.encodeInt(wire(value))
    }

    override fun deserialize(decoder: Decoder): E {
        val number = decoder.decodeInt()
        return members.firstOrNull { it != unknown && wire(it) == number } ?: unknown
    }
}

// Enums sent by name.

@Serializable(with = ApiErrorCode.Serializer::class)
public enum class ApiErrorCode {
    NotFound,
    Unauthorized,
    InviteDead,
    WrongPassword,
    Locked,
    Disabled,
    PasswordTooShort,
    FileMissing,
    DriveUnavailable,
    StreamStopped,
    TooManyStreams,
    TooLarge,
    VersionMismatch,
    BadRequest,
    Busy,
    WrongCode,
    Unreachable,
    PasswordTooEasy,
    DownloadsOff,
    NameTaken,
    CollectionChanged,
    QualityBusy,
    Unknown,
    ;

    internal object Serializer : NamedEnumSerializer<ApiErrorCode>("ApiErrorCode", entries, Unknown)
}

@Serializable(with = ExtraKind.Serializer::class)
public enum class ExtraKind {
    Subtitle,
    Audio,
    Unknown,
    ;

    internal object Serializer : NamedEnumSerializer<ExtraKind>("ExtraKind", entries, Unknown)
}

@Serializable(with = MemberState.Serializer::class)
public enum class MemberState {
    Loading,
    Ready,
    Playing,
    Buffering,
    Ended,
    Unknown,
    ;

    internal object Serializer : NamedEnumSerializer<MemberState>("MemberState", entries, Unknown)
}

@Serializable(with = PartyCommandKind.Serializer::class)
public enum class PartyCommandKind {
    Play,
    Pause,
    Seek,
    Start,
    Continue,
    Next,
    Unknown,
    ;

    internal object Serializer : NamedEnumSerializer<PartyCommandKind>("PartyCommandKind", entries, Unknown)
}

@Serializable(with = PartyControl.Serializer::class)
public enum class PartyControl {
    Anyone,
    HostOnly,
    Unknown,
    ;

    internal object Serializer : NamedEnumSerializer<PartyControl>("PartyControl", entries, Unknown)
}

@Serializable(with = RatingSource.Serializer::class)
public enum class RatingSource {
    Tmdb,
    Imdb,
    Unknown,
    ;

    internal object Serializer : NamedEnumSerializer<RatingSource>("RatingSource", entries, Unknown)
}

@Serializable(with = SmallerCopyProgress.Serializer::class)
public enum class SmallerCopyProgress {
    Working,
    Ready,
    Failed,
    Unknown,
    ;

    internal object Serializer : NamedEnumSerializer<SmallerCopyProgress>("SmallerCopyProgress", entries, Unknown)
}

/** The metadata source that answered for a title. Flags on the server. One name per value here. */
@Serializable(with = TitleSource.Serializer::class)
public enum class TitleSource {
    None,
    Tmdb,
    Omdb,
    Unknown,
    ;

    internal object Serializer : NamedEnumSerializer<TitleSource>("TitleSource", entries, Unknown)
}

// Enums sent as numbers.

@Serializable(with = ApiService.Serializer::class)
public enum class ApiService(public val wire: Int) {
    Tmdb(0),
    Omdb(1),
    Unknown(-1),
    ;

    internal object Serializer : NumberedEnumSerializer<ApiService>("ApiService", entries, Unknown, ApiService::wire)
}

@Serializable(with = ImdbOrigin.Serializer::class)
public enum class ImdbOrigin(public val wire: Int) {
    Omdb(0),
    File(1),
    Unknown(-1),
    ;

    internal object Serializer : NumberedEnumSerializer<ImdbOrigin>("ImdbOrigin", entries, Unknown, ImdbOrigin::wire)
}

@Serializable(with = OnlineState.Serializer::class)
public enum class OnlineState(public val wire: Int) {
    Ok(0),
    Offline(1),
    NoKey(2),
    KeyRejected(3),
    TooShort(4),
    Limited(5),
    Failed(6),
    Unknown(-1),
    ;

    internal object Serializer : NumberedEnumSerializer<OnlineState>("OnlineState", entries, Unknown, OnlineState::wire)
}

@Serializable(with = SeasonRatingsIssue.Serializer::class)
public enum class SeasonRatingsIssue(public val wire: Int) {
    RefreshFailed(0),
    ImdbUnavailable(1),
    Unknown(-1),
    ;

    internal object Serializer :
        NumberedEnumSerializer<SeasonRatingsIssue>("SeasonRatingsIssue", entries, Unknown, SeasonRatingsIssue::wire)
}

@Serializable(with = TitleKind.Serializer::class)
public enum class TitleKind(public val wire: Int) {
    Movie(0),
    Show(1),
    Unknown(-1),
    ;

    internal object Serializer : NumberedEnumSerializer<TitleKind>("TitleKind", entries, Unknown, TitleKind::wire)
}

@Serializable(with = UnavailableReason.Serializer::class)
public enum class UnavailableReason(public val wire: Int) {
    Offline(0),
    NoKey(1),
    KeyRejected(2),
    ServerError(3),
    RateLimited(4),
    NotFound(5),
    Refused(6),
    Unknown(-1),
    ;

    internal object Serializer :
        NumberedEnumSerializer<UnavailableReason>("UnavailableReason", entries, Unknown, UnavailableReason::wire)
}

// Errors.

/** What a refusal carries. [tooEasy] narrows PasswordTooShort, which older clients know, to PasswordTooEasy. */
@Serializable
public data class ApiErrorBody(
    public val code: ApiErrorCode,
    public val tooEasy: Boolean = false,
    public val problem: MetadataProblem? = null,
) {
    /** The code as this version reads it. */
    public val meaning: ApiErrorCode
        get() = if (tooEasy && code == ApiErrorCode.PasswordTooShort) ApiErrorCode.PasswordTooEasy else code
}

@Serializable
public data class MetadataProblem(
    public val reason: UnavailableReason,
    public val service: ApiService? = null,
    public val retryAt: String? = null,
)

// Sessions and accounts.

@Serializable
public data class PingReply(public val version: Int)

/** A null [password] asks which form to show: the refusal says whether the account has one. */
@Serializable
public class RedeemRequest(
    public val code: String? = null,
    public val password: String? = null,
    public val deviceName: String? = null,
)

@Serializable
public class SignInRequest(
    public val name: String? = null,
    public val password: String? = null,
    public val deviceName: String? = null,
)

@Serializable
public class ChangePasswordRequest(
    public val current: String? = null,
    public val next: String? = null,
)

@Serializable
public data class RenameAccountRequest(
    public val name: String,
)

/** [token] is the device's from here on. [name] is the account's, as the owner set it. */
@Serializable
public class SessionReply(
    public val token: String,
    public val name: String,
)

@Serializable
public data class MeReply(
    public val name: String,
    public val ownerName: String,
    public val canDownload: Boolean = true,
)

// Pairing. Every number is the base64 of its unsigned big-endian bytes.

@Serializable
public data class PairRound1(
    public val gx1: String,
    public val gx2: String,
    public val proof1: List<String>,
    public val proof2: List<String>,
)

@Serializable
public data class PairRound2(
    public val a: String,
    public val proof: List<String>,
)

@Serializable
public data class PairRound1Request(public val round1: PairRound1? = null)

@Serializable
public data class PairRound1Reply(public val session: String, public val round1: PairRound1)

@Serializable
public data class PairRound2Request(public val session: String? = null, public val round2: PairRound2? = null)

@Serializable
public data class PairRound2Reply(public val round2: PairRound2)

@Serializable
public data class PairConfirmRequest(public val session: String? = null, public val tag: String? = null)

/** [invite] is an invite string, redeemed like any other. */
@Serializable
public class PairConfirmReply(
    public val tag: String,
    public val invite: String,
)

// Files and progress.

@Serializable
public data class NextReply(public val fileId: Int? = null)

@Serializable
public data class WatchedRequest(public val watched: Boolean? = null, public val at: String? = null)

@Serializable
public data class TitleWatchedRequest(public val watched: Boolean? = null, public val fileIds: List<Int>? = null)

@Serializable
public data class Progress(
    public val fileId: Int,
    public val positionS: Double,
    public val durationS: Double,
    public val watched: Boolean,
    public val lastPlayed: String,
)

@Serializable
public data class ProgressEntry(
    public val positionS: Double,
    public val durationS: Double,
    public val watched: Boolean? = null,
    public val at: String,
)

/** [version] is "{size:x}-{lastWriteUtcTicks:x}", sent as the stream's ETag. [creditsStartS] is null when it isn't known. */
@Serializable
public data class FileReply(
    public val fileId: Int,
    public val fileName: String,
    public val title: String,
    public val episodeLabel: String? = null,
    public val durationS: Double? = null,
    public val saved: Progress? = null,
    public val missing: Boolean,
    public val sizeBytes: Long? = null,
    public val version: String? = null,
    public val creditsStartS: Double? = null,
    public val quality: QualityOffer? = null,
)

/** The file's own quality, and the lower ones the PC can play it at, best first. */
@Serializable
public data class QualityOffer(
    public val sourceHeight: Int,
    public val sourceBitsPerSecond: Long,
    public val choices: List<QualityOption>,
)

@Serializable
public data class QualityOption(
    public val id: String,
    public val height: Int,
    public val bitsPerSecond: Long,
)

/** [choice] is a [QualityOption.id]. [audioTrack] counts from 0 among the file's audio tracks. */
@Serializable
public data class OpenQualityRequest(
    public val choice: String,
    public val startS: Double = 0.0,
    public val audioTrack: Int? = null,
)

/** [playlist] is a route under the API's root. [subtitles] are the ones inside the file, which the playlist doesn't name. */
@Serializable
public data class OpenQualityReply(
    public val session: String,
    public val playlist: String,
    public val subtitles: List<QualitySubtitleFile> = emptyList(),
)

/** [choice] is a [QualityOption.id]. */
@Serializable
public data class SmallerCopyRequest(public val choice: String)

/** A copy at a lower quality, made to be downloaded. [copy] names it and is the ETag of its bytes. [sizeBytes] is null until it is ready. */
@Serializable
public data class SmallerCopyReply(
    public val copy: String,
    public val state: SmallerCopyProgress,
    public val percent: Int,
    public val sizeBytes: Long? = null,
    public val fileName: String,
)

/** [name] stands beside the playlist, such as "0.ass". */
@Serializable
public data class QualitySubtitleFile(
    public val name: String,
    public val language: String? = null,
    public val title: String? = null,
    public val default: Boolean = false,
    public val forced: Boolean = false,
)

@Serializable
public data class ExtraReply(
    public val n: Int,
    public val kind: ExtraKind,
    public val name: String,
    public val sizeBytes: Long,
)

// Library.

@Serializable
public data class CardState(
    public val canPlay: Boolean,
    public val resumes: Boolean,
    public val anyWatched: Boolean,
    public val allWatched: Boolean,
    public val onDisk: Boolean,
    public val hiddenByEdit: Boolean,
    public val showMarkedWatched: Boolean = false,
    public val hiddenFiles: Boolean = false,
    public val canRemoveMissing: Boolean = false,
)

@Serializable
public data class PersonRef(public val id: Int, public val name: String)

/** An actor of a title: [role] is the character, [episodes] how many episodes of a show they are in. */
@Serializable
public data class CastMember(
    public val id: Int,
    public val name: String,
    public val role: String? = null,
    public val episodes: Int? = null,
    public val profilePath: String? = null,
)

@Serializable
public data class TitleFacts(
    public val genres: List<String>,
    public val cast: List<PersonRef>,
    public val directors: List<PersonRef>,
    public val language: String? = null,
    public val runtimeMin: Int? = null,
)

@Serializable
public data class TitleCard(
    public val titleId: Int,
    public val kind: TitleKind,
    public val name: String,
    public val year: Int? = null,
    public val endYear: Int? = null,
    public val posterPath: String? = null,
    public val rating: Double? = null,
    public val offline: Boolean,
    public val hidden: Boolean,
    public val missing: Boolean,
    public val dateAdded: String,
    public val facts: TitleFacts? = null,
    public val watched: Boolean = false,
    public val tmdbId: Int? = null,
    public val state: CardState? = null,
    public val ratingFrom: RatingSource? = null,
    public val tmdbRating: Double? = null,
    public val imdbRating: Double? = null,
)

/** [saved] are its watchlist titles whose files aren't in the library. An edit names the [revision] it was made on. */
@Serializable
public data class CollectionView(
    public val id: Int,
    public val name: String,
    public val titles: List<TitleCard>,
    public val saved: List<SavedRef> = emptyList(),
    public val posterPath: String? = null,
    public val revision: Int = 1,
    public val look: CollectionLook = CollectionLook(),
)

/** How the desktop app draws a collection's tile: [color] is "#RRGGBB" or "theme", [blur] 0 to 100. Null is the app's own. */
@Serializable
public data class CollectionLook(public val color: String? = null, public val blur: Int? = null)

/** A watchlist title, by its TMDB id. */
@Serializable
public data class SavedRef(public val tmdbId: Int, public val kind: TitleKind)

/**
 * A title the account saved to get or watch later. [libraryTitleId] is the library's copy, when it has one this account
 * can open.
 */
@Serializable
public data class WatchlistEntry(
    public val tmdbId: Int,
    public val kind: TitleKind,
    public val name: String,
    public val year: Int? = null,
    public val endYear: Int? = null,
    public val posterPath: String? = null,
    public val rating: Double? = null,
    public val added: String,
    public val libraryTitleId: Int? = null,
    public val facts: TitleFacts? = null,
    public val ratingFrom: RatingSource? = null,
    public val tmdbRating: Double? = null,
    public val imdbRating: Double? = null,
    public val tmdbVotes: Int = 0,
    public val imdbVotes: Int = 0,
    public val overview: String? = null,
)

/** What taking a title off Saved answers with, and what saving it takes to undo that. A new save leaves both out. */
@Serializable
public data class SavedPlaces(public val added: String? = null, public val collections: List<CollectionPlace>? = null)

@Serializable
public data class CollectionPlace(public val collectionId: Int, public val position: Int)

@Serializable
public data class CreateCollectionRequest(public val name: String? = null, public val titleIds: List<Int>? = null)

@Serializable
public data class RenameCollectionRequest(public val name: String? = null, public val revision: Int? = null)

@Serializable
public data class CollectionTitlesRequest(public val titleIds: List<Int>? = null, public val revision: Int? = null)

/** [ids] are collections, or the titles of one collection, in their new order. */
@Serializable
public data class CollectionOrderRequest(public val ids: List<Int>? = null)

/** [color] as in [CollectionLook]. Null goes back to the app's own. */
@Serializable
public data class CollectionLookRequest(public val color: String? = null)

@Serializable
public data class ContinueItem(
    public val titleId: Int,
    public val fileId: Int,
    public val kind: TitleKind,
    public val titleName: String,
    public val episodeLabel: String? = null,
    public val episodeName: String? = null,
    public val posterPath: String? = null,
    public val positionS: Double,
    public val durationS: Double,
    public val isNext: Boolean,
    public val missing: Boolean,
    public val lastPlayed: String,
    public val state: CardState? = null,
    public val rating: Double? = null,
    public val ratingFrom: RatingSource? = null,
    public val tmdbRating: Double? = null,
    public val imdbRating: Double? = null,
)

/** The next episode of [show] to come out. [airDate] is a calendar day, and [episodeLabel] a range when several come out on it. */
@Serializable
public data class UpcomingEpisode(
    public val show: TitleCard,
    public val episodeLabel: String,
    public val airDate: String,
)

@Serializable
public data class EpisodeRow(
    public val episodeId: Int,
    public val season: Int,
    public val number: Int,
    public val name: String,
    public val airDate: String? = null,
    public val runtimeMin: Int? = null,
    public val hidden: Boolean,
    public val fileId: Int? = null,
    public val watched: Boolean,
    public val positionS: Double,
    public val durationS: Double,
    public val missing: Boolean,
    public val canRemove: Boolean = false,
    /** The files an episode is split into, in order. Null for an episode in one file. */
    public val parts: List<FileView>? = null,
)

@Serializable
public data class SeasonView(
    public val id: Int,
    public val number: Int,
    public val name: String,
    public val hidden: Boolean,
    public val episodes: List<EpisodeRow>,
)

@Serializable
public data class FileView(
    public val fileId: Int,
    public val name: String,
    public val relPath: String,
    public val hidden: Boolean,
    public val watched: Boolean,
    public val positionS: Double,
    public val durationS: Double,
    public val missing: Boolean,
    public val canRemove: Boolean = false,
    /** The part of its episode this file is. Null for a file with no episode. */
    public val part: Int? = null,
)

@Serializable
public data class TitleDetailsView(
    public val titleId: Int,
    public val kind: TitleKind,
    public val name: String,
    public val tmdbId: Int? = null,
    public val year: Int? = null,
    public val endYear: Int? = null,
    public val overview: String? = null,
    public val rating: Double? = null,
    public val posterPath: String? = null,
    public val offline: Boolean,
    public val hidden: Boolean,
    public val missing: Boolean,
    public val seasons: List<SeasonView>,
    public val files: List<FileView>,
    public val updatedAt: String? = null,
    public val tmdbRating: Double? = null,
    public val imdbRating: Double? = null,
    public val ratingFrom: RatingSource? = null,
    public val pickedByHand: Boolean = false,
    public val showMarkedWatched: Boolean = false,
    public val canRemoveMissing: Boolean = false,
    public val watched: Boolean = false,
    /** A movie's length in minutes: what the source lists, else its file's length once played. Null for a show. */
    public val runtimeMin: Int? = null,
    public val facts: TitleFacts? = null,
)

// Search and metadata.

@Serializable
public data class SearchCandidate(
    public val tmdbId: Int,
    public val kind: TitleKind,
    public val name: String,
    public val originalName: String? = null,
    public val year: Int? = null,
    public val popularity: Double,
    public val rating: Double? = null,
    public val posterPath: String? = null,
    public val overview: String? = null,
    public val voteCount: Int = 0,
    public val imdbRating: Double? = null,
    public val tmdbRating: Double? = null,
    public val ratingFrom: RatingSource? = null,
    /** The character a searched person plays in this title. Null outside a person search. */
    public val role: String? = null,
)

@Serializable
public data class OnlineResult(public val candidate: SearchCandidate, public val libraryTitleId: Int? = null)

@Serializable
public data class PersonCandidate(
    public val id: Int,
    public val name: String,
    public val department: String? = null,
    public val profilePath: String? = null,
)

/** A person's movies and shows, most voted first. */
@Serializable
public data class PersonCredits(public val acting: List<SearchCandidate>, public val directing: List<SearchCandidate>)

/** Who a person is. Null for whatever TMDB leaves empty. */
@Serializable
public data class PersonDetails(
    public val id: Int,
    public val name: String,
    public val department: String? = null,
    public val profilePath: String? = null,
    public val birthday: String? = null,
    public val deathday: String? = null,
    public val birthplace: String? = null,
    public val biography: String? = null,
)

@Serializable
public data class SearchResults(
    public val library: List<TitleCard>,
    public val online: List<OnlineResult>,
    public val state: OnlineState,
    public val people: List<PersonCandidate>? = null,
    public val problem: MetadataProblem? = null,
    /** Every genre TMDB knows. The search offers those whose names match. */
    public val genres: List<String>? = null,
)

@Serializable
public data class TitleDetails(
    public val tmdbId: Int,
    public val kind: TitleKind,
    public val name: String,
    public val year: Int? = null,
    public val endYear: Int? = null,
    public val overview: String? = null,
    public val rating: Double? = null,
    public val posterPath: String? = null,
    public val runtimeMin: Int? = null,
    public val seasonNumbers: List<Int>,
    public val ongoing: Boolean = true,
    public val imdbId: String? = null,
    public val imdbRating: Double? = null,
    public val imdbVotes: Int = 0,
    public val fetchedAt: String? = null,
    public val facts: TitleFacts? = null,
    public val tmdbRating: Double? = null,
    public val ratingFrom: RatingSource? = null,
    public val cast: List<CastMember>? = null,
)

@Serializable
public data class EpisodeDetails(
    public val season: Int,
    public val number: Int,
    public val name: String,
    public val runtimeMin: Int? = null,
    public val airDate: String? = null,
    public val overview: String? = null,
    public val rating: Double? = null,
    public val voteCount: Int = 0,
    public val stillPath: String? = null,
    public val imdbRating: Double? = null,
    public val imdbVotes: Int = 0,
    public val tmdbRating: Double? = null,
    public val ratingFrom: RatingSource? = null,
    public val imdbId: String? = null,
    public val imdbFrom: ImdbOrigin? = null,
)

@Serializable
public data class SeasonDetails(
    public val season: Int,
    public val episodes: List<EpisodeDetails>,
    public val showImdbId: String? = null,
    public val ratingsIssue: SeasonRatingsIssue? = null,
)

// Media info. The Kotlin side of MediaInfoApi.cs and MediaFileInfo.cs.

@Serializable
public data class MediaInfoReply(
    public val fileName: String,
    public val sizeBytes: Long,
    public val containerFormat: String? = null,
    public val durationSeconds: Double? = null,
    public val bitRate: Long? = null,
    public val videoTracks: List<MediaVideoTrack>,
    public val audioTracks: List<MediaAudioTrack>,
    public val subtitleTracks: List<MediaSubtitleTrack>,
    /** False when the sharing PC has no ffprobe: then only the size, the format and the files beside it are known. */
    public val probedWithFfprobe: Boolean,
)

@Serializable
public data class MediaVideoTrack(
    public val codec: String? = null,
    public val width: Int? = null,
    public val height: Int? = null,
    public val frameRate: Double? = null,
    public val bitRate: Long? = null,
    public val pixelFormat: String? = null,
)

@Serializable
public data class MediaAudioTrack(
    public val index: Int,
    public val language: String? = null,
    public val title: String? = null,
    public val codec: String? = null,
    public val channels: Int? = null,
    public val channelLayout: String? = null,
    public val bitRate: Long? = null,
    public val isDefault: Boolean,
    public val isExternal: Boolean,
    public val fileName: String? = null,
)

@Serializable
public data class MediaSubtitleTrack(
    public val index: Int,
    public val language: String? = null,
    public val title: String? = null,
    public val codec: String? = null,
    public val isDefault: Boolean,
    public val isForced: Boolean,
    public val isExternal: Boolean,
    public val fileName: String? = null,
)

// Watch together.

@Serializable
@OptIn(kotlinx.serialization.ExperimentalSerializationApi::class)
public data class PartyMember(
    public val id: Int,
    public val name: String,
    public val state: MemberState,
    public val isHost: Boolean,
    @kotlinx.serialization.EncodeDefault(kotlinx.serialization.EncodeDefault.Mode.NEVER)
    public val playbackRestricted: Boolean = false,
)

@Serializable
@OptIn(kotlinx.serialization.ExperimentalSerializationApi::class)
public data class PartyState(
    public val id: String,
    public val fileId: Int,
    public val titleId: Int,
    public val title: String,
    public val control: PartyControl,
    public val started: Boolean,
    public val playing: Boolean,
    public val positionS: Double,
    public val atMs: Long,
    public val seq: Long,
    public val waitingFor: String? = null,
    public val ended: Boolean,
    public val members: List<PartyMember>,
    public val you: Int,
    public val nowMs: Long,
    public val canMoveOn: Boolean = false,
    public val lastActionBy: String? = null,
    public val lastAction: PartyCommandKind? = null,
    @kotlinx.serialization.EncodeDefault(kotlinx.serialization.EncodeDefault.Mode.NEVER)
    public val blocked: Boolean = false,
    /** The newest line of the room's chat, which moves without [seq]. 0 is a server without a chat. */
    @kotlinx.serialization.EncodeDefault(kotlinx.serialization.EncodeDefault.Mode.NEVER)
    public val lastMessageId: Long = 0,
)

/**
 * A line of a room's chat: what the member [from], called [name], wrote, or an event of their doing such as "Anna
 * paused", which has no [name]. Ids go up by one from 1. [replaces] is the line that this one takes the place of.
 */
@Serializable
@OptIn(kotlinx.serialization.ExperimentalSerializationApi::class)
public data class PartyMessage(
    public val id: Long,
    public val atMs: Long,
    public val text: String,
    @kotlinx.serialization.EncodeDefault(kotlinx.serialization.EncodeDefault.Mode.NEVER)
    public val from: Int? = null,
    @kotlinx.serialization.EncodeDefault(kotlinx.serialization.EncodeDefault.Mode.NEVER)
    public val name: String? = null,
    @kotlinx.serialization.EncodeDefault(kotlinx.serialization.EncodeDefault.Mode.NEVER)
    public val replaces: Long? = null,
)

/** New lines in the chat of room [id], oldest first. */
@Serializable
public data class PartyLines(public val id: String, public val messages: List<PartyMessage>)

@Serializable
public data class PartyMessageRequest(public val text: String? = null)

@Serializable
public data class PartySummary(
    public val id: String,
    public val fileId: Int,
    public val titleId: Int,
    public val title: String,
    public val hostName: String,
    public val people: Int,
)

@Serializable
public data class PartyCommand(
    public val kind: PartyCommandKind? = null,
    public val positionS: Double? = null,
    public val seq: Long? = null,
)

/** [exact]: the player is one inside the app, which knows for itself when it waits for data. */
@Serializable
public data class PartyStatus(
    public val state: MemberState? = null,
    public val positionS: Double? = null,
    public val exact: Boolean = false,
)

@Serializable
public data class CreatePartyRequest(public val fileId: Int? = null)

@Serializable
public data class PartyControlRequest(public val control: PartyControl? = null)
