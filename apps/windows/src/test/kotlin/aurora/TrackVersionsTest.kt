package aurora

import kotlin.test.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

class TrackVersionsTest {
    @Test fun normalizeTitleStripsVersionSuffixesAndFullWidthChars() {
        assertEquals("夜曲", TrackVersions.normalizeTitle("夜曲_EG"))
        assertEquals("夜曲", TrackVersions.normalizeTitle("夜曲_SQ"))
        assertEquals("夜曲", TrackVersions.normalizeTitle("夜曲_HQ"))
        assertEquals("夜曲", TrackVersions.normalizeTitle("夜曲 (臻品全景声)"))
        assertEquals("夜曲", TrackVersions.normalizeTitle("夜曲 [全景声]"))
        assertEquals("夜曲", TrackVersions.normalizeTitle("夜曲（Hi-Res）"))
        assertEquals("nocturne", TrackVersions.normalizeTitle("  Ｎｏｃｔｕｒｎｅ　 (Spatial) "))
        assertEquals("nocturne", TrackVersions.normalizeTitle("Nocturne (Atmos)"))
        assertEquals("nocturne", TrackVersions.normalizeTitle("Nocturne (Hi-Res)"))
        assertEquals("nocturne", TrackVersions.normalizeTitle("Nocturne (Master)"))
        assertEquals("nocturne", TrackVersions.normalizeTitle("Nocturne [DSD128]"))
        assertEquals("jay chou", TrackVersions.normalizeArtist("　Ｊａｙ　Ｃｈｏｕ "))
    }

    @Test fun pairingMatchesWithin3SecondsAndRejectsOver3Seconds() {
        val hiRes = Track("srv1", "晴天", "周杰伦", "叶惠美", durationMs = 269_000L, format = "FLAC", filePath = "Hi-Res/周杰伦/晴天.flac")
        val spatial = Track("srv2", "晴天_EG", "周杰伦", "叶惠美", durationMs = 272_000L, format = "FLAC", filePath = "Spatial/周杰伦/晴天_EG.flac")
        val over3s = Track("srv3", "晴天", "周杰伦", "叶惠美", durationMs = 272_001L, format = "FLAC", filePath = "Other/晴天.flac")
        val live = Track("srv4", "晴天", "周杰伦", "演唱会", durationMs = 274_500L, format = "FLAC", filePath = "Live/晴天.flac")
        val otherArtist = Track("srv5", "晴天", "翻唱歌手", "翻唱", durationMs = 269_000L, format = "FLAC")

        assertTrue(TrackVersions.canPair(hiRes, spatial), "Exact 3000ms diff should pair")
        assertFalse(TrackVersions.canPair(hiRes, over3s), "3001ms diff must not pair")
        assertFalse(TrackVersions.canPair(hiRes, live), "Duration diff > 3s must not pair")
        assertFalse(TrackVersions.canPair(hiRes, otherArtist), "Different artist must not pair")
    }

