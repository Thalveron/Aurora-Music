package aurora

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.jsonObject
import org.junit.Rule
import org.junit.rules.TemporaryFolder
import java.io.ByteArrayInputStream
import java.io.File
import javax.sound.sampled.AudioFileFormat
import javax.sound.sampled.AudioFormat
import javax.sound.sampled.AudioInputStream
import javax.sound.sampled.AudioSystem
import kotlin.test.*
import aurora.features.library.*
import aurora.features.servers.*

class AudioQualitySpecsTest {
    @get:Rule val temp = TemporaryFolder()

    @Test fun parseChannelCountHandlesNumericAndDescriptiveLabels() {
        assertEquals(1, parseChannelCount("Mono"))
        assertEquals(2, parseChannelCount("Stereo"))
        assertEquals(2, parseChannelCount("Joint Stereo"))
        assertEquals(2, parseChannelCount("2"))
        assertEquals(6, parseChannelCount("5.1"))
        assertEquals(6, parseChannelCount("6"))
        assertEquals(8, parseChannelCount("7.1"))
        assertEquals(0, parseChannelCount(""))
        assertEquals(0, parseChannelCount(null))
    }

    @Test fun localWavScanExtractsRealAudioSpecs() {
        val wav = File(temp.root, "hires-sample.wav")
        val format = AudioFormat(96000f, 24, 2, true, false)
        val frames = ByteArray(9600 * 6) // 0.1s of 24-bit stereo 96kHz PCM
        val stream = AudioInputStream(ByteArrayInputStream(frames), format, (frames.size / 6).toLong())
        AudioSystem.write(stream, AudioFileFormat.Type.WAVE, wav)

        val specs = readLocalAudioSpecs(wav)
        assertEquals(96000, specs.samplingRate)
        assertEquals(24, specs.bitDepth)
        assertEquals(2, specs.channelCount)
        assertTrue(specs.bitRate > 0)
    }

    @Test fun jellyfinParsesMediaStreamAudioSpecs() {
        val api = Jellyfin("http://127.0.0.1:8096", "fixture-key")
        val body = """
            {
              "Items": [
                {
                  "Id": "jf-1",
                  "Name": "Hi-Res Track",
                  "AlbumArtist": "Artist",
                  "Album": "Album",
                  "Path": "/music/hires.flac",
                  "RunTimeTicks": 1800000000,
                  "MediaSources": [
                    {
                      "Container": "flac",
                      "Size": 52428800,
                      "Bitrate": 4608000,
                      "MediaStreams": [
                        {
                          "Type": "Audio",
                          "Codec": "flac",
                          "SampleRate": 192000,
                          "BitDepth": 24,
                          "Channels": 2,
                          "BitRate": 4608000
                        }
                      ]
                    }
                  ]
                },
                {
                  "Id": "jf-2",
                  "Name": "Minimal Track",
                  "Path": "/music/plain.mp3"
                }
              ]
            }
        """.trimIndent()
        val songs = api.songsFrom(body)
        assertEquals(2, songs.size)
        val hiRes = songs[0].track
        assertEquals("FLAC", hiRes.format)
        assertEquals(192000, hiRes.samplingRate)
        assertEquals(24, hiRes.bitDepth)
        assertEquals(2, hiRes.channelCount)
        assertEquals(4608, hiRes.bitRate)
        assertEquals(52428800L, hiRes.fileBytes)
        assertEquals("/music/hires.flac", hiRes.filePath)

        val minimal = songs[1].track
        assertEquals("MP3", minimal.format)
        assertEquals(0, minimal.samplingRate)
        assertEquals(0, minimal.bitDepth)
        assertEquals(0, minimal.channelCount)
        assertEquals(0, minimal.bitRate)
    }

    @Test fun plexParsesMediaAndAudioStreamSpecs() {
        val api = Plex("http://127.0.0.1:32400", "plex-token")
        val body = """
            {
              "MediaContainer": {
                "Metadata": [
                  {
                    "ratingKey": "101",
                    "title": "Surround Master",
                    "grandparentTitle": "Orchestra",
                    "parentTitle": "Symphony",
                    "duration": "240000",
                    "Media": [
                      {
                        "container": "flac",
                        "bitrate": 3200,
                        "audioChannels": 6,
                        "Part": [
                          {
                            "id": "part-101",
                            "size": "68157440",
                            "file": "/media/Master/Symphony.flac",
                            "Stream": [
                              {
                                "streamType": 2,
                                "samplingRate": 96000,
                                "bitDepth": 24,
                                "channels": 6,
                                "bitrate": 3200
                              }
                            ]
                          }
                        ]
                      }
                    ]
                  }
                ]
              }
            }
        """.trimIndent()
        val songs = api.parseTracks(body)
        assertEquals(1, songs.size)
        val track = songs.first().track
        assertEquals("FLAC", track.format)
        assertEquals(96000, track.samplingRate)
        assertEquals(24, track.bitDepth)
        assertEquals(6, track.channelCount)
        assertEquals(3200, track.bitRate)
        assertEquals(68157440L, track.fileBytes)
        assertEquals("/media/Master/Symphony.flac", track.filePath)
    }

    @Test fun openSubsonicParsesAudioSpecFields() {
        val sub = Subsonic("https://music.example", "user", "pass")
        val method = Subsonic::class.java.getDeclaredMethod("song", kotlinx.serialization.json.JsonObject::class.java)
        method.isAccessible = true
        val jsonObj = Json.parseToJsonElement(
            """{"id":"s-1","title":"Studio Master","artist":"Singer","album":"LP","suffix":"flac","duration":210,"size":44564480,"path":"Hi-Res/Singer/LP/01.flac","samplingRate":96000,"bitDepth":24,"channelCount":2,"bitRate":2822}""",
        ).jsonObject
        val parsed = method.invoke(sub, jsonObj) as ServerSong
        assertEquals("FLAC", parsed.track.format)
        assertEquals(96000, parsed.track.samplingRate)
        assertEquals(24, parsed.track.bitDepth)
        assertEquals(2, parsed.track.channelCount)
        assertEquals(2822, parsed.track.bitRate)
        assertEquals(44564480L, parsed.track.fileBytes)
        assertEquals("Hi-Res/Singer/LP/01.flac", parsed.track.filePath)
    }
}
