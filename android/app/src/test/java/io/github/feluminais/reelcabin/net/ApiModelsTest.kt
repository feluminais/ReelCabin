package io.github.feluminais.reelcabin.net

import io.github.feluminais.reelcabin.Fixtures
import kotlinx.serialization.KSerializer
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.jsonObject
import org.junit.Test
import java.math.BigDecimal
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlin.test.fail

class ApiModelsTest {
    // Writes every member, so a member the C# record has and this class lacks shows as a difference.
    private val everything = Json {
        encodeDefaults = true
        explicitNulls = true
    }

    private val records: Map<String, Record<*>> = listOf(
        Record("ApiErrorBody", ApiErrorBody.serializer()),
        Record("CardState", CardState.serializer()),
        Record("CastMember", CastMember.serializer()),
        Record("ChangePasswordRequest", ChangePasswordRequest.serializer()),
        Record("CollectionLookRequest", CollectionLookRequest.serializer()),
        Record("CollectionOrderRequest", CollectionOrderRequest.serializer()),
        Record("CollectionTitlesRequest", CollectionTitlesRequest.serializer()),
        Record("CollectionLook", CollectionLook.serializer()),
        Record("CollectionView", CollectionView.serializer()),
        Record("ContinueItem", ContinueItem.serializer()),
        Record("CreateCollectionRequest", CreateCollectionRequest.serializer()),
        Record("CreatePartyRequest", CreatePartyRequest.serializer()),
        Record("EpisodeDetails", EpisodeDetails.serializer()),
        Record("EpisodeRow", EpisodeRow.serializer()),
        Record("ExtraReply", ExtraReply.serializer()),
        Record("FileReply", FileReply.serializer()),
        Record("FileView", FileView.serializer()),
        Record("MeReply", MeReply.serializer()),
        Record("MediaAudioTrack", MediaAudioTrack.serializer()),
        Record("MediaInfoReply", MediaInfoReply.serializer()),
        Record("MediaSubtitleTrack", MediaSubtitleTrack.serializer()),
        Record("MediaVideoTrack", MediaVideoTrack.serializer()),
        Record("MetadataProblem", MetadataProblem.serializer()),
        Record("NextReply", NextReply.serializer()),
        Record("OnlineResult", OnlineResult.serializer()),
        Record("PairConfirmReply", PairConfirmReply.serializer()),
        Record("PairConfirmRequest", PairConfirmRequest.serializer()),
        Record("PairRound1", PairRound1.serializer()),
        Record("PairRound1Reply", PairRound1Reply.serializer()),
        Record("PairRound1Request", PairRound1Request.serializer()),
        Record("PairRound2", PairRound2.serializer()),
        Record("PairRound2Reply", PairRound2Reply.serializer()),
        Record("PairRound2Request", PairRound2Request.serializer()),
        Record("PartyCommand", PartyCommand.serializer()),
        Record("PartyControlRequest", PartyControlRequest.serializer()),
        Record("PartyLines", PartyLines.serializer()),
        Record("PartyMember", PartyMember.serializer()),
        Record("PartyMessage", PartyMessage.serializer()),
        Record("PartyMessageRequest", PartyMessageRequest.serializer()),
        Record("PartyState", PartyState.serializer()),
        Record("PartyStatus", PartyStatus.serializer()),
        Record("PartySummary", PartySummary.serializer()),
        Record("PersonCandidate", PersonCandidate.serializer()),
        Record("PersonCredits", PersonCredits.serializer()),
        Record("PersonDetails", PersonDetails.serializer()),
        Record("PersonRef", PersonRef.serializer()),
        Record("PingReply", PingReply.serializer()),
        Record("Progress", Progress.serializer()),
        Record("ProgressEntry", ProgressEntry.serializer()),
        Record("QualityOffer", QualityOffer.serializer()),
        Record("QualityOption", QualityOption.serializer()),
        Record("QualitySubtitleFile", QualitySubtitleFile.serializer()),
        Record("RedeemRequest", RedeemRequest.serializer()),
        Record("RenameAccountRequest", RenameAccountRequest.serializer()),
        Record("RenameCollectionRequest", RenameCollectionRequest.serializer()),
        Record("SavedRef", SavedRef.serializer()),
        Record("SavedPlaces", SavedPlaces.serializer()),
        Record("CollectionPlace", CollectionPlace.serializer()),
        Record("OpenQualityReply", OpenQualityReply.serializer()),
        Record("OpenQualityRequest", OpenQualityRequest.serializer()),
        Record("SmallerCopyRequest", SmallerCopyRequest.serializer()),
        Record("SmallerCopyReply", SmallerCopyReply.serializer()),
        Record("WatchlistEntry", WatchlistEntry.serializer()),
        Record("SearchCandidate", SearchCandidate.serializer()),
        Record("SearchResults", SearchResults.serializer()),
        Record("SeasonDetails", SeasonDetails.serializer()),
        Record("SeasonView", SeasonView.serializer()),
        Record("SessionReply", SessionReply.serializer()),
        Record("SignInRequest", SignInRequest.serializer()),
        Record("TitleCard", TitleCard.serializer()),
        Record("TitleDetails", TitleDetails.serializer()),
        Record("TitleDetailsView", TitleDetailsView.serializer()),
        Record("TitleFacts", TitleFacts.serializer()),
        Record("TitleWatchedRequest", TitleWatchedRequest.serializer()),
        Record("UpcomingEpisode", UpcomingEpisode.serializer()),
        Record("WatchedRequest", WatchedRequest.serializer()),
    ).associateBy { it.name }

