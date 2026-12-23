package aurora

import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import kotlin.system.measureNanoTime
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

/** Focused regression benchmark for the audit's resolved-favourite hot path. */
class AuditPerformanceTest {
    @get:Rule val temp = TemporaryFolder()

    private fun ms(block: () -> Unit): Double = measureNanoTime(block) / 1_000_000.0

    @Test fun largeSessionUpdatesDoNotBlockTheCallerAndFlushOnClose() {
        val tracks = (1..20_000).map { index ->
            Track(
                id = "C:/audit/music/save$index.flac",
                title = "Save $index",
                artist = "Artist ${index % 400}",
                album = "Album ${index % 1200}",
            )
        }
        val file = SessionFile(temp.root.resolve("large-save.json").toPath())
        file.write(Session(library = tracks))
        val d = Desk(file)
        val updateMs = ms { d.update(d.session.copy(volume = 73)) }
        assert(d.session.volume == 73)
        d.close()
        val reloaded = file.read()
        assert(reloaded.volume == 73)
        println("PERF audit-large-update=${"%.2f".format(updateMs)}ms flushed-volume=${reloaded.volume}")
    }

    @Test fun freshIndexSuppressesRedundantStartupSweep() {
        val file = SessionFile(temp.root.resolve("fresh-index.json").toPath())
        val d = Desk(file)
        try {
            val track = Track("server-song", "Cached", source = "https://server.example#listener")
            d.rememberRemote(listOf(ServerSong(track, starred = false)))
            d.persistIndex()
            assert(d.hasFreshIndex())
        } finally {
            d.close()
        }
    }

    @Test fun favouritesAndMembershipUseTheIndexedPath() {
        val tracks = (1..20_000).map { index ->
            Track(
                id = "C:/audit/music/track$index.flac",
                title = "Track $index",
                artist = "Artist ${index % 400}",
                album = "Album ${index % 1200}",
                albumArtist = "Artist ${index % 400}",
            )
        }
        val favorites = tracks.take(500)
        val file = SessionFile(temp.root.resolve("audit-session.json").toPath())
        file.write(Session(library = tracks, favorites = favorites))
        val d = Desk(file)
        try {
            // Warm the library index, then measure the operation users hit on every redraw.
            d.favoritesIn(null)
            val resolveMs = ms { repeat(3) { d.favoritesIn(null) } } / 3.0
            val favourite = favorites[250]
            val membershipMs = ms { repeat(10_000) { d.isFavorite(favourite) } }
            println(
                "PERF audit-favorites=${"%.1f".format(resolveMs)}ms " +
                    "audit-favorite-membership-10k=${"%.1f".format(membershipMs)}ms",
            )
            assert(d.favoritesIn(null).size == 500)
        } finally {
            d.close()
        }
    }
}