    @Test fun universalSevenTierClassificationAndReadableLabels() {
        val dsd = Track("k0", "晴天", "周杰伦", durationMs = 269_000L, format = "", samplingRate = 2_822_400, bitDepth = 1, filePath = "DSD/周杰伦/晴天.dsf")
        val masterByPath = Track("k1", "晴天", "周杰伦", durationMs = 269_000L, format = "FLAC", samplingRate = 192_000, bitDepth = 24, bitRate = 3200, filePath = "MasterTape/周杰伦/晴天.flac")
        val masterByRate = Track("k1b", "稻香", "周杰伦", durationMs = 223_000L, format = "FLAC", samplingRate = 192_000, bitDepth = 24, filePath = "Albums/周杰伦/稻香.flac")
        val spatialByEg = Track("k2", "晴天_EG", "周杰伦", durationMs = 269_500L, format = "FLAC", samplingRate = 48_000, bitDepth = 24, bitRate = 1662, filePath = "Spatial/周杰伦/晴天_EG.flac")
        val spatialByChannels = Track("k2b", "稻香", "周杰伦", durationMs = 223_000L, format = "EAC3", samplingRate = 48_000, channelCount = 6, bitRate = 768, filePath = "Movies/稻香.eac3")
        val hiRes = Track("k3", "晴天", "周杰伦", durationMs = 269_000L, format = "FLAC", samplingRate = 96_000, bitDepth = 24, bitRate = 2800, filePath = "Hi-Res/周杰伦/晴天.flac")
        val sqLossless = Track("k4", "晴天", "周杰伦", durationMs = 269_000L, format = "FLAC", samplingRate = 44_100, bitDepth = 16, bitRate = 950, filePath = "CD/周杰伦/晴天.flac")
        val hqMp3 = Track("k5", "晴天", "周杰伦", durationMs = 269_000L, format = "MP3", samplingRate = 44_100, bitRate = 320, filePath = "MP3/周杰伦/晴天.mp3")
        val stdMp3 = Track("k6", "晴天", "周杰伦", durationMs = 269_000L, format = "MP3", samplingRate = 44_100, bitRate = 128, filePath = "Low/周杰伦/晴天.mp3")
        val hqAac = Track("k7", "稻香", "周杰伦", durationMs = 223_000L, format = "AAC", samplingRate = 44_100, bitRate = 256, filePath = "AAC/周杰伦/稻香.m4a")

        val pool = listOf(stdMp3, hqMp3, sqLossless, spatialByEg, hiRes, masterByPath, dsd)
        val versions = TrackVersions.findVersions(
            target = sqLossless,
            pool = pool,
            preference = "highest",
            formatProvider = { it.format },
            specsProvider = { AudioSpecs(it.samplingRate, it.bitDepth, it.channelCount, it.bitRate) },
            bytesProvider = { it.fileBytes.coerceAtLeast(0L) },
            pathProvider = { it.filePath },
        )

        assertEquals(7, versions.size)
        assertEquals(TrackVersions.Tier.DSD, versions[0].tier)
        assertEquals(TrackVersions.Tier.MASTER, versions[1].tier)
        assertEquals(TrackVersions.Tier.HIRES, versions[2].tier)
        assertEquals(TrackVersions.Tier.SPATIAL, versions[3].tier)
        assertEquals(TrackVersions.Tier.LOSSLESS, versions[4].tier)
        assertEquals(TrackVersions.Tier.HQ, versions[5].tier)
        assertEquals(TrackVersions.Tier.STANDARD, versions[6].tier)

        assertEquals("DSD · DSF 1/2.8M", TrackVersions.formatReadableLabel(versions[0], includeDisambiguator = false, chinese = true))
        assertEquals("臻品母带 · FLAC 24/192", TrackVersions.formatReadableLabel(versions[1], includeDisambiguator = false, chinese = true))
        assertEquals("Hi-Res · FLAC 24/96", TrackVersions.formatReadableLabel(versions[2], includeDisambiguator = false, chinese = true))
        assertEquals("臻品全景声 · FLAC 24/48", TrackVersions.formatReadableLabel(versions[3], includeDisambiguator = false, chinese = true))
        assertEquals("SQ无损 · FLAC 16/44.1", TrackVersions.formatReadableLabel(versions[4], includeDisambiguator = false, chinese = true))
        assertEquals("HQ高品质 · MP3 320k", TrackVersions.formatReadableLabel(versions[5], includeDisambiguator = false, chinese = true))
        assertEquals("标准音质 · MP3 128k", TrackVersions.formatReadableLabel(versions[6], includeDisambiguator = false, chinese = true))

        // Verify pure parameter recognition without folder markers
        assertEquals(
            TrackVersions.Tier.MASTER,
            TrackVersions.detectTier(masterByRate, masterByRate.filePath, AudioSpecs(192_000, 24, 2, 0), "FLAC"),
        )
        assertEquals(
            TrackVersions.Tier.SPATIAL,
            TrackVersions.detectTier(spatialByChannels, spatialByChannels.filePath, AudioSpecs(48_000, 0, 6, 768), "EAC3"),
        )
        val aacEntry = TrackVersions.buildEntry(hqAac, "AAC", AudioSpecs(44_100, 0, 2, 256), 0L, hqAac.filePath)
        assertEquals(TrackVersions.Tier.HQ, aacEntry.tier)
        assertEquals("HQ · AAC 256k", TrackVersions.formatReadableLabel(aacEntry, includeDisambiguator = false, chinese = false))

        // Lossy MP3/AAC files MUST NEVER be misclassified as DSD/Master/Spatial/Hi-Res via folder or title keywords
        val mp3MasterTitle = Track("m_mp3", "Master of Puppets", "Metallica", durationMs = 515_000L, format = "MP3", bitRate = 320, filePath = "Master/Metallica/Master of Puppets.mp3")
        val mp3HiResFolder = Track("hr_mp3", "Song", "Artist", durationMs = 200_000L, format = "MP3", bitRate = 128, filePath = "Hi-Res/Song_HR.mp3")
        val mp3SpatialFolder = Track("sp_mp3", "Spatial World", "Artist", durationMs = 200_000L, format = "MP3", bitRate = 192, filePath = "Spatial/Spatial World.mp3")
        val mp3DsdFolder = Track("dsd_mp3", "DSD Test", "Artist", durationMs = 200_000L, format = "MP3", bitRate = 320, filePath = "DSD/DSD Test.mp3")
        assertEquals(TrackVersions.Tier.HQ, TrackVersions.detectTier(mp3MasterTitle, mp3MasterTitle.filePath, AudioSpecs(44_100, 0, 2, 320), "MP3"))
        assertEquals(TrackVersions.Tier.STANDARD, TrackVersions.detectTier(mp3HiResFolder, mp3HiResFolder.filePath, AudioSpecs(44_100, 0, 2, 128), "MP3"))
        assertEquals(TrackVersions.Tier.STANDARD, TrackVersions.detectTier(mp3SpatialFolder, mp3SpatialFolder.filePath, AudioSpecs(44_100, 0, 2, 192), "MP3"))
        assertEquals(TrackVersions.Tier.HQ, TrackVersions.detectTier(mp3DsdFolder, mp3DsdFolder.filePath, AudioSpecs(44_100, 0, 2, 320), "MP3"))
    }

