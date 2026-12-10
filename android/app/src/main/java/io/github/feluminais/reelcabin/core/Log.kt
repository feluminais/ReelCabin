package io.github.feluminais.reelcabin.core

/**
 * The app's one way to log, over android.util.Log. Tags are short feature names ("Connect", "Api"). A line never
 * holds a token, a fingerprint, an invite or a file path: the log can be read by anyone with the phone on a cable.
 *
 * So it takes no throwable: a failure's message can quote what it failed on, such as the JSON of a reply that carried
 * a token. Log [kinds] of a failure instead.
 */
public object Log {
    public enum class Level { Debug, Warn, Error }

    /** Where lines go: logcat, or what a test reads them from. */
    @Volatile
    internal var sink: (Level, String, String) -> Unit = ::toLogcat

    /** Where lines are also kept, for Share log in Settings. The app sets it as it starts. */
    @Volatile
    public var file: LogFile? = null

    public fun d(tag: String, message: String) {
        line(Level.Debug, tag, message)
    }

    public fun w(tag: String, message: String) {
        line(Level.Warn, tag, message)
    }

    public fun e(tag: String, message: String) {
        line(Level.Error, tag, message)
    }

    private fun line(level: Level, tag: String, message: String) {
        sink(level, PREFIX + tag, message)
        file?.append(level, tag, message)
    }

    /** The class names down [throwable]'s causes, as "ServerUnreachableException < JsonDecodingException". */
    public fun kinds(throwable: Throwable?): String =
        generateSequence(throwable) { it.cause }.take(MOST_CAUSES).joinToString(" < ") { it.javaClass.simpleName }

    private const val PREFIX = "ReelCabin."
    private const val MOST_CAUSES = 8
}

private fun toLogcat(level: Log.Level, tag: String, message: String) {
    when (level) {
        Log.Level.Debug -> android.util.Log.d(tag, message)
        Log.Level.Warn -> android.util.Log.w(tag, message)
        Log.Level.Error -> android.util.Log.e(tag, message)
    }
}
