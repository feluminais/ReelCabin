package io.github.feluminais.reelcabin.connect

import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Outcome

// Shared by the Connect view model's tests and the Connect screen's.

internal class FakeJoiner(
    private val paired: Outcome<InvitePayload> = Outcome.Err(AppError.Unreachable()),
    private val redeemed: Outcome<Joined> = Outcome.Err(AppError.Unreachable()),
) : Joiner {
    val pairs = mutableListOf<Pair<String, String>>()
    val passwords = mutableListOf<String?>()

    override suspend fun pair(address: String, code: String): Outcome<InvitePayload> {
        pairs += address to code
        return paired
    }

    override suspend fun redeem(invite: InvitePayload, password: String?, deviceName: String): Outcome<Joined> {
        passwords += password
        return redeemed
    }
}

internal class NearbyFinder(private vararg val servers: FoundServer) : ServerFinder {
    var searches = 0

    override suspend fun find(fingerprint: String?): List<FoundServer> {
        searches++
        return servers.toList()
    }
}

internal class FakeLocalNetwork(var needsAsking: Boolean) : LocalNetworkAccess {
    override fun needsAsking(): Boolean = needsAsking
}