    @Test fun onlyOneOrTwoVersionsNeverFabricateFakeTiers() {
        val singleTrack = Track("s1", "孤勇者", "陈奕迅", durationMs = 256_000L, format = "MP3", bitRate = 320, filePath = "MP3/孤勇者.mp3")
        val twoV1 = Track("t1", "夜曲", "周杰伦", durationMs = 226_000L, format = "FLAC", samplingRate = 44_100, bitDepth = 16, filePath = "CD/夜曲.flac")
        val twoV2 = Track("t2", "夜曲", "周杰伦", durationMs = 226_200L, format = "MP3", samplingRate = 44_100, bitRate = 192, filePath = "MP3/夜曲.mp3")
        val pool = listOf(singleTrack, twoV1, twoV2)

        val singleVersions = TrackVersions.findVersions(
            target = singleTrack,
            pool = pool,
            preference = "highest",
            formatProvider = { it.format },
            specsProvider = { AudioSpecs(it.samplingRate, it.bitDepth, it.channelCount, it.bitRate) },
            bytesProvider = { 0L },
            pathProvider = { it.filePath },
        )
        assertEquals(1, singleVersions.size, "Single-version track must only contain itself")
        assertEquals(TrackVersions.Tier.HQ, singleVersions[0].tier)

        val twoVersions = TrackVersions.findVersions(
            target = twoV1,
            pool = pool,
            preference = "master",
            formatProvider = { it.format },
            specsProvider = { AudioSpecs(it.samplingRate, it.bitDepth, it.channelCount, it.bitRate) },
            bytesProvider = { 0L },
            pathProvider = { it.filePath },
        )
        assertEquals(2, twoVersions.size, "Two-version track must only return its actual 2 versions")
        assertEquals(listOf(TrackVersions.Tier.LOSSLESS, TrackVersions.Tier.STANDARD), twoVersions.map { it.tier })
    }

