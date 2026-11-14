package dev.zr

import android.content.Context
import android.media.MediaCodec
import android.net.wifi.WifiManager
import android.media.MediaFormat
import android.os.Build
import android.os.Handler
import android.os.HandlerThread
import android.view.Choreographer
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
private const val POINTER = 7
private const val SCROLL = 8
private const val LIST = 9
private const val OPEN = 10
private const val WINDOW = 11
private const val RESIZE = 12
private const val PLACE = 13
private const val PLACED = 14
private const val SHOW = 15
private const val APPS = 16
private const val LAUNCH = 17
private const val STATUS = 18
private const val ACTION = 19
private const val AI = 20
private const val VIEW = 21
private const val TEXT = 22
private const val KEY = 23
private const val COMPANION = 24
private const val COMPANION_EVENT = 25
private const val VOICE = 26
private const val HEAR = 27
private const val VERSION = 16
/** The host pads pictures smaller than this to it, the decoder's smallest size; the picture is the top-left. */
private const val MIN_CODED = 128
/**
 * Presentation time per frame id, in µs: the host's encode rate (90 fps). The decoder carries the frame id through as
 * the timestamp, and the Quest's driver admits a new decoder only if every decoder's macroblocks times its frame rate,
 * estimated from these timestamps, fit the hardware. Frame ids 1 µs apart read as ~1M fps, so a large panel left no
 * room for a second decoder at any size.
 */
private const val FRAME_US = 11_111L

/**
 * Wire client (proto/wire.md): receives one window's HEVC stream and decodes it straight into a Surface.
 * The video path never touches C#; Unity only reads the stream size and hands over the panel's surface.
 */
class Stream(private val host: String, private val port: Int, private val window: Int, private val key: String) {
    /**
     * Stream size from HELLO as `bufW shl 48 or bufH shl 32 or logicalW shl 16 or logicalH`, 0 before the first
     * one. Packed so Unity never reads half an update.
     */
    @Volatile var size = 0L
        private set
    /**
     * Decoder output as `bufW shl 48 or bufH shl 32 or picW shl 16 or picH`, 0 until it is known. The decoder
     * pads its buffers to its block alignment and the overlay shows the whole buffer, ignoring the crop, so
     * Unity crops to the picture itself.
     */
    @Volatile var crop = 0L
        private set
    @Volatile var framesDecoded = 0L
        private set

    private val surfaceLock = Object()
    @Volatile private var surface: Surface? = null
    @Volatile private var running = true
    @Volatile private var socket: Socket? = null
    @Volatile private var out: OutputStream? = null
    /** The frame last handed to the panel; input is placed in its picture. -1 until one is shown. */
    @Volatile private var shownFrame = -1L
    /** True while a session waits for Unity's surface. */
    @Volatile private var waiting = false
    /**
     * The stream size (packed as [size]) at which a decoder died before showing a single frame, 0 if none since
     * Unity last asked. On the Quest 2 that's the hardware decoder out of capacity with other panels decoding
     * (OMX_ErrorInsufficientResources), so Unity shrinks the window; drained by [takeStartFailure].
     */
    @Volatile private var startFailure = 0L
    /** Why sessions ended, for Unity to show; drained by [takeError]. */
    private val errors = java.util.concurrent.ConcurrentLinkedQueue<String>()
    private val clock = Clock()
    private val waits = Waits(window)

    fun start() {
        thread(name = "zr-stream") {
            while (running) {
                try {
                    session()
                } catch (e: Exception) {
                    if (running) {
                        Log.w(TAG, "window $window: session ended: $e")
                        errors.add("session ended: $e")
                        // The surface may be what failed (a decoder dies on a surface Unity has destroyed), and a
                        // reconnect at the same size would reuse it and fail the same way. A fresh one costs Unity
                        // a layer rebuild.
                        synchronized(surfaceLock) { surface = null }
                    }
                }
                if (running) Thread.sleep(1000)
            }
        }
    }

    /** Unity hands over the panel's surface along with the [size] it was created for. */
    fun setSurface(s: Surface, forSize: Long) {
        synchronized(surfaceLock) {
            // A surface built for a size we have since moved away from is about to be destroyed by Unity.
            if (forSize != size) return
            surface = s
            surfaceLock.notifyAll()
        }
    }