    private val enums: Map<String, EnumType<*>> = listOf(
        EnumType("ApiErrorCode", ApiErrorCode.serializer()),
        EnumType("ApiService", ApiService.serializer()),
        EnumType("ExtraKind", ExtraKind.serializer()),
        EnumType("ImdbOrigin", ImdbOrigin.serializer()),
        EnumType("MemberState", MemberState.serializer()),
        EnumType("OnlineState", OnlineState.serializer()),
        EnumType("PartyCommandKind", PartyCommandKind.serializer()),
        EnumType("PartyControl", PartyControl.serializer()),
        EnumType("RatingSource", RatingSource.serializer()),
        EnumType("SeasonRatingsIssue", SeasonRatingsIssue.serializer()),
        EnumType("SmallerCopyProgress", SmallerCopyProgress.serializer()),
        EnumType("TitleKind", TitleKind.serializer()),
        EnumType("TitleSource", TitleSource.serializer()),
        EnumType("UnavailableReason", UnavailableReason.serializer()),
    ).associateBy { it.name }

    @Test
    fun EveryFixtureDecodes() {
        val desktopOnly = setOf(
            "PartyActivity",
            "PartyBlockedMember",
            "PartyDetails",
            "PartyMemberStats",
            "PartyModeration",
            "PartyModerationRequest",
        )
        val files = Fixtures.file("api").listFiles { file -> file.extension == "json" }.orEmpty()
            .associateBy { it.nameWithoutExtension }
            .filterKeys { it !in desktopOnly }
        assertEquals(records.keys + enums.keys, files.keys, "Every fixture has a class here, and every class here a fixture.")

        for ((name, file) in files) {
            val fixture = Json.parseToJsonElement(file.readText())
            records[name]?.let { assertSameJson(fixture, it.roundTrip(fixture), name) }
            enums[name]?.let { type -> fixture.jsonObject.forEach { (member, wire) -> type.check(member, wire) } }
        }
    }

    @Test
    fun UnknownEnumName_IsUnknown() {
        assertEquals(ApiErrorCode.Unknown, ApiJson.decodeFromString<ApiErrorCode>("\"SomethingNew\""))
        assertEquals(MemberState.Unknown, ApiJson.decodeFromString<MemberState>("\"Dancing\""))
        assertEquals(TitleKind.Unknown, ApiJson.decodeFromString<TitleKind>("7"))
        assertEquals(ApiErrorCode.Unknown, ApiJson.decodeFromString<ApiErrorCode>("\"Unknown\""))

        val body = ApiJson.decodeFromString<ApiErrorBody>("""{"code":"SomethingNew","addedLater":true}""")
        assertEquals(ApiErrorCode.Unknown, body.code)
    }

    // Also what a PC from before the field sends.
    @Test
    fun AFileWithNoKnownCredits_HasNoStart() {
        val file = ApiJson.decodeFromString<FileReply>("""{"fileId":12,"fileName":"Heat.mkv","title":"Heat","missing":false}""")
        assertNull(file.creditsStartS)
    }

    private inner class Record<T>(val name: String, private val serializer: KSerializer<T>) {
        fun roundTrip(fixture: JsonElement): JsonElement =
            everything.encodeToJsonElement(serializer, ApiJson.decodeFromJsonElement(serializer, fixture))
    }

    private class EnumType<E : Enum<E>>(val name: String, private val serializer: KSerializer<E>) {
        fun check(member: String, wire: JsonElement) {
            val decoded = ApiJson.decodeFromJsonElement(serializer, wire)
            assertEquals(member, decoded.name, "$name: $wire")
            assertSameJson(wire, ApiJson.encodeToJsonElement(serializer, decoded), "$name.$member")
        }
    }

    private companion object {
        // Numbers compare by value: the C# side writes 3480 where a Kotlin Double writes 3480.0.
        fun assertSameJson(expected: JsonElement, actual: JsonElement, where: String) {
            when {
                expected is JsonObject && actual is JsonObject -> {
                    assertEquals(expected.keys, actual.keys, "$where: keys")
                    expected.forEach { (key, value) -> assertSameJson(value, actual.getValue(key), "$where.$key") }
                }
                expected is JsonArray && actual is JsonArray -> {
                    assertEquals(expected.size, actual.size, "$where: length")
                    expected.zip(actual).forEachIndexed { i, (e, a) -> assertSameJson(e, a, "$where[$i]") }
                }
                expected is JsonNull || actual is JsonNull -> assertEquals(expected, actual, where)
                expected is JsonPrimitive && actual is JsonPrimitive -> assertSamePrimitive(expected, actual, where)
                else -> fail("$where: $expected is not $actual")
            }
        }

        fun assertSamePrimitive(expected: JsonPrimitive, actual: JsonPrimitive, where: String) {
            val bothNumbers = !expected.isString && !actual.isString &&
                expected.content.toBigDecimalOrNull() != null && actual.content.toBigDecimalOrNull() != null
            if (bothNumbers) {
                assertEquals(0, BigDecimal(expected.content).compareTo(BigDecimal(actual.content)), "$where: $expected is not $actual")
            } else {
                assertEquals(expected, actual, where)
            }
        }
    }
}
