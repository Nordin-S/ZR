package dev.zr

import java.io.DataInputStream
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.Socket
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.security.SecureRandom
import javax.crypto.Cipher
import javax.crypto.Mac
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

private const val NONCE = 16
private const val TAG_BYTES = 16
/** Largest record taken from the host: one encoded frame. */
private const val MAX_RECORD = 64 shl 20
private const val HANDSHAKE_TIMEOUT_MS = 5000

/**
 * The headset's end of an encrypted connection (proto/wire.md, Security; host/src/secure.rs is the other end): a
 * nonce from each side, per-direction AES-256-GCM keys derived from the pairing key and both nonces, then one
 * record per write. [input] and [output] stand in for the socket's own streams; every message must be one write.
 */
class Secure private constructor(sock: Socket, sendKey: ByteArray, recvKey: ByteArray) {
    val input: InputStream = Input(DataInputStream(sock.getInputStream()), recvKey)
    val output: OutputStream = Output(sock.getOutputStream(), sendKey)

    companion object {
        /** Handshake on a connected socket. [keyHex] is the pairing key, 64 hex digits. */
        fun connect(sock: Socket, keyHex: String): Secure {
            val key = parseKey(keyHex)
            val mine = ByteArray(NONCE).also { SecureRandom().nextBytes(it) }
            val theirs = ByteArray(NONCE)
            sock.soTimeout = HANDSHAKE_TIMEOUT_MS
            sock.getOutputStream().write(mine)
            DataInputStream(sock.getInputStream()).readFully(theirs)
            sock.soTimeout = 0
            val salt = mine + theirs // the client's nonce first, as on the host
            val prk = hmac(salt, key)
            return Secure(
                sock,
                hmac(prk, "zr headset to host".toByteArray() + 1.toByte()),
                hmac(prk, "zr host to headset".toByteArray() + 1.toByte()),
            )
        }

        private fun parseKey(hex: String): ByteArray {
            val t = hex.trim()
            require(t.length == 64) { "pairing key must be 64 hex digits" }
            return ByteArray(32) { t.substring(2 * it, 2 * it + 2).toInt(16).toByte() }
        }

        /** HMAC-SHA256: HKDF's extract, and its expand for one 32-byte block (info followed by the counter 1). */
        private fun hmac(key: ByteArray, data: ByteArray): ByteArray =
            Mac.getInstance("HmacSHA256").run {
                init(SecretKeySpec(key, "HmacSHA256"))
                doFinal(data)
            }

        private fun nonce(counter: Long): GCMParameterSpec {
            val n = ByteBuffer.allocate(12).order(ByteOrder.LITTLE_ENDIAN)
            n.putInt(0).putLong(counter)
            return GCMParameterSpec(TAG_BYTES * 8, n.array())
        }
    }

    private class Input(private val raw: DataInputStream, key: ByteArray) : InputStream() {
        private val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        private val spec = SecretKeySpec(key, "AES")
        private var counter = 0L
        private var plain = ByteArray(0)
        private var at = 0

        private fun fill(): Boolean {
            while (at == plain.size) {
                val len = Integer.reverseBytes(raw.readInt())
                if (len < TAG_BYTES || len > MAX_RECORD + TAG_BYTES) throw IOException("bad record length $len")
                val sealed = ByteArray(len)
                raw.readFully(sealed)
                cipher.init(Cipher.DECRYPT_MODE, spec, nonce(counter++))
                // A wrong key fails here: the host isn't the one this headset is paired with.
                plain = cipher.doFinal(sealed)
                at = 0
            }
            return true
        }

        override fun read(): Int {
            fill()
            return plain[at++].toInt() and 0xff
        }

        override fun read(b: ByteArray, off: Int, len: Int): Int {
            if (len == 0) return 0
            fill()
            val n = minOf(len, plain.size - at)
            System.arraycopy(plain, at, b, off, n)
            at += n
            return n
        }

        override fun available(): Int = plain.size - at
    }

    private class Output(private val raw: OutputStream, key: ByteArray) : OutputStream() {
        private val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        private val spec = SecretKeySpec(key, "AES")
        private var counter = 0L

        override fun write(b: Int) = write(byteArrayOf(b.toByte()), 0, 1)

        /** One record. Synchronized, so records from different threads go out whole and in counter order. */
        @Synchronized
        override fun write(b: ByteArray, off: Int, len: Int) {
            cipher.init(Cipher.ENCRYPT_MODE, spec, nonce(counter++))
            val sealed = cipher.doFinal(b, off, len)
            val record = ByteBuffer.allocate(4 + sealed.size).order(ByteOrder.LITTLE_ENDIAN)
            record.putInt(sealed.size).put(sealed)
            raw.write(record.array())
        }

        override fun flush() = raw.flush()
    }
}