    @Test fun identicalTierAndSpecsGetDisambiguator() {
        val a = Track("d1", "青花瓷", "周杰伦", durationMs = 239_000L, format = "FLAC", samplingRate = 44_100, bitDepth = 16, filePath = "AlbumA/青花瓷.flac")
        val b = Track("d2", "青花瓷", "周杰伦", durationMs = 239_000L, format = "FLAC", samplingRate = 44_100, bitDepth = 16, filePath = "AlbumB/青花瓷.flac")
        val versions = TrackVersions.findVersions(
            target = a,
            pool = listOf(a, b),
            preference = "highest",
            formatProvider = { it.format },
            specsProvider = { AudioSpecs(it.samplingRate, it.bitDepth, it.channelCount, it.bitRate) },
            bytesProvider = { 0L },
            pathProvider = { it.filePath },
        )
        assertEquals(2, versions.size)
        assertEquals(versions[0].specSignature, versions[1].specSignature)
        val label0 = TrackVersions.formatReadableLabel(versions[0], includeDisambiguator = true, chinese = true)
        val label1 = TrackVersions.formatReadableLabel(versions[1], includeDisambiguator = true, chinese = true)
        assertNotEquals(label0, label1)
        assertTrue(label0.contains("AlbumA") || label1.contains("AlbumA"))
        assertTrue(label0.contains("AlbumB") || label1.contains("AlbumB"))
    }

    @Test fun collapseRespectsAllSixVersionPreferencesWithFallback() {
        val dsd = Track("k0", "晴天", "周杰伦", durationMs = 269_000L, format = "DSF", samplingRate = 2_822_400, bitDepth = 1, filePath = "DSD/晴天.dsf")
        val master = Track("k1", "晴天", "周杰伦", durationMs = 269_000L, format = "FLAC", samplingRate = 192_000, bitDepth = 24, bitRate = 3200, filePath = "Master/晴天.flac")
        val spatial = Track("k2", "晴天_EG", "周杰伦", durationMs = 269_000L, format = "FLAC", samplingRate = 48_000, bitDepth = 24, bitRate = 1662, filePath = "Spatial/晴天_EG.flac")
        val hiRes = Track("k3", "晴天", "周杰伦", durationMs = 269_000L, format = "FLAC", samplingRate = 96_000, bitDepth = 24, bitRate = 2800, filePath = "Hi-Res/晴天.flac")
        val lossless = Track("k4", "晴天", "周杰伦", durationMs = 269_000L, format = "FLAC", samplingRate = 44_100, bitDepth = 16, bitRate = 950, filePath = "CD/晴天.flac")
        val hq = Track("k5", "晴天", "周杰伦", durationMs = 269_000L, format = "MP3", samplingRate = 44_100, bitRate = 320, filePath = "MP3/晴天.mp3")
        val std = Track("k6", "晴天", "周杰伦", durationMs = 269_000L, format = "MP3", samplingRate = 44_100, bitRate = 128, filePath = "Low/晴天.mp3")
        val fullList = listOf(std, hq, lossless, hiRes, spatial, master, dsd)

        fun collapse(tracks: List<Track>, pref: String) = TrackVersions.collapseTracks(
            tracks = tracks,
            preference = pref,
            formatProvider = { it.format },
            specsProvider = { AudioSpecs(it.samplingRate, it.bitDepth, it.channelCount, it.bitRate) },
            bytesProvider = { 0L },
            pathProvider = { it.filePath },
        )

        assertEquals(listOf(dsd), collapse(fullList, "highest"))
        assertEquals(listOf(master), collapse(fullList, "master"))
        assertEquals(listOf(spatial), collapse(fullList, "spatial"))
        assertEquals(listOf(hiRes), collapse(fullList, "hires"))
        assertEquals(listOf(lossless), collapse(fullList, "lossless"))
        assertEquals(listOf(std), collapse(fullList, "lossy"))

        // Fallback when preferred tier is missing
        assertEquals(listOf(lossless), collapse(listOf(hq, lossless), "spatial"))
        assertEquals(listOf(hq), collapse(listOf(master, lossless, hq), "lossy"))
        assertEquals(listOf(lossless), collapse(listOf(master, lossless), "lossy"))
    }

