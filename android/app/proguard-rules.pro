# Keep only what is reached by name. The app's own classes are shrunk and renamed like any other.
# The unit tests run against the classes before R8. A test that decodes every fixture through the shrunk classes is
# deferred. Until it exists, these rules are checked in the r8check build's reports (build/outputs/mapping/r8check/)
# and by the Release phone checks: pairing, browsing, playing and downloading with a release build.

# kotlinx.serialization finds a class's serializer through its companion when the type is known only at run time
# (Api.send's body). The library's own rules keep the generated serializers.
-keepattributes *Annotation*, InnerClasses
-keepclassmembers @kotlinx.serialization.Serializable class io.github.feluminais.reelcabin.** {
    *** Companion;
    kotlinx.serialization.KSerializer serializer(...);
}

# BouncyCastle's J-PAKE classes, which pairing must reach exactly as the desktop's library does.
-keep class org.bouncycastle.crypto.agreement.jpake.** { *; }

# ML Kit reads these names from its manifest and calls their no-arg constructors by reflection.
-keep class com.google.mlkit.common.internal.CommonComponentRegistrar { public <init>(); }
-keep class com.google.mlkit.vision.common.internal.VisionCommonRegistrar { public <init>(); }

# libmpv's JNI side: libplayer.so binds MPVLib's native methods by name, reads its nativeInstance field and calls its
# event and log methods back. Nothing else of the library is reached by name. The AAR's own rules keep all of MPVLib
# today. These name what the native side needs should that change.
-keep class dev.jdtech.mpv.MPVLib {
    native <methods>;
    long nativeInstance;
    void eventProperty(...);
    void event(int);
    void eventEndFile(int, int);
    void logMessage(java.lang.String, int, java.lang.String);
}
