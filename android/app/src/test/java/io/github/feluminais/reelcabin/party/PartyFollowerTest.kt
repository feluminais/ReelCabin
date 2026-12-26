package io.github.feluminais.reelcabin.party

import io.github.feluminais.reelcabin.Fixtures
import io.github.feluminais.reelcabin.net.ApiJson
import io.github.feluminais.reelcabin.net.PartyCommandKind
import io.github.feluminais.reelcabin.net.PartyState
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.boolean
import kotlinx.serialization.json.double
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.long
import org.junit.Test
import kotlin.math.abs
import kotlin.test.assertTrue
import kotlin.test.fail

/**
 * The follower's scenarios, the JSON files in tests/fixtures/party-owned, which the desktop's PartyFollowerScenarioTests
 * runs against PartyFollower.cs: the format is described there.
 */
class PartyFollowerTest {
    @Test
    fun EveryScenarioPasses() {
        val files = Fixtures.file("party-owned").listFiles { file -> file.extension == "json" }.orEmpty().sortedBy { it.name }
        assertTrue(files.isNotEmpty(), "No scenarios in tests/fixtures/party-owned.")
        val failures = files.mapNotNull { file -> run(file.name, Json.parseToJsonElement(file.readText()).jsonObject) }
        assertTrue(failures.isEmpty(), failures.joinToString("\n"))
    }

    // What went wrong, or null.
    private fun run(name: String, scenario: JsonObject): String? {
        val follower = PartyFollower()
        var state: PartyState? = null
        var feed = PlayerFeed(buffering = false, aheadS = 60.0)
        scenario.getValue("steps").jsonArray.forEachIndexed { i, element ->
            val step = element.jsonObject
            val nowMs = step.getValue("nowMs").jsonPrimitive.long
            step["state"]?.let { state = ApiJson.decodeFromJsonElement(PartyState.serializer(), it) }
            val room = state ?: return "$name, step $i: no state yet"
            step["feed"]?.jsonObject?.let { feed = PlayerFeed(it.getValue("buffering").jsonPrimitive.boolean, it.number("aheadS") ?: 0.0) }
            happen(follower, step, nowMs)

            val actual = follower.step(room, playerIn(step), feed, nowMs)

            val expected = step.getValue("expect").jsonArray.map(::actionOf)
            if (!same(expected, actual)) return "$name, step $i: expected $expected, got $actual"
            val reported = step["reported"]?.jsonPrimitive?.content
            if (reported != null && reported != follower.reported.name) {
                return "$name, step $i: reported ${follower.reported}, expected $reported"
            }
        }
        return null
    }

    private fun happen(follower: PartyFollower, step: JsonObject, nowMs: Long) {
        step["pressed"]?.jsonObject?.let {
            follower.pressed(PartyCommandKind.valueOf(it.getValue("kind").jsonPrimitive.content), it.number("positionS"), nowMs)
        }
        step["ended"]?.jsonObject?.let { follower.playerEnded(it.number("durationS")) }
        if (step["settled"]?.jsonPrimitive?.boolean == true) follower.settled()
    }

    private fun playerIn(step: JsonObject): PlayerSnapshot? =
        step.getValue("player").takeUnless { it is JsonNull }?.jsonObject?.let {
            PlayerSnapshot(it.getValue("playing").jsonPrimitive.boolean, it.getValue("positionS").jsonPrimitive.double)
        }

    private fun JsonObject.number(name: String): Double? = this[name]?.jsonPrimitive?.double

    private fun actionOf(element: JsonElement): PartyAction {
        val action = element.jsonObject
        return when (val kind = action.getValue("action").jsonPrimitive.content) {
            "Play" -> PartyAction.Play
            "Pause" -> PartyAction.Pause
            "Seek" -> PartyAction.Seek(action.getValue("positionS").jsonPrimitive.double)
            "Nudge" -> PartyAction.Nudge(action.getValue("factor").jsonPrimitive.double)
            else -> fail("No action is called $kind.")
        }
    }

    // Positions are sums of seconds and milliseconds: another order of the same sum may differ in the last bit.
    private fun same(expected: List<PartyAction>, actual: List<PartyAction>): Boolean =
        expected.size == actual.size && expected.zip(actual).all { (e, a) ->
            if (e is PartyAction.Seek && a is PartyAction.Seek) abs(e.positionS - a.positionS) <= PRECISION else e == a
        }

    private companion object {
        const val PRECISION = 1e-9
    }
}