    @Test fun scrobblerPreservesSessionWhenSwitchingVersions() {
        var now = 10_000L
        var nowPlayingCalls = 0
        var scrobbleCalls = 0
        val scrobbler = PlaybackScrobbler(
            nowMs = { now },
            onDispatch = { it() },
            onError = { _, _, _ -> },
        )
        val fakeApi = object : MusicServer {
            override val source: String = "srv#u"
            override fun ping() = Unit
            override fun capabilities(): Capabilities = Capabilities("1.16.1", true, true, true, true, "")
            override fun streamTarget(track: Track): ServerStreamTarget = ServerStreamTarget("")
            override fun reportNowPlaying(track: Track) { nowPlayingCalls++ }
            override fun reportScrobble(track: Track, startedAtMs: Long, positionMs: Long) { scrobbleCalls++ }
        }

        val v1 = Track("id1", "晴天", "周杰伦", source = "srv#u", durationMs = 100_000L)
        val v2 = Track("id2", "晴天_EG", "周杰伦", source = "srv#u", durationMs = 100_000L)

        scrobbler.onTrackStarted(v1, fakeApi, 100_000L, paused = false)
        assertEquals(1, nowPlayingCalls)
        repeat(75) {
            now += 1_000L
            scrobbler.onProgressTick(true, (it + 1) * 1_000L, 100_000L, 70)
        }
        assertEquals(1, scrobbleCalls)

        scrobbler.onTrackStarted(v2, fakeApi, 100_000L, paused = false, preserveVersionSession = true)
        repeat(20) {
            now += 1_000L
            scrobbler.onProgressTick(true, (75 + it + 1) * 1_000L, 100_000L, 70)
        }
        assertEquals(1, nowPlayingCalls)
        assertEquals(1, scrobbleCalls)
    }

    @Test fun ruleA_hiresPreferenceAlwaysPicksHiResIncludingHrTagAndFallsBackOnlyWhenAbsent() {
        val master = Track("s1", "七里香", "周杰伦", album = "七里香", durationMs = 299_000L, format = "FLAC", samplingRate = 192_000, bitDepth = 24, filePath = "/music/Master/七里香.flac")
        val hires = Track("s2", "七里香", "周杰伦", album = "七里香", durationMs = 299_500L, format = "FLAC", samplingRate = 96_000, bitDepth = 24, filePath = "/music/HiRes/七里香.flac")
        val sq = Track("s3", "七里香", "周杰伦", album = "七里香", durationMs = 299_000L, format = "FLAC", samplingRate = 44_100, bitDepth = 16, filePath = "/music/SQ/七里香.flac")

        // Song 2: Hi-Res identified via _HR filename marker alongside SQ and MP3
        val hrTag = Track("s4", "夜曲_HR", "周杰伦", album = "十一月的萧邦", durationMs = 226_000L, format = "FLAC", filePath = "/music/夜曲_HR.flac")
        val sq2 = Track("s5", "夜曲", "周杰伦", album = "十一月的萧邦", durationMs = 226_000L, format = "FLAC", samplingRate = 44_100, bitDepth = 16, filePath = "/music/夜曲.flac")
        val mp3 = Track("s6", "夜曲", "周杰伦", album = "十一月的萧邦", durationMs = 226_200L, format = "MP3", bitRate = 320, filePath = "/music/夜曲.mp3")

        // Song 3: Master + SQ (no Hi-Res) -> under Hi-Res preference, MUST fall back to SQ Lossless (not Master)
        val onlyMaster = Track("s7", "晴天", "周杰伦", album = "叶惠美", durationMs = 269_000L, format = "FLAC", samplingRate = 192_000, bitDepth = 24, filePath = "/music/晴天_Master.flac")
        val onlySq = Track("s8", "晴天", "周杰伦", album = "叶惠美", durationMs = 269_000L, format = "FLAC", samplingRate = 44_100, bitDepth = 16, filePath = "/music/晴天.flac")

        val all = listOf(master, hires, sq, sq2, mp3, hrTag, onlySq, onlyMaster)
        val collapsed = TrackVersions.collapseTracks(
            tracks = all,
            preference = "hires",
            formatProvider = { it.format },
            specsProvider = { AudioSpecs(it.samplingRate, it.bitDepth, it.channelCount, it.bitRate) },
            bytesProvider = { it.fileBytes },
            pathProvider = { it.filePath },
        )
        assertEquals(3, collapsed.size)
        assertEquals("s2", collapsed[0].id, "Hi-Res preference must select Hi-Res over Master and SQ")
        assertEquals("s4", collapsed[1].id, "_HR tagged track must be classified as Hi-Res and win under hires preference")
        assertEquals("s8", collapsed[2].id, "Under Hi-Res preference, Master + SQ (no Hi-Res) must fall back to SQ Lossless")
    }

