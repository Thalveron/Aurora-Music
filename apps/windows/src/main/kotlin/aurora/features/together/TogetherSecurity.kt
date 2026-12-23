package aurora.features.together

import java.security.KeyFactory
import java.security.KeyPair
import java.security.KeyPairGenerator
import java.security.MessageDigest
import java.security.PrivateKey
import java.security.PublicKey
import java.security.SecureRandom
import java.security.spec.X509EncodedKeySpec
import java.util.Base64
import javax.crypto.Cipher
import javax.crypto.KeyAgreement
import javax.crypto.Mac
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec
import aurora.core.network.*
import aurora.features.library.*

internal object TogetherCrypto {
    private const val KEY_INFO = "aurora-together-key-v1"
    private const val SAS_LABEL = "aurora-together-sas-v1"
    private val random = SecureRandom()

    fun keyPair(): KeyPair = KeyPairGenerator.getInstance("X25519").generateKeyPair()

    fun encodeKey(key: PublicKey): String =
        Base64.getUrlEncoder().withoutPadding().encodeToString(key.encoded)

    fun decodeKey(value: String): PublicKey? = runCatching {
        KeyFactory.getInstance("X25519").generatePublic(
            X509EncodedKeySpec(Base64.getUrlDecoder().decode(value)),
        )
    }.getOrNull()

    fun shared(privateKey: PrivateKey, publicKey: PublicKey): ByteArray =
        KeyAgreement.getInstance("X25519").run {
            init(privateKey)
            doPhase(publicKey, true)
            generateSecret()
        }

    fun deriveKey(
        shared: ByteArray,
        roomId: String,
        epoch: Long,
        targetPublic: String,
        sourcePublic: String,
    ): ByteArray {
        val salt = MessageDigest.getInstance("SHA-256")
            .digest("aurora-together-salt-v1|$roomId|$epoch".toByteArray(Charsets.UTF_8))
        val info = "$KEY_INFO|$roomId|$epoch|$targetPublic|$sourcePublic".toByteArray(Charsets.UTF_8)
        return hkdf(shared, salt, info)
    }

    fun inviteProof(secret: String, roomId: String, epoch: Long): String {
        val key = TogetherInvite.decodeBytes(secret, 24) ?: return ""
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(key, "HmacSHA256"))
        return Base64.getUrlEncoder().withoutPadding()
            .encodeToString(mac.doFinal("invite|$roomId|$epoch".toByteArray(Charsets.UTF_8)))
    }

    fun codeProof(code: String, roomId: String, epoch: Long): String {
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(roomId.toByteArray(Charsets.UTF_8), "HmacSHA256"))
        return Base64.getUrlEncoder().withoutPadding()
            .encodeToString(mac.doFinal("code|$epoch|$code".toByteArray(Charsets.UTF_8)))
    }

    fun deriveMediaKey(token: String, roomId: String): ByteArray {
        val salt = MessageDigest.getInstance("SHA-256")
            .digest("aurora-together-media|$roomId".toByteArray(Charsets.UTF_8))
        return hkdf(token.toByteArray(Charsets.UTF_8), salt, "media-v1".toByteArray(Charsets.UTF_8))
    }

    fun tokenHash(token: String): String {
        val digest = MessageDigest.getInstance("SHA-256").digest(token.toByteArray(Charsets.UTF_8))
        return Base64.getUrlEncoder().withoutPadding().encodeToString(digest)
    }

    fun encrypt(key: ByteArray, roomId: String, plain: ByteArray): ByteArray {
        val nonce = ByteArray(12).also(random::nextBytes)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, SecretKeySpec(key, "AES"), GCMParameterSpec(128, nonce))
        cipher.updateAAD(roomId.toByteArray(Charsets.UTF_8))
        val encrypted = cipher.doFinal(plain)
        return nonce + encrypted
    }

    fun decrypt(key: ByteArray, roomId: String, frame: ByteArray): ByteArray {
        require(frame.size > 12) { "invalid together frame" }
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(
            Cipher.DECRYPT_MODE,
            SecretKeySpec(key, "AES"),
            GCMParameterSpec(128, frame.copyOfRange(0, 12)),
        )
        cipher.updateAAD(roomId.toByteArray(Charsets.UTF_8))
        return cipher.doFinal(frame, 12, frame.size - 12)
    }

    fun sas(key: ByteArray): String {
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(key, "HmacSHA256"))
        val digest = mac.doFinal(SAS_LABEL.toByteArray(Charsets.UTF_8))
        val number = (java.nio.ByteBuffer.wrap(digest, 0, 4).int.toLong() and 0x7fff_ffffL) % 1_000_000
        return "%06d".format(number)
    }

    private fun hkdf(ikm: ByteArray, salt: ByteArray, info: ByteArray, length: Int = 32): ByteArray {
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(salt, "HmacSHA256"))
        val prk = mac.doFinal(ikm)
        mac.init(SecretKeySpec(prk, "HmacSHA256"))
        val out = ByteArray(length)
        var previous = ByteArray(0)
        var offset = 0
        var counter = 1
        while (offset < length) {
            mac.reset()
            mac.update(previous)
            mac.update(info)
            mac.update(counter.toByte())
            previous = mac.doFinal()
            val take = minOf(previous.size, length - offset)
            previous.copyInto(out, offset, 0, take)
            offset += take
            counter++
        }
        return out
    }
}
