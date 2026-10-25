package dev.zr

import android.media.MediaCodec
import android.media.MediaFormat
import android.util.Log
import android.view.Surface
import java.io.BufferedInputStream
import java.io.DataInputStream
import java.io.OutputStream
import java.net.InetSocketAddress
import java.net.Socket
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.concurrent.thread

private const val TAG = "zr"
private const val HELLO = 1
private const val VIDEO = 2
private const val PING = 3
private const val PONG = 4
private const val READY = 5
private const val REPORT = 6

/**
 * Wire v0 client (proto/wire.md): receives one window's HEVC stream and decodes it straight into a Surface.
 * The video path never touches C#; Unity only reads the stream size and hands over the panel's surface.
 */
class Stream(private val host: String, private val port: Int) {
    @Volatile var width = 0
        private set
    @Volatile var height = 0
        private set
    @Volatile var framesDecoded = 0L
        private set

    private val surfaceLock = Object()
    @Volatile private var surface: Surface? = null
    @Volatile private var running = true
    @Volatile private var socket: Socket? = null
    private val clock = Clock()

    fun start() {
        thread(name = "zr-stream") {
            while (running) {
                try {
                    session()
                } catch (e: Exception) {
                    if (running) Log.w(TAG, "session ended: $e")
                }
                if (running) Thread.sleep(1000)
            }
        }
    }

    fun setSurface(s: Surface) {
        synchronized(surfaceLock) {
            surface = s
            surfaceLock.notifyAll()
        }
    }

    fun stop() {
        running = false
        socket?.close()
        synchronized(surfaceLock) { surfaceLock.notifyAll() }
    }

    private fun session() {
        val sock = Socket()
        socket = sock
        sock.tcpNoDelay = true
        sock.connect(InetSocketAddress(host, port), 2000)
        val input = DataInputStream(BufferedInputStream(sock.getInputStream(), 1 shl 16))
        val out = sock.getOutputStream()
        var codec: MediaCodec? = null
        val threads = mutableListOf<Thread>()
        val alive = booleanArrayOf(true)
        try {
            val (kind, len) = readHeader(input)
            check(kind == HELLO) { "expected HELLO, got $kind" }
            val version = readU16(input)
            check(version == 0) { "unsupported wire version $version" }
            val w = readU16(input)
            val h = readU16(input)
            input.skipBytes(len - 1 - 6)
            Log.i(TAG, "connected: stream ${w}x$h")
            // Unity sizes the panel from these, then hands over its surface.
            width = w
            height = h
            val target = synchronized(surfaceLock) {
                while (surface == null && running) surfaceLock.wait()
                surface
            } ?: return

            val format = MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_HEVC, w, h)
            format.setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
            format.setInteger("vendor.qti-ext-dec-low-latency.enable", 1)
            format.setInteger(MediaFormat.KEY_PRIORITY, 0)
            val dec = MediaCodec.createDecoderByType(MediaFormat.MIMETYPE_VIDEO_HEVC)
            codec = dec
            dec.configure(format, target, null, 0)
            dec.start()

            val received = LongArray(256)
            threads += thread(name = "zr-decode-out") { drain(dec, out, received, alive) }
            threads += thread(name = "zr-ping") { ping(out, alive) }
            send(out, READY, 0) {}

            while (running) {
                val (k, n) = readHeader(input)
                when (k) {
                    VIDEO -> {
                        val frameId = readU32(input)
                        readU64(input) // presented host_ns: the host does the latency maths
                        val size = n - 1 - 12
                        var index: Int
                        do {
                            index = dec.dequeueInputBuffer(100_000)
                        } while (index < 0 && running)
                        if (index < 0) break
                        val buf = dec.getInputBuffer(index)!!
                        check(buf.capacity() >= size) { "access unit of $size bytes exceeds input buffer" }
                        buf.clear()
                        if (buf.hasArray()) {
                            input.readFully(buf.array(), buf.arrayOffset(), size)
                        } else {
                            val tmp = ByteArray(size)
                            input.readFully(tmp)
                            buf.put(tmp)
                        }
                        received[frameId and 255] = System.nanoTime()
                        dec.queueInputBuffer(index, 0, size, frameId.toLong(), 0)
                    }
                    PONG -> {
                        val t0 = readU64(input)
                        val t1 = readU64(input)
                        val t2 = readU64(input)
                        clock.update(t0, t1, t2, System.nanoTime())
                    }
                    else -> input.skipBytes(n - 1)
                }
            }
        } finally {
            alive[0] = false
            sock.close()
            threads.forEach { it.join(500) }
            codec?.let {
                try {
                    it.stop()
                } catch (_: Exception) {
                }
                it.release()
            }
        }
    }

    /** Render each decoded frame immediately and report its timings to the host. */
    private fun drain(dec: MediaCodec, out: OutputStream, received: LongArray, alive: BooleanArray) {
        val info = MediaCodec.BufferInfo()
        try {
            while (alive[0]) {
                val index = dec.dequeueOutputBuffer(info, 10_000)
                if (index < 0) continue
                dec.releaseOutputBuffer(index, true)
                val decoded = System.nanoTime()
                framesDecoded++
                val frameId = info.presentationTimeUs.toInt()
                val offset = clock.offset ?: continue
                send(out, REPORT, 20) {
                    it.putInt(frameId)
                    it.putLong(received[frameId and 255] + offset)
                    it.putLong(decoded + offset)
                }
            }
        } catch (e: Exception) {
            if (alive[0]) Log.w(TAG, "decoder output: $e")
        }
    }

    private fun ping(out: OutputStream, alive: BooleanArray) {
        try {
            var sent = 0
            while (alive[0]) {
                send(out, PING, 8) { it.putLong(System.nanoTime()) }
                // A quick burst gets a good offset before the first reports.
                Thread.sleep(if (++sent < 8) 50 else 1000)
            }
        } catch (_: Exception) {
        }
    }

    private fun send(out: OutputStream, kind: Int, payload: Int, fill: (ByteBuffer) -> Unit) {
        val b = ByteBuffer.allocate(5 + payload).order(ByteOrder.LITTLE_ENDIAN)
        b.putInt(1 + payload)
        b.put(kind.toByte())
        fill(b)
        synchronized(out) { out.write(b.array()) }
    }

    private fun readHeader(input: DataInputStream): Pair<Int, Int> {
        val len = readU32(input)
        val kind = input.readUnsignedByte()
        return kind to len
    }

    private fun readU16(input: DataInputStream) = java.lang.Short.reverseBytes(input.readShort()).toInt() and 0xffff
    private fun readU32(input: DataInputStream) = Integer.reverseBytes(input.readInt())
    private fun readU64(input: DataInputStream) = java.lang.Long.reverseBytes(input.readLong())
}

/** Host clock offset from PING/PONG round trips; the lowest-rtt recent sample is the least skewed. */
private class Clock {
    private val samples = ArrayDeque<Pair<Long, Long>>() // (rtt, offset)
    @Volatile var offset: Long? = null
        private set

    @Synchronized fun update(t0: Long, t1: Long, t2: Long, t3: Long) {
        val rtt = (t3 - t0) - (t2 - t1)
        samples.addLast(rtt to ((t1 - t0) + (t2 - t3)) / 2)
        if (samples.size > 16) samples.removeFirst()
        offset = samples.minBy { it.first }.second
    }
}