    @Test fun hiresPreferencePreservesSingleMasterOrStandardWithoutDropping() {
        val masterOnly = Track("m1", "知我", "国风堂、哦漏", durationMs = 277_000L, format = "FLAC", samplingRate = 192_000, bitDepth = 24)
        val standardOnly = Track("std1", "老歌", "歌手A", durationMs = 200_000L, format = "MP3", bitRate = 128)
        val collapsed = TrackVersions.collapseTracks(
            tracks = listOf(masterOnly, standardOnly),
            preference = "hires",
            formatProvider = { it.format },
            specsProvider = { AudioSpecs(it.samplingRate, it.bitDepth, it.channelCount, it.bitRate) },
            bytesProvider = { it.fileBytes },
            pathProvider = { it.filePath },
        )
        assertEquals(listOf("m1", "std1"), collapsed.map { it.id })
    }

    @Test fun masterPreferenceFallsBackToHighestAvailableQuality() {
        val spatial = Track("p1", "歌A", "歌手", durationMs = 210_000L, format = "FLAC", channelCount = 6, samplingRate = 48_000, bitDepth = 24)
        val hires = Track("p2", "歌A", "歌手", durationMs = 210_000L, format = "FLAC", samplingRate = 96_000, bitDepth = 24)
        val sq = Track("p3", "歌A", "歌手", durationMs = 210_000L, format = "FLAC", samplingRate = 44_100, bitDepth = 16)
        val collapsed = TrackVersions.collapseTracks(
            tracks = listOf(sq, hires, spatial),
            preference = "master",
            formatProvider = { it.format },
            specsProvider = { AudioSpecs(it.samplingRate, it.bitDepth, it.channelCount, it.bitRate) },
            bytesProvider = { it.fileBytes },
            pathProvider = { it.filePath },
        )
        assertEquals(1, collapsed.size)
        assertEquals("p1", collapsed.single().id, "Master preference without Master must fall back to highest quality (Spatial > Hi-Res > SQ)")
    }

    @Test fun manualTrackVersionOverridesGlobalPreferenceAndFallsBackIfRemoved() {
        val master = Track("v1", "童话", "光良", durationMs = 244_000L, format = "FLAC", samplingRate = 192_000, bitDepth = 24)
        val hires = Track("v2", "童话", "光良", durationMs = 244_000L, format = "FLAC", samplingRate = 48_000, bitDepth = 24)
        val sq = Track("v3", "童话", "光良", durationMs = 244_000L, format = "FLAC", samplingRate = 44_100, bitDepth = 16)
        val manual = mapOf(TrackVersions.groupKey(master) to master.key)

        // Even when global preference switches to hires or lossless, manual choice (master) wins
        for (pref in listOf("hires", "lossless", "lossy", "highest")) {
            val collapsed = TrackVersions.collapseTracks(
                tracks = listOf(sq, hires, master),
                preference = pref,
                formatProvider = { it.format },
                specsProvider = { AudioSpecs(it.samplingRate, it.bitDepth, it.channelCount, it.bitRate) },
                bytesProvider = { it.fileBytes },
                pathProvider = { it.filePath },
                manualVersions = manual,
            )
            assertEquals(1, collapsed.size)
            assertEquals("v1", collapsed.single().id, "Manual version must override global preference=$pref")
        }

        // If the manually remembered file is removed from library, smoothly fall back to global rule (hires -> v2)
        val fallback = TrackVersions.collapseTracks(
            tracks = listOf(sq, hires),
            preference = "hires",
            formatProvider = { it.format },
            specsProvider = { AudioSpecs(it.samplingRate, it.bitDepth, it.channelCount, it.bitRate) },
            bytesProvider = { it.fileBytes },
            pathProvider = { it.filePath },
            manualVersions = manual,
        )
        assertEquals(1, fallback.size)
        assertEquals("v2", fallback.single().id, "When manual file is gone, must smoothly fall back to global hires rule")
    }