    /**
     * Where the ray hits the panel (0..1, top-left origin) and the buttons held (1 left, 2 right, 4 middle).
     * Called from Unity's thread; a failed send is left to the session thread to notice.
     */
    fun pointer(u: Float, v: Float, buttons: Int) {
        val o = out ?: return
        val frame = shownFrame
        if (frame < 0) return
        try {
            send(o, POINTER, 13) {
                it.putInt(frame.toInt())
                it.putFloat(u)
                it.putFloat(v)
                it.put(buttons.toByte())
            }
        } catch (_: Exception) {
        }
    }

    /** In 1/120 wheel notches; positive is up / right. */
    fun scroll(vertical: Int, horizontal: Int) {
        val o = out ?: return
        try {
            send(o, SCROLL, 4) {
                it.putShort(vertical.coerceIn(-32768, 32767).toShort())
                it.putShort(horizontal.coerceIn(-32768, 32767).toShort())
            }
        } catch (_: Exception) {
        }
    }

    /**
     * The window size the user dragged the panel to, in layout px; the host answers with a new HELLO. False if it
     * couldn't be sent, so Unity can show that.
     */
    fun resize(logicalW: Int, logicalH: Int): Boolean {
        val o = out ?: return false
        return try {
            send(o, RESIZE, 4) {
                it.putShort(logicalW.coerceIn(1, 65535).toShort())
                it.putShort(logicalH.coerceIn(1, 65535).toShort())
            }
            true
        } catch (_: Exception) {
            false
        }
    }

    /** VR keyboard text for this window; the host types it through the user's keymap. False if not sent. */
    fun text(text: String): Boolean = sendStr(TEXT, text)

    /** One key combo for this window (`Return`, `BackSpace`, `ctrl+c`: host/src/keymap.rs names). */
    fun key(combo: String): Boolean = sendStr(KEY, combo)

    private fun sendStr(kind: Int, v: String): Boolean {
        val o = out ?: return false
        val bytes = v.toByteArray(Charsets.UTF_8)
        if (bytes.size > 4000) return false // the host refuses messages over 4096 bytes
        return try {
            // When it left, in host time, so the host can time the keyboard's input to the window's response.
            val sent = clock.offset?.let { System.nanoTime() + it } ?: 0L
            send(o, kind, 2 + bytes.size + 8) {
                it.putShort(bytes.size.toShort())
                it.put(bytes)
                it.putLong(sent)
            }
            true
        } catch (_: Exception) {
            false
        }
    }

    /** Unity rebuilds the panel's layer when this is true at a size it already has a layer for. */
    fun needsSurface(): Boolean = waiting && surface == null

    fun takeError(): String? = errors.poll()

