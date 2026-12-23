package io.github.feluminais.reelcabin.library

/**
 * The filters of the results page left last, which the next one starts with for half an hour. On the main thread only.
 *
 * Keep in step with KeepFiltersFor in MainWindowViewModel.cs.
 *
 * @param nowMs a clock that counts deep sleep.
 */
public class KeptFilters(private val nowMs: () -> Long) {
    private var filter = TitleFilter()
    private var leftAt = 0L

    public fun keep(filter: TitleFilter) {
        this.filter = filter
        leftAt = nowMs()
    }

    public fun current(): TitleFilter = if (nowMs() - leftAt < KEPT_MS) filter else TitleFilter()

    private companion object {
        const val KEPT_MS = 30 * 60 * 1000L
    }
}
