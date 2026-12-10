package io.github.feluminais.reelcabin.connect

import android.content.Context
import android.content.pm.PackageManager
import android.os.Build

/**
 * Android asks before an app reaches devices on the local network only from Android 17, and only for an app that
 * targets it. An app with a lower target keeps that access through INTERNET. So this asks nothing until the target
 * SDK is 37, and the manifest declares the permission from then on.
 */
public class AndroidLocalNetwork(private val context: Context) : LocalNetworkAccess {
    override fun needsAsking(): Boolean =
        Build.VERSION.SDK_INT >= ENFORCED_FROM &&
            context.applicationInfo.targetSdkVersion >= ENFORCED_FROM &&
            context.checkSelfPermission(PERMISSION) != PackageManager.PERMISSION_GRANTED

    public companion object {
        public const val PERMISSION: String = "android.permission.ACCESS_LOCAL_NETWORK"

        // Android 17. compileSdk 36 has no constant for it yet.
        private const val ENFORCED_FROM = 37
    }
}