    fun takeStartFailure(): Long {
        val f = startFailure
        startFailure = 0
        return f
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
        val secure = Secure.connect(sock, key)
        val input = DataInputStream(BufferedInputStream(secure.input, 1 shl 16))
        val out = secure.output
        send(out, OPEN, 6) {
            it.putShort(VERSION.toShort())
            it.putInt(window)
        }
        shownFrame = -1L
        this.out = out
        val alive = booleanArrayOf(true)
        val pinger = thread(name = "zr-ping") { ping(out, alive) }
        val received = LongArray(256)
        // Each frame's presentation on the host (host ns), for the link monitor's frame latency.
        val presented = LongArray(256)
        var decoder: Decoder? = null
        try {
            while (running) {
                val (k, n) = readHeader(input)
                when (k) {
                    // The first HELLO, and a new one whenever the window changes size.
                    HELLO -> {
                        val version = readU16(input)
                        check(version == VERSION) { "unsupported wire version $version" }
                        val w = readU16(input)
                        val h = readU16(input)
                        val logicalW = readU16(input)
                        val logicalH = readU16(input)
                        input.skipBytes(n - 1 - 10)
                        Log.i(TAG, "stream ${w}x$h, logical ${logicalW}x$logicalH")
                        // Released before Unity can see the new size, because Unity then destroys the surface
                        // this decoder renders into.
                        decoder?.release()
                        decoder = null
                        crop = 0
                        val packed = (w.toLong() shl 48) or (h.toLong() shl 32) or
                            (logicalW.toLong() shl 16) or logicalH.toLong()
                        val target = awaitSurface(packed) ?: return
                        decoder = Decoder(target, maxOf(w, MIN_CODED), maxOf(h, MIN_CODED), out, received, presented)
                        send(out, READY, 0) {}
                    }
                    VIDEO -> {
                        val dec = checkNotNull(decoder) { "VIDEO before HELLO" }.codec
                        val frameId = readU32(input)
                        // The host does the latency maths for its reports; this is for the link monitor.
                        presented[frameId and 255] = readU64(input)
                        val auSize = n - 1 - 12
                        var index: Int
                        do {
                            index = dec.dequeueInputBuffer(100_000)
                        } while (index < 0 && running)
                        if (index < 0) break
                        val buf = dec.getInputBuffer(index)!!
                        check(buf.capacity() >= auSize) { "access unit of $auSize bytes exceeds input buffer" }
                        buf.clear()
                        if (buf.hasArray()) {
                            input.readFully(buf.array(), buf.arrayOffset(), auSize)
                        } else {
                            val tmp = ByteArray(auSize)
                            input.readFully(tmp)
                            buf.put(tmp)
                        }
                        received[frameId and 255] = System.nanoTime()
                        dec.queueInputBuffer(index, 0, auSize, (frameId.toLong() and 0xffffffffL) * FRAME_US, 0)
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
        } catch (e: IllegalStateException) {
            // Codec failures (CodecException is one) surface here, on the next call into the dead codec.
            val d = decoder
            if (d != null && d.shown[0] == 0L) startFailure = size
            throw e
        } finally {
            this.out = null
            alive[0] = false
            sock.close()
            pinger.join(500)
            decoder?.release()
        }
    }

    /**
     * Publish the stream size and wait for Unity's surface for it. The current surface is kept if the size is
     * unchanged (e.g. after a reconnect); otherwise Unity rebuilds the panel and hands over a new one.
     */
    private fun awaitSurface(newSize: Long): Surface? = synchronized(surfaceLock) {
        if (newSize != size) {
            surface = null
            size = newSize
        }
        waiting = true
        while (surface == null && running) surfaceLock.wait()
        waiting = false
        surface
    }

    /** One MediaCodec session at one stream size, with its own output thread. */
    private inner class Decoder(target: Surface, w: Int, h: Int, out: OutputStream, received: LongArray, presented: LongArray) {
        val codec: MediaCodec = MediaCodec.createDecoderByType(MediaFormat.MIMETYPE_VIDEO_HEVC)
        /** Frames this decoder has put on the surface. */
        val shown = LongArray(1)
        private val pixels = w.toLong() * h
        private val alive = booleanArrayOf(true)
        private val drainer: Thread
        private var released = false

        init {
            val format = MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_HEVC, w, h)
            format.setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
            format.setInteger("vendor.qti-ext-dec-low-latency.enable", 1)
            format.setInteger(MediaFormat.KEY_PRIORITY, 0)
            codec.configure(format, target, null, 0)
            codec.start()
            logLoad(codec, w, h, active.incrementAndGet(), activePixels.addAndGet(pixels))
            drainer = thread(name = "zr-decode-out") { drain(codec, out, received, presented, alive, shown) }
        }

        /** Returns once the codec no longer touches its surface. */
        fun release() {
            alive[0] = false
            drainer.join(500)
            try {
                codec.stop()
            } catch (_: Exception) {
            }
            codec.release()
            if (!released) {
                released = true
                active.decrementAndGet()
                activePixels.addAndGet(-pixels)
            }
        }
    }

    /** Render each decoded frame immediately and report its timings to the host. */
    private fun drain(dec: MediaCodec, out: OutputStream, received: LongArray, presented: LongArray, alive: BooleanArray, shown: LongArray) {
        val info = MediaCodec.BufferInfo()
        try {
            while (alive[0]) {
                val index = dec.dequeueOutputBuffer(info, 10_000)
                if (index == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) publishCrop(dec.outputFormat)
                if (index < 0) continue
                dec.releaseOutputBuffer(index, true)
                shown[0]++
                val decoded = System.nanoTime()
                framesDecoded++
                val frameId = (info.presentationTimeUs / FRAME_US).toInt()
                shownFrame = frameId.toLong() and 0xffffffffL
                waits.decoded(decoded)
                val offset = clock.offset ?: continue
                send(out, REPORT, 20) {
                    it.putInt(frameId)
                    it.putLong(received[frameId and 255] + offset)
                    it.putLong(decoded + offset)
                }
                Link.frame(decoded + offset - presented[frameId and 255])
            }
        } catch (e: Exception) {
            if (alive[0]) Log.w(TAG, "decoder output: $e")
        }
    }

    private fun publishCrop(f: MediaFormat) {
        val bufW = f.getInteger(MediaFormat.KEY_WIDTH)
        val bufH = f.getInteger(MediaFormat.KEY_HEIGHT)
        var picW = if (f.containsKey("crop-right")) f.getInteger("crop-right") - f.getInteger("crop-left") + 1 else bufW
        var picH = if (f.containsKey("crop-bottom")) f.getInteger("crop-bottom") - f.getInteger("crop-top") + 1 else bufH
        // Without the host's padding (MIN_CODED): the stream's own size.
        val s = size
        picW = minOf(picW, ((s shr 48) and 0xffff).toInt())
        picH = minOf(picH, ((s shr 32) and 0xffff).toInt())
        Log.i(TAG, "decoder output: buffer ${bufW}x$bufH, picture ${picW}x$picH ($f)")
        crop = (bufW.toLong() shl 48) or (bufH.toLong() shl 32) or (picW.toLong() shl 16) or picH.toLong()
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

/** Decoders running across all panels, and their pixels per frame: the hardware decoder's capacity is shared. */
private val active = java.util.concurrent.atomic.AtomicInteger()
private val activePixels = java.util.concurrent.atomic.AtomicLong()
@Volatile private var capabilitiesLogged = false

/**
 * What the decoder claims it can do, once, and the load each new decoder starts into, so limits come from numbers:
 * a decoder that dies at start with others running is the hardware out of capacity.
 */
private fun logLoad(codec: MediaCodec, w: Int, h: Int, decoders: Int, pixels: Long) {
    try {
        val caps = codec.codecInfo.getCapabilitiesForType(MediaFormat.MIMETYPE_VIDEO_HEVC)
        val video = caps.videoCapabilities
        if (!capabilitiesLogged) {
            capabilitiesLogged = true
            val points = if (Build.VERSION.SDK_INT >= 29) video.supportedPerformancePoints?.joinToString() else null
            Log.i(TAG, "decoder ${codec.name}: max instances ${caps.maxSupportedInstances}, " +
                "sizes ${video.supportedWidths} x ${video.supportedHeights}, performance points ${points ?: "none"}")
        }
        Log.i(TAG, "decoder ${w}x$h started: $decoders running, ${pixels / 1000} kpx per frame in all, " +
            "${w}x$h at 60 fps supported: ${video.areSizeAndRateSupported(w, h, 60.0)}")
    } catch (e: Exception) {
        Log.w(TAG, "decoder capabilities: $e")
    }
}

/**
 * Display refresh times, for how long a decoded frame waits to be shown (P5 frame pacing). Choreographer follows the
 * headset's display; its callbacks run on a thread of their own so Unity's frames never delay them.
 */
private object FrameTiming {
    private val handler: Handler = HandlerThread("zr-frame-timing").apply { start() }.let { Handler(it.looper) }
    private val vsyncs = LongArray(1024) // the last ~11 s at 90 Hz
    private var count = 0L

    init {
        handler.post {
            val choreographer = Choreographer.getInstance()
            choreographer.postFrameCallback(object : Choreographer.FrameCallback {
                override fun doFrame(frameTimeNanos: Long) {
                    synchronized(vsyncs) { vsyncs[(count++ % vsyncs.size).toInt()] = frameTimeNanos }
                    choreographer.postFrameCallback(this)
                }
            })
        }
    }

    /** The first refresh at or after [t], and the refresh period around it; null if not seen (yet, or any more). */
    fun nextVsync(t: Long): Pair<Long, Long>? = synchronized(vsyncs) {
        val n = minOf(count, vsyncs.size.toLong()).toInt()
        val sorted = (0 until n).map { vsyncs[it] }.sorted()
        val i = sorted.indexOfFirst { it >= t }
        if (i <= 0) null else sorted[i] to sorted[i] - sorted[i - 1]
    }
}

/**
 * Per window, every 5 s: decoded → next display refresh. A frame that waits most of a refresh is what pacing frames
 * to the headset could win. The codec's own rendered report (`setOnFrameRenderedListener`) is no help here: it came
 * ~15 ms after decode whatever the refresh phase, about when the next frame arrived, so it isn't the compositor's
 * latch (2026-10-28, `logs/p5-deadline/`).
 */
private class Waits(private val window: Int) {
    private val decodedTimes = ArrayList<Long>()
    private var since = System.nanoTime()

    @Synchronized fun decoded(t: Long) {
        decodedTimes.add(t)
        val now = System.nanoTime()
        if (now - since < 5_000_000_000L) return
        since = now
        // Frames decoded in the last 100 ms may have no refresh after them in the record yet.
        val ready = decodedTimes.filter { it < now - 100_000_000L }
        decodedTimes.removeAll(ready.toSet())
        val toVsync = ArrayList<Long>()
        var period = 0L
        for (d in ready) FrameTiming.nextVsync(d)?.let { (v, p) -> toVsync.add(v - d); period = p }
        Log.i(TAG, "window $window waits: decoded -> next refresh ${stats(toVsync)}; refresh period ${"%.2f".format(period / 1e6)} ms")
    }

    private fun stats(v: List<Long>): String {
        if (v.isEmpty()) return "n=0"
        val s = v.sorted()
        fun ms(q: Double) = "%.2f".format(s[((s.size - 1) * q).toInt()] / 1e6)
        return "p50 ${ms(0.5)} p95 ${ms(0.95)} max ${ms(1.0)} ms (n=${s.size})"
    }
}

/**
 * The link's last few seconds for the VR link monitor (P7): every window's ping round trips and frame latencies
 * (presented on the host → decoded here), and this headset's Wi-Fi. Polled by Unity through [Windows.link].
 */
object Link {
    private const val WINDOW_NS = 3_000_000_000L
    private val rtts = ArrayDeque<LongArray>()
    private val frames = ArrayDeque<LongArray>()
    @Volatile var wifi: WifiManager? = null

    @Synchronized fun rtt(ns: Long) = add(rtts, ns)

    @Synchronized fun frame(ns: Long) = add(frames, ns)

    private fun add(q: ArrayDeque<LongArray>, v: Long) {
        val now = System.nanoTime()
        q.addLast(longArrayOf(now, v))
        prune(q, now)
    }

    private fun prune(q: ArrayDeque<LongArray>, now: Long) {
        while (q.isNotEmpty() && now - q.first()[0] > WINDOW_NS) q.removeFirst()
    }

    private fun percentiles(q: ArrayDeque<LongArray>): String {
        if (q.isEmpty()) return "\t\t0"
        val v = q.map { it[1] }.sorted()
        fun ms(p: Double) = "%.1f".format(java.util.Locale.ROOT, v[((v.size - 1) * p).toInt()] / 1e6)
        return "${ms(0.5)}\t${ms(0.95)}\t${v.size}"
    }

    /**
     * `usb|wifi \t MHz \t dBm \t Mb/s \t ping p50 \t p95 \t n \t frames p50 \t p95 \t n`, ms over the last 3 s; empty
     * fields when unknown (USB has no radio numbers).
     */
    @Synchronized fun summary(usb: Boolean): String {
        val now = System.nanoTime()
        prune(rtts, now)
        prune(frames, now)
        var radio = "\t\t"
        if (!usb) {
            try {
                @Suppress("DEPRECATION")
                val info = wifi?.connectionInfo
                // networkId reads -1 to apps on recent Android even when joined; a frequency means joined.
                if (info != null && info.frequency > 0) radio = "${info.frequency}\t${info.rssi}\t${info.linkSpeed}"
            } catch (_: Exception) {}
        }
        return "${if (usb) "usb" else "wifi"}\t$radio\t${percentiles(rtts)}\t${percentiles(frames)}"
    }
}

/** Host clock offset from PING/PONG round trips; the lowest-rtt recent sample is the least skewed. */
private class Clock {
    private val samples = ArrayDeque<Pair<Long, Long>>() // (rtt, offset)
    @Volatile var offset: Long? = null
        private set

    @Synchronized fun update(t0: Long, t1: Long, t2: Long, t3: Long) {
        val rtt = (t3 - t0) - (t2 - t1)
        Link.rtt(rtt)
        samples.addLast(rtt to ((t1 - t0) + (t2 - t3)) / 2)
        if (samples.size > 16) samples.removeFirst()
        offset = samples.minBy { it.first }.second
    }
}

/**
 * The host's window list (LIST / WINDOW / PLACE in proto/wire.md), queued for Unity to [poll] once a frame. Events
 * are tab-separated strings, simple to pass through JNI: `reset` when a new list starts (after a reconnect window
 * ids may have been reused), `open\t<id>\t<ai>\t<app_id>\t<title>` for a new or changed window shown on a panel,
 * `list\t<id>\t<ai>\t<app_id>\t<title>` for one only listed (no panel, nothing streamed), where `<ai>` is 1 while
 * the user lets AI see the window, `close\t<id>`, and
 * `place\t<id>\t<px>\t<py>\t<pz>\t<qx>\t<qy>\t<qz>\t<qw>` for where a new window's panel was left last time,
 * for the launcher `apps` (a new app list starts) followed by `app\t<id>\t<name>` per app,
 * `status\t<module>\t<state>` for a status module (the state keeps its own tabs and newlines), and
 * `companion\t<json>` for the pet: its saved state, and the desktop events it reacts to.
 */
class Windows(private val host: String, private val port: Int, private val key: String) {
    private val events = java.util.concurrent.ConcurrentLinkedQueue<String>()
    /** iris's voice as it comes (VOICE's payload: id, step, last, PCM), for ZrAvatarVoice to play. */
    private val voices = java.util.concurrent.ConcurrentLinkedQueue<ByteArray>()
    @Volatile private var running = true
    @Volatile private var socket: Socket? = null
    @Volatile private var out: OutputStream? = null
    // Host time for the pet's reactions to desktop events (N3), from PINGs on this connection: no window need stream.
    private val clock = Clock()

    // Each send says whether it went out: false while there's no connection (the host is down or restarting) or
    // when the write failed, so Unity can tell the user an action was lost instead of dropping it silently.

    /** The user finished moving or resizing a panel: its pose in tracking space, for the host to keep. */
    fun placed(window: Int, px: Float, py: Float, pz: Float, qx: Float, qy: Float, qz: Float, qw: Float): Boolean {
        val o = out ?: return false
        val b = ByteBuffer.allocate(5 + 32).order(ByteOrder.LITTLE_ENDIAN)
        b.putInt(1 + 32).put(PLACED.toByte()).putInt(window)
        for (v in floatArrayOf(px, py, pz, qx, qy, qz, qw)) b.putFloat(v)
        return try {
            synchronized(o) { o.write(b.array()) }
            true
        } catch (_: Exception) {
            false
        }
    }

    /** The user picked a window in the switcher: show it on a panel, or take it off its panel. */
    fun show(window: Int, shown: Boolean): Boolean {
        val o = out ?: return false
        val b = ByteBuffer.allocate(5 + 5).order(ByteOrder.LITTLE_ENDIAN)
        b.putInt(1 + 5).put(SHOW.toByte()).putInt(window).put((if (shown) 1 else 0).toByte())
        return try {
            synchronized(o) { o.write(b.array()) }
            true
        } catch (_: Exception) {
            false
        }
    }

    /** The user let AI see a window, or stopped it; the host confirms with the window's WINDOW. */
    fun ai(window: Int, visible: Boolean): Boolean {
        val o = out ?: return false
        val b = ByteBuffer.allocate(5 + 5).order(ByteOrder.LITTLE_ENDIAN)
        b.putInt(1 + 5).put(AI.toByte()).putInt(window).put((if (visible) 1 else 0).toByte())
        return try {
            synchronized(o) { o.write(b.array()) }
            true
        } catch (_: Exception) {
            false
        }
    }

    /**
     * Where the user's head and the panels are now, in tracking space (proto/wire.md, VIEW): `head` is position then
     * rotation (7 floats); per panel, `ids[i]` and 9 floats in `panels` (position, rotation, width and height in m).
     */
    fun view(head: FloatArray, ids: IntArray, panels: FloatArray): Boolean {
        val o = out ?: return false
        val len = 1 + 28 + 2 + ids.size * 40
        val b = ByteBuffer.allocate(4 + len).order(ByteOrder.LITTLE_ENDIAN)
        b.putInt(len).put(VIEW.toByte())
        for (v in head) b.putFloat(v)
        b.putShort(ids.size.toShort())
        for (i in ids.indices) {
            b.putInt(ids[i])
            for (k in 0 until 9) b.putFloat(panels[i * 9 + k])
        }
        return try {
            synchronized(o) { o.write(b.array()) }
            true
        } catch (_: Exception) {
            false
        }
    }

    /** The user picked an app in the launcher: the host starts it, and its window opens on a panel. */
    fun launch(app: String): Boolean {
        val o = out ?: return false
        val id = app.toByteArray(Charsets.UTF_8)
        val b = ByteBuffer.allocate(5 + 2 + id.size).order(ByteOrder.LITTLE_ENDIAN)
        b.putInt(1 + 2 + id.size).put(LAUNCH.toByte()).putShort(id.size.toShort()).put(id)
        return try {
            synchronized(o) { o.write(b.array()) }
            true
        } catch (_: Exception) {
            false
        }
    }

    /** A piece of what the user says to iris (proto/wire.md, HEAR): s16le PCM at 16 kHz; `last` ends the utterance. */
    fun hear(utterance: Int, last: Boolean, pcm: ByteArray): Boolean {
        val o = out ?: return false
        val b = ByteBuffer.allocate(5 + 5 + pcm.size).order(ByteOrder.LITTLE_ENDIAN)
        b.putInt(1 + 5 + pcm.size).put(HEAR.toByte()).putInt(utterance).put(if (last) 1 else 0).put(pcm)
        return try {
            synchronized(o) { o.write(b.array()) }
            true
        } catch (_: Exception) {
            false
        }
    }

    /** The pet's state, a behaviour change or something it perceived, as JSON (proto/wire.md, COMPANION_EVENT). */
    fun companion(json: String): Boolean {
        val o = out ?: return false
        val text = json.toByteArray(Charsets.UTF_8)
        val b = ByteBuffer.allocate(5 + 2 + text.size).order(ByteOrder.LITTLE_ENDIAN)
        b.putInt(1 + 2 + text.size).put(COMPANION_EVENT.toByte()).putShort(text.size.toShort()).put(text)
        return try {
            synchronized(o) { o.write(b.array()) }
            true
        } catch (_: Exception) {
            false
        }
    }

    /** Whether the window-list connection to the host is up (iris goes back into the core without it). */
    fun connected(): Boolean = out != null

    /** Now in host time (Clock sync), or 0 before the clock is synced. */
    fun hostNow(): Long = clock.offset?.let { System.nanoTime() + it } ?: 0L

    /** The user acted on a status module: a toggle, the volume, a media key (proto/wire.md, ACTION). */
    fun action(module: String, action: String, arg: String): Boolean {
        val o = out ?: return false
        val fields = listOf(module, action, arg).map { it.toByteArray(Charsets.UTF_8) }
        val len = 1 + fields.sumOf { 2 + it.size }
        val b = ByteBuffer.allocate(4 + len).order(ByteOrder.LITTLE_ENDIAN)
        b.putInt(len).put(ACTION.toByte())
        for (f in fields) b.putShort(f.size.toShort()).put(f)
        return try {
            synchronized(o) { o.write(b.array()) }
            true
        } catch (_: Exception) {
            false
        }
    }

    // Without a lock the Quest's Wi-Fi stays in power save: the access point holds each packet for it until its
    // radio wakes, and what the headset sends waits for the radio too. Measured 2026-11-05 (P7): typing → response
    // p95 70 ms over Wi-Fi against 23 ms over USB, pings to the Quest up to 328 ms. Low latency (Android 10+) is
    // kept only while the app is in front with the screen on, which a VR app always is while used.
    private var wifiLock: WifiManager.WifiLock? = null

    private fun holdWifi() {
        try {
            val activity = Class.forName("com.unity3d.player.UnityPlayer").getField("currentActivity").get(null) as Context
            // `files/wifilock` saying "off" (`./dev.sh wifilock off`): for measuring with and without it.
            val choice = java.io.File(activity.getExternalFilesDir(null), "wifilock")
            Link.wifi = activity.applicationContext.getSystemService(Context.WIFI_SERVICE) as WifiManager
            if (choice.exists() && choice.readText().trim() == "off") {
                Log.i(TAG, "wifi lock off (files/wifilock)")
                return
            }
            val wifi = Link.wifi!!
            @Suppress("DEPRECATION")
            val mode = if (Build.VERSION.SDK_INT >= 29) WifiManager.WIFI_MODE_FULL_LOW_LATENCY else WifiManager.WIFI_MODE_FULL_HIGH_PERF
            wifiLock = wifi.createWifiLock(mode, "zr stream").apply {
                setReferenceCounted(false)
                acquire()
            }
            Log.i(TAG, "wifi lock held (${if (mode == WifiManager.WIFI_MODE_FULL_HIGH_PERF) "high perf" else "low latency"})")
        } catch (e: Exception) {
            Log.w(TAG, "no wifi lock: $e")
        }
    }

    fun start() {
        holdWifi()
        thread(name = "zr-windows") {
            while (running) {
                try {
                    session()
                } catch (e: Exception) {
                    if (running) Log.w(TAG, "window list ended: $e")
                }
                if (running) Thread.sleep(1000)
            }
        }
    }

    fun poll(): String? = events.poll()

    fun voice(): ByteArray? = voices.poll()

    /** The link monitor's numbers ([Link.summary]); over USB the host is reached through adb reverse. */
    fun link(): String = Link.summary(host == "127.0.0.1" || host == "localhost")

    fun stop() {
        running = false
        socket?.close()
        try { wifiLock?.release() } catch (_: Exception) {}
        wifiLock = null
    }

    private fun session() {
        Socket().use { sock ->
            socket = sock
            sock.tcpNoDelay = true
            sock.connect(InetSocketAddress(host, port), 2000)
            val secure = Secure.connect(sock, key)
            val input = DataInputStream(BufferedInputStream(secure.input))
            val hello = ByteBuffer.allocate(7).order(ByteOrder.LITTLE_ENDIAN)
            hello.putInt(3).put(LIST.toByte()).putShort(VERSION.toShort())
            val o = secure.output
            synchronized(o) { o.write(hello.array()) }
            out = o
            events.add("reset")
            val alive = booleanArrayOf(true)
            thread(name = "zr-windows-ping") { ping(o, alive) }
            try {
                while (running) {
                    val len = Integer.reverseBytes(input.readInt())
                    val payload = ByteArray(len)
                    input.readFully(payload)
                    val b = ByteBuffer.wrap(payload, 1, len - 1).order(ByteOrder.LITTLE_ENDIAN)
                    when (payload[0].toInt()) {
                        WINDOW -> {
                            val id = b.int
                            val state = b.get().toInt()
                            val ai = b.get().toInt()
                            val appId = string(b)
                            val title = string(b)
                            events.add(
                                when (state) {
                                    0 -> "close\t$id"
                                    1 -> "list\t$id\t$ai\t$appId\t$title"
                                    else -> "open\t$id\t$ai\t$appId\t$title"
                                }
                            )
                        }
                        APPS -> {
                            val n = b.short.toInt() and 0xffff
                            events.add("apps")
                            repeat(n) {
                                val id = string(b)
                                events.add("app\t$id\t${string(b)}")
                            }
                        }
                        STATUS -> {
                            val module = string(b)
                            events.add("status\t$module\t${string(b)}")
                        }
                        PLACE -> {
                            val id = b.int
                            val pose = (0 until 7).joinToString("\t") { b.float.toString() }
                            events.add("place\t$id\t$pose")
                        }
                        COMPANION -> events.add("companion\t${string(b)}")
                        VOICE -> voices.add(payload.copyOfRange(1, len))
                        PONG -> clock.update(b.long, b.long, b.long, System.nanoTime())
                    }
                }
            } finally {
                alive[0] = false
                out = null
            }
        }
    }

    private fun ping(o: OutputStream, alive: BooleanArray) {
        try {
            var sent = 0
            while (alive[0] && running) {
                val b = ByteBuffer.allocate(5 + 8).order(ByteOrder.LITTLE_ENDIAN)
                b.putInt(1 + 8).put(PING.toByte()).putLong(System.nanoTime())
                synchronized(o) { o.write(b.array()) }
                // A quick burst gets a good offset before the first reactions.
                Thread.sleep(if (++sent < 8) 50 else 1000)
            }
        } catch (_: Exception) {
        }
    }

    private fun string(b: ByteBuffer): String {
        val n = b.short.toInt() and 0xffff
        val s = String(b.array(), b.position(), n, Charsets.UTF_8)
        b.position(b.position() + n)
        return s
    }
}