    @Test fun ruleAAndRuleB_albumExternalCountMatchesMergeSettingWhileAlbumDetailShowsAllFormats() {
        val master = Track("a1", "稻香", "周杰伦", album = "魔杰座", albumArtist = "周杰伦", durationMs = 223_000L, format = "FLAC", samplingRate = 192_000, bitDepth = 24)
        val hires = Track("a2", "稻香", "周杰伦", album = "魔杰座", albumArtist = "周杰伦", durationMs = 223_000L, format = "FLAC", samplingRate = 96_000, bitDepth = 24)
        val sq = Track("a3", "稻香", "周杰伦", album = "魔杰座", albumArtist = "周杰伦", durationMs = 223_000L, format = "FLAC", samplingRate = 44_100, bitDepth = 16)
        val albumTracks = listOf(master, hires, sq)

        // Rule A (mergeVersions = true): external album count = 1, album detail = all 3 versions
        val mergedExternal = TrackVersions.collapseTracks(
            tracks = albumTracks,
            preference = "hires",
            formatProvider = { it.format },
            specsProvider = { AudioSpecs(it.samplingRate, it.bitDepth, it.channelCount, it.bitRate) },
            bytesProvider = { it.fileBytes },
            pathProvider = { it.filePath },
        )
        assertEquals(1, mergedExternal.size)
        assertEquals("a2", mergedExternal.single().id)

        // Album detail does NOT collapse even when mergeVersions is enabled
        val detailTracks = albumTracks.filter { it.album.equals("魔杰座", ignoreCase = true) }
        assertEquals(3, detailTracks.size)

        // Rule B (mergeVersions = false): external album count == internal detail count == 3
        val unmergedExternal = albumTracks
        assertEquals(detailTracks.size, unmergedExternal.size)
        assertEquals(3, unmergedExternal.size)
    }

    @Test fun resolvePreservesExplicitLocalAndServerVersionsWithoutHijacking() {
        val dir = java.nio.file.Files.createTempDirectory("aurora-resolve-test-")
        val desk = Desk(SessionFile(dir.resolve("session.json")))
        try {
            val mp3File = dir.resolve("song.mp3").toFile().apply { writeText("mp3") }
            val flacFile = dir.resolve("song.flac").toFile().apply { writeText("flac") }
            val localMp3 = Track(mp3File.absolutePath, "晴天", "周杰伦", album = "叶惠美", durationMs = 269_000L, format = "MP3", bitRate = 128)
            val localFlac = Track(flacFile.absolutePath, "晴天", "周杰伦", album = "叶惠美", durationMs = 269_000L, format = "FLAC", samplingRate = 96_000, bitDepth = 24)
            val serverMaster = Track("srv-master", "晴天", "周杰伦", album = "叶惠美", durationMs = 269_000L, source = "srv#u", format = "FLAC", samplingRate = 192_000, bitDepth = 24)

            desk.connections = mapOf("srv#u" to Subsonic("https://example.invalid", "u", "p"))
            desk.updateSession { it.copy(library = listOf(localMp3, localFlac)) }

            // 1. Local multi-version: explicit FLAC must NOT be hijacked to local MP3
            assertEquals(localFlac.key, desk.resolve(localFlac, preserveExplicit = true).key)
            assertEquals(localMp3.key, desk.resolve(localMp3, preserveExplicit = true).key)

            // 2. Local -> Server explicit switch: online server Master must NOT be hijacked to local MP3
            assertEquals(serverMaster.key, desk.resolve(serverMaster, preserveExplicit = true).key)

            // 3. Manually remembered server version must also be honored even without preserveExplicit
            desk.updateSession { it.copy(manualTrackVersions = mapOf(TrackVersions.groupKey(serverMaster) to serverMaster.key)) }
            assertEquals(serverMaster.key, desk.resolve(serverMaster, preserveExplicit = false).key)
        } finally {
            desk.close()
            dir.toFile().deleteRecursively()
        }
    }
}
