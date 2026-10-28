#include <hyprland/src/plugins/PluginAPI.hpp>
#include <hyprland/src/desktop/state/FocusState.hpp>
#include <hyprland/src/desktop/state/LayerState.hpp>
#include <hyprland/src/desktop/state/ViewHitTester.hpp>
#include <hyprland/src/desktop/state/ViewState.hpp>
#include <hyprland/src/desktop/state/WindowState.hpp>
#include <hyprland/src/desktop/view/LayerSurface.hpp>
#include <hyprland/src/desktop/view/Popup.hpp>
#include <hyprland/src/output/Monitor.hpp>
#include <hyprland/src/desktop/view/Window.hpp>
#include <hyprland/src/helpers/time/Time.hpp>
#include <hyprland/src/managers/SeatManager.hpp>
#include <hyprland/src/managers/screenshare/ScreenshareManager.hpp>
#include <hyprland/src/render/OpenGL.hpp>
#include <hyprland/src/protocols/core/Compositor.hpp>

#include <chrono>
#include <deque>
#include <unordered_map>
#include <linux/input-event-codes.h>
#include <sstream>
#include <stdexcept>

inline HANDLE PHANDLE = nullptr;

// What zr-host and the plugin speak to each other. zr-host uses the plugin only if this matches its own, so a
// stale plugin left loaded after an update falls back to the capture/uinput paths instead of misbehaving.
constexpr int PROTOCOL = 2;

// Button bits as zr-host sends them (the headset's: 1 left, 2 right, 4 middle).
constexpr std::pair<uint8_t, uint32_t> BUTTONS[] = {{1, BTN_LEFT}, {2, BTN_RIGHT}, {4, BTN_MIDDLE}};

// The headset's one pointer. While a button is held, events keep going to the surface the press landed on, as a
// real pointer's implicit grab does, so a drag can leave the window or cross a popup without being cut off.
struct {
    WP<CWLSurfaceResource> surface;
    Vector2D               origin; // the surface's top-left in layout coordinates
    Vector2D               local;  // where it last pointed, surface-local
    uint8_t                buttons = 0;
} vr;

static PHLWINDOW windowByStableID(uint64_t id) {
    for (const auto& w : Desktop::windowState()->windows()) {
        if (w->m_stableID == id && w->m_isMapped)
            return w;
    }
    return nullptr;
}

// Pointer focus goes to the surface directly, never through the cursor: the user's own cursor stays where it is,
// and the window gets the events wherever it sits on the desktop, covered or not.
static void focusPointer(SP<CWLSurfaceResource> surface, const Vector2D& local) {
    if (g_pSeatManager->m_state.pointerFocus != surface)
        g_pSeatManager->setPointerFocus(surface, local);
}

static void send(SP<CWLSurfaceResource> surface, const Vector2D& local, uint8_t buttons);

// `zr pointer <stableid hex> <x> <y> <buttons>`: x and y in the window's logical px from its top-left.
static std::string pointer(std::istringstream& args) {
    uint64_t id = 0;
    double   x = 0, y = 0;
    int      buttons = 0;
    if (!(args >> std::hex >> id >> std::dec >> x >> y >> buttons))
        return "zr: usage: zr pointer <stableid hex> <x> <y> <buttons>";
    const auto w = windowByStableID(id);
    if (!w)
        return std::format("zr: no mapped window {:x}", id);

    const Vector2D at = w->getWindowMainSurfaceBox().pos() + Vector2D{x, y};
    SP<CWLSurfaceResource> surface;
    Vector2D               local;
    if (vr.buttons != 0 && (surface = vr.surface.lock())) {
        local = at - vr.origin;
    } else {
        surface = Desktop::viewState()->hitTest().windowSurfaceAt(at, w, local);
        if (!surface) {
            // The ray left the window (the headset sends the panel's plane, not only the panel): hover ends there.
            if (const auto last = vr.surface.lock(); last && g_pSeatManager->m_state.pointerFocus == last)
                g_pSeatManager->setPointerFocus(nullptr, {});
            vr.surface.reset();
            return "ok";
        }
        vr.surface = surface;
        vr.origin  = at - local;
    }

    // A click also gives the window keyboard focus, so typing goes where the user clicked. Before the pointer
    // events: focusing can move pointer focus back to whatever is under the real cursor.
    if (vr.buttons == 0 && buttons != 0)
        Desktop::focusState()->fullWindowFocus(w, Desktop::FOCUS_REASON_CLICK, surface);
    send(surface, local, buttons);
    return "ok";
}

// The headset's pointer events to a surface: motion, then whichever buttons changed.
static void send(SP<CWLSurfaceResource> surface, const Vector2D& local, uint8_t buttons) {
    const auto now = Time::millis(Time::steadyNow());
    focusPointer(surface, local);
    g_pSeatManager->sendPointerMotion(now, local);
    for (const auto& [bit, code] : BUTTONS) {
        if ((buttons & bit) != (vr.buttons & bit))
            g_pSeatManager->sendPointerButton(now, code, (buttons & bit) ? WL_POINTER_BUTTON_STATE_PRESSED : WL_POINTER_BUTTON_STATE_RELEASED);
    }
    g_pSeatManager->sendPointerFrame();
    vr.buttons = buttons;
    vr.local   = local;
}

// `zr pointer-at <monitor> <x> <y> <buttons>`: x and y in the monitor's logical px from its top-left. For the
// desktop shell on zr-0 (bar, panels): goes to the overlay or top layer surface there that takes input, without the
// cursor, as `zr pointer` does for windows.
static std::string pointerAt(std::istringstream& args) {
    std::string name;
    double      x = 0, y = 0;
    int         buttons = 0;
    if (!(args >> name >> x >> y >> buttons))
        return "zr: usage: zr pointer-at <monitor> <x> <y> <buttons>";
    PHLMONITOR monitor;
    for (const auto& ls : Desktop::layerState()->layers()) {
        if (const auto m = ls->m_monitor.lock(); m && m->m_name == name) {
            monitor = m;
            break;
        }
    }
    if (!monitor)
        return std::format("zr: no layer surfaces on {}", name);

    const Vector2D         at = monitor->m_position + Vector2D{x, y};
    SP<CWLSurfaceResource> surface;
    Vector2D               local;
    if (vr.buttons != 0 && (surface = vr.surface.lock())) {
        local = at - vr.origin;
    } else {
        for (const int level : {3, 2}) {
            PHLLS found;
            surface = Desktop::viewState()->hitTest().layerSurfaceAt(at, &monitor->m_layerSurfaceLayers[level], &local, &found);
            if (surface)
                break;
        }
        if (!surface) {
            if (const auto last = vr.surface.lock(); last && g_pSeatManager->m_state.pointerFocus == last)
                g_pSeatManager->setPointerFocus(nullptr, {});
            vr.surface.reset();
            return "ok: nothing there";
        }
        vr.surface = surface;
        vr.origin  = at - local;
    }
    send(surface, local, buttons);
    return std::format("ok: surface-local {:.0f},{:.0f}", local.x, local.y);
}

// The box of a texture's pixels that aren't fully transparent, in buffer px from its top-left, or nothing if all are.
// A whole read-back: a few ms at 4K, fine for a query, too slow per frame.
static std::optional<CBox> alphaBox(const SP<Render::ITexture>& tex) {
    if (!tex || tex->m_type != Render::TEXTURE_RGBA || !tex->m_texID)
        return std::nullopt;
    const int w = tex->m_size.x, h = tex->m_size.y;
    Render::GL::g_pHyprOpenGL->makeEGLCurrent();
    GLint previous = 0;
    glGetIntegerv(GL_FRAMEBUFFER_BINDING, &previous);
    GLuint fbo = 0;
    glGenFramebuffers(1, &fbo);
    glBindFramebuffer(GL_FRAMEBUFFER, fbo);
    glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, tex->m_texID, 0);
    std::vector<uint8_t> px;
    if (glCheckFramebufferStatus(GL_FRAMEBUFFER) == GL_FRAMEBUFFER_COMPLETE) {
        px.resize((size_t)w * h * 4);
        glReadPixels(0, 0, w, h, GL_RGBA, GL_UNSIGNED_BYTE, px.data());
    }
    glBindFramebuffer(GL_FRAMEBUFFER, previous);
    glDeleteFramebuffers(1, &fbo);
    if (px.empty())
        return std::nullopt;
    int x0 = w, y0 = h, x1 = -1, y1 = -1;
    for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            if (px[((size_t)y * w + x) * 4 + 3]) {
                x0 = std::min(x0, x);
                x1 = std::max(x1, x);
                y0 = std::min(y0, y);
                y1 = std::max(y1, y);
            }
    if (x1 < 0)
        return std::nullopt;
    return CBox{(double)x0, (double)y0, (double)(x1 - x0 + 1), (double)(y1 - y0 + 1)};
}

// `zr layers <monitor>`: the layer surfaces on a monitor, one per line: namespace, layer (0 background .. 3 overlay),
// mapped, geometry in layout px, the input and opaque regions' boxes (surface-local), and the texture's size and the
// box of its visible pixels (buffer px). A shell drawing its panels inside one full-monitor layer (Quickshell) leaves
// the rest transparent, so the visible box says where the panel is.
static std::string layers(std::istringstream& args) {
    std::string monitor;
    if (!(args >> monitor))
        return "zr: usage: zr layers <monitor>";
    std::string out;
    for (const auto& ls : Desktop::layerState()->layers()) {
        const auto m = ls->m_monitor.lock();
        if (!m || m->m_name != monitor)
            continue;
        const auto& g = ls->m_geometry;
        out += std::format("{} {} {} {:.0f},{:.0f} {:.0f}x{:.0f} input", ls->m_namespace, ls->m_layer, ls->m_mapped ? "mapped" : "unmapped", g.x, g.y, g.w, g.h);
        const auto surface = ls->resource();
        if (!surface)
            out += " (no surface)";
        else {
            for (const auto& r : surface->m_current.input.getRects())
                out += std::format(" {},{} {}x{}", r.x1, r.y1, r.x2 - r.x1, r.y2 - r.y1);
            out += " opaque";
            for (const auto& r : surface->m_current.opaque.getRects())
                out += std::format(" {},{} {}x{}", r.x1, r.y1, r.x2 - r.x1, r.y2 - r.y1);
            const auto& tex = surface->m_current.texture;
            if (!tex)
                out += " texture none";
            else {
                out += std::format(" texture {:.0f}x{:.0f} type {}{}", tex->m_size.x, tex->m_size.y, (int)tex->m_type, tex->isDMA() ? " dma" : "");
                if (ls->m_layer >= 2) // the background is opaque everywhere; reading it back would only cost time
                    if (const auto b = alphaBox(tex))
                        out += std::format(" visible {:.0f},{:.0f} {:.0f}x{:.0f}", b->x, b->y, b->w, b->h);
            }
        }
        out += "\n";
    }
    return out.empty() ? std::format("zr: no layer surfaces on {}", monitor) : out;
}

// `zr scroll <stableid hex> <vertical> <horizontal>`: wheel units of 1/120 notch, positive up / right (as uinput).
// Goes where the last `zr pointer` for that window pointed.
static std::string scroll(std::istringstream& args) {
    uint64_t id       = 0;
    int      vertical = 0, horizontal = 0;
    if (!(args >> std::hex >> id >> std::dec >> vertical >> horizontal))
        return "zr: usage: zr scroll <stableid hex> <vertical> <horizontal>";
    const auto surface = vr.surface.lock();
    if (!surface || !windowByStableID(id))
        return std::format("zr: nothing pointed at in window {:x} to scroll", id);
    const auto now = Time::millis(Time::steadyNow());
    // The surface keeps pointer focus only until the real mouse moves; scrolling must still reach it.
    focusPointer(surface, vr.local);
    // Wayland's axis is positive down / right, in px: 15 per notch, as libinput reports a wheel.
    for (const auto& [value, axis] : {std::pair{-vertical, WL_POINTER_AXIS_VERTICAL_SCROLL}, std::pair{horizontal, WL_POINTER_AXIS_HORIZONTAL_SCROLL}}) {
        if (value != 0)
            g_pSeatManager->sendPointerAxis(now, axis, value * 15.0 / 120, 0, value, WL_POINTER_AXIS_SOURCE_WHEEL, WL_POINTER_AXIS_RELATIVE_DIRECTION_IDENTICAL);
    }
    g_pSeatManager->sendPointerFrame();
    return "ok";
}

// Reading a private member through an explicit instantiation, which C++ exempts from access checks: Hyprland keeps
// which window a capture frame belongs to private, and the copy measurement needs it.
template <typename Tag, typename Tag::type M>
struct SPrivate {
    friend typename Tag::type get(Tag) {
        return M;
    }
};
struct SFrameSession {
    using type = WP<Screenshare::CScreenshareSession> Screenshare::CScreenshareFrame::*;
    friend type get(SFrameSession);
};
struct SSessionWindow {
    using type = PHLWINDOWREF Screenshare::CScreenshareSession::*;
    friend type get(SSessionWindow);
};
struct SPendingFrames {
    using type = std::vector<WP<Screenshare::CScreenshareFrame>> Screenshare::CScreenshareManager::*;
    friend type get(SPendingFrames);
};
struct SFrameShared {
    using type = bool Screenshare::CScreenshareFrame::*;
    friend type get(SFrameShared);
};
template struct SPrivate<SFrameSession, &Screenshare::CScreenshareFrame::m_session>;
template struct SPrivate<SSessionWindow, &Screenshare::CScreenshareSession::m_window>;
template struct SPrivate<SPendingFrames, &Screenshare::CScreenshareManager::m_pendingFrames>;
template struct SPrivate<SFrameShared, &Screenshare::CScreenshareFrame::m_shared>;

static PHLWINDOW windowOf(Screenshare::CScreenshareFrame* frame) {
    // The manager owns sessions through unique pointers, whose weak pointers can't be locked (Hyprland asserts).
    const auto& session = frame->*get(SFrameSession{});
    return session && !session.expired() ? (session.get()->*get(SSessionWindow{})).lock() : nullptr;
}

// GPU time of Hyprland's window copy, for the P5 exit criterion: how much direct buffer access could save. For a
// window, `CScreenshareFrame::copyDmabuf` re-renders the window into the capture buffer; GL timestamps before and
// after it bracket the GPU work it issues. Results are read once the GPU has them, never by waiting.
namespace copyTimes {
    struct SPending {
        GLuint   start = 0, end = 0;
        Vector2D size;
        uint64_t cpuNs = 0;
        uint64_t window = 0;
        int64_t  requestWaitNs = -1;
    };
    struct SSample {
        Vector2D size;
        uint64_t gpuNs = 0, cpuNs = 0;
        uint64_t window = 0;
        int64_t  requestWaitNs = -1;
    };
    // The latest commit request of each copied window's surface not yet followed by a copy: how long a frame the
    // app has sent waits in Hyprland before capture. `precommit` fires as the request arrives, before Hyprland
    // applies it (a FIFO barrier can hold that until the monitor's next refresh) and before any commit listener,
    // copy on commit's included, so it's the one point every path starts from.
    struct SCommits {
        CHyprSignalListener            listener;
        std::optional<Time::steady_tp> last;
    };
    std::unordered_map<uint64_t, SCommits> commits;

    CFunctionHook*       hook = nullptr;
    std::deque<SPending> pending;
    std::vector<SSample> samples;
    // Samples between two `zr copy-times` requests: a minute of four windows at 90 fps, then the oldest go.
    constexpr size_t MAX_SAMPLES = 4 * 90 * 60;
    bool             disjoint = false; // the GPU timer was disturbed (power state change): samples so far are suspect

    PFNGLGENQUERIESEXTPROC           genQueries;
    PFNGLDELETEQUERIESEXTPROC        deleteQueries;
    PFNGLQUERYCOUNTEREXTPROC         queryCounter;
    PFNGLGETQUERYOBJECTUIVEXTPROC    getQueryObjectuiv;
    PFNGLGETQUERYOBJECTUI64VEXTPROC  getQueryObjectui64v;

    bool loadGL() {
        genQueries          = (PFNGLGENQUERIESEXTPROC)eglGetProcAddress("glGenQueriesEXT");
        deleteQueries       = (PFNGLDELETEQUERIESEXTPROC)eglGetProcAddress("glDeleteQueriesEXT");
        queryCounter        = (PFNGLQUERYCOUNTEREXTPROC)eglGetProcAddress("glQueryCounterEXT");
        getQueryObjectuiv   = (PFNGLGETQUERYOBJECTUIVEXTPROC)eglGetProcAddress("glGetQueryObjectuivEXT");
        getQueryObjectui64v = (PFNGLGETQUERYOBJECTUI64VEXTPROC)eglGetProcAddress("glGetQueryObjectui64vEXT");
        return genQueries && deleteQueries && queryCounter && getQueryObjectuiv && getQueryObjectui64v;
    }

    // Moves finished pairs to `samples`, oldest first; a pair the GPU hasn't reached yet stops the scan.
    void collect() {
        GLint d = 0;
        glGetIntegerv(GL_GPU_DISJOINT_EXT, &d);
        disjoint = disjoint || d;
        while (!pending.empty()) {
            GLuint available = 0;
            getQueryObjectuiv(pending.front().end, GL_QUERY_RESULT_AVAILABLE_EXT, &available);
            if (!available)
                return;
            auto&    p = pending.front();
            uint64_t start = 0, end = 0;
            getQueryObjectui64v(p.start, GL_QUERY_RESULT_EXT, &start);
            getQueryObjectui64v(p.end, GL_QUERY_RESULT_EXT, &end);
            if (samples.size() == MAX_SAMPLES)
                samples.erase(samples.begin());
            samples.push_back({p.size, end - start, p.cpuNs, p.window, p.requestWaitNs});
            GLuint ids[] = {p.start, p.end};
            deleteQueries(2, ids);
            pending.pop_front();
        }
    }

    // `zr timeline <stableid>` starts a trace of that window's (pre)commits, its monitor's backend frame events and
    // commits, and copies; `zr timeline` returns it ("<event> <us since start>" per line) and stops.
    namespace trace {
        bool                             on = false;
        uint64_t                         window = 0;
        Time::steady_tp                  start;
        std::vector<std::string>         events;
        std::vector<CHyprSignalListener> listeners;
        void add(const char* what) {
            if (on && events.size() < 20000)
                events.push_back(std::format("{} {}", what, std::chrono::duration_cast<std::chrono::microseconds>(Time::steadyNow() - start).count()));
        }
    }

    bool onCopyDmabuf(Screenshare::CScreenshareFrame* frame) {
        if (const auto w = windowOf(frame); w && w->m_stableID == trace::window)
            trace::add("copy");
        const auto original = (bool (*)(Screenshare::CScreenshareFrame*))hook->m_original;
        Render::GL::g_pHyprOpenGL->makeEGLCurrent();
        collect();
        SPending p{.size = frame->bufferSize()};
        if (const auto w = windowOf(frame)) {
            p.window = w->m_stableID;
            auto& c  = commits[p.window];
            if (!c.listener && w->wlSurface() && w->wlSurface()->resource())
                c.listener = w->wlSurface()->resource()->m_events.precommit.listen([id = p.window] {
                    auto& last = commits[id].last;
                    if (!last) // the first request since the last copy: the one that has waited longest
                        last = Time::steadyNow();
                });
            if (c.last) {
                p.requestWaitNs = std::chrono::duration_cast<std::chrono::nanoseconds>(Time::steadyNow() - *c.last).count();
                c.last.reset();
            }
        }
        GLuint   ids[2];
        genQueries(2, ids);
        p.start = ids[0];
        p.end   = ids[1];
        queryCounter(p.start, GL_TIMESTAMP_EXT);
        const auto cpu = std::chrono::steady_clock::now();
        const bool ok  = original(frame);
        p.cpuNs        = std::chrono::duration_cast<std::chrono::nanoseconds>(std::chrono::steady_clock::now() - cpu).count();
        Render::GL::g_pHyprOpenGL->makeEGLCurrent();
        queryCounter(p.end, GL_TIMESTAMP_EXT);
        // Hyprland flushed before this; unflushed, the end stamp would wait for the next frame's flush.
        glFlush();
        pending.push_back(p);
        return ok;
    }

    // Hooks only when asked, so the plugin changes nothing about rendering until a measurement runs.
    std::string arm() {
        if (hook)
            return "";
        if (!loadGL())
            return "zr: no EXT_disjoint_timer_query in this GL";
        for (const auto& f : HyprlandAPI::findFunctionsByName(PHANDLE, "copyDmabuf")) {
            if (!f.demangled.contains("CScreenshareFrame::copyDmabuf"))
                continue;
            hook = HyprlandAPI::createFunctionHook(PHANDLE, f.address, (void*)&onCopyDmabuf);
            if (hook && hook->hook())
                return "";
            hook = nullptr;
            return "zr: hooking CScreenshareFrame::copyDmabuf failed";
        }
        return "zr: no CScreenshareFrame::copyDmabuf in this Hyprland";
    }

    std::string timeline(std::istringstream& args) {
        uint64_t id = 0;
        if (!(args >> std::hex >> id)) {
            trace::on = false;
            trace::listeners.clear();
            std::string out;
            for (const auto& e : trace::events)
                out += e + "\n";
            trace::events.clear();
            return out;
        }
        if (const auto e = arm(); !e.empty())
            return e;
        const auto w = windowByStableID(id);
        if (!w || !w->wlSurface() || !w->wlSurface()->resource() || !w->m_monitor.lock())
            return "zr: no such window on a monitor";
        const auto surface = w->wlSurface()->resource();
        const auto monitor = w->m_monitor.lock();
        trace::listeners   = {
            surface->m_events.precommit.listen([] { trace::add("precommit"); }),
            surface->m_events.commit.listen([] { trace::add("commit"); }),
            monitor->m_output->events.frame.listen([] { trace::add("frame"); }),
            monitor->m_events.commit.listen([] { trace::add("monitor-commit"); }),
        };
        trace::window = id;
        trace::start  = Time::steadyNow();
        trace::events.clear();
        trace::on = true;
        return std::format("tracing window {:x} on {}", id, monitor->m_name);
    }

    // `zr copy-times`: the copies since the last request, as
    // {"disjoint": bool, "pending": n, "copies": [[w, h, gpu_us, cpu_us, "stable id", request_wait_us], ...]},
    // where request_wait_us (commit request -> copy) is -1 for a copy with no request since the last; pending ones come with a later request.
    std::string request() {
        if (const auto e = arm(); !e.empty())
            return e;
        Render::GL::g_pHyprOpenGL->makeEGLCurrent();
        collect();
        std::string out = std::format(R"({{"disjoint": {}, "pending": {}, "copies": [)", disjoint, pending.size());
        for (size_t i = 0; i < samples.size(); i++) {
            const auto& s = samples[i];
            out += std::format("{}[{:.0f}, {:.0f}, {:.1f}, {:.1f}, \"{:x}\", {:.1f}]", i ? ", " : "", s.size.x, s.size.y, s.gpuNs / 1000.0, s.cpuNs / 1000.0, s.window,
                               s.requestWaitNs < 0 ? -1.0 : s.requestWaitNs / 1000.0);
        }
        samples.clear();
        disjoint = false;
        return out + "]}";
    }
}

// Copy on commit (P5 frame pacing, stage 1). Hyprland copies a window capture only when the window's monitor commits,
// and zr-0 renders at most once per refresh after damage: an app's frame waited p50 14.9 ms for it. For windows on
// zr-0 the plugin copies when the window commits instead, and holds back Hyprland's own copies of them unless
// something changed: those would hand zr-host a stale frame and leave the next commit without a frame to copy into.
namespace commitCopy {
#ifndef ZR_OUTPUT
#define ZR_OUTPUT "zr-0" // zr-host's headless output (host/src/zr0.rs); nested tests build with their monitor's name
#endif
    constexpr auto ZR0 = ZR_OUTPUT;
    // Hyprland's copy still goes ahead after this long without one of ours, so changes that come without a commit
    // (the window's border on a focus change) reach the headset.
    constexpr auto STALE_AFTER = std::chrono::milliseconds(100);

    struct SWindow {
        bool                                                    dirty = true; // a surface committed since the last copy
        Time::steady_tp                                         lastCopy;
        std::unordered_map<CWLSurfaceResource*, CHyprSignalListener> listeners;
    };

    CFunctionHook*                          copyHook  = nullptr;
    CFunctionHook*                          shareHook = nullptr;
    std::unordered_map<uint64_t, SWindow> windows;
    bool                                    ours = false; // the copy running is the plugin's, not Hyprland's
    // What the copies did since the last `zr commit-copy` request.
    struct {
        uint64_t commits = 0, copiedAtCommit = 0, shares = 0, copiedAtShare = 0, hyprlandCopies = 0, heldBack = 0;
    } counts;

    using FCopy = void (*)(Screenshare::CScreenshareFrame*);
    using FShare = Screenshare::eScreenshareError (*)(Screenshare::CScreenshareFrame*, SP<IHLBuffer>, const CRegion&, Screenshare::FScreenshareCallback);

    static bool onZr0(const PHLWINDOW& w) {
        const auto m = w->m_monitor.lock();
        return m && m->m_name == ZR0;
    }

    static void copyNow(Screenshare::CScreenshareFrame* frame, SWindow& state) {
        ours = true;
        ((FCopy)copyHook->m_original)(frame);
        ours = false;
        state.dirty    = false;
        state.lastCopy = Time::steadyNow();
    }

    static void onCommit(uint64_t id);

    // Every surface Hyprland draws into the window's capture: the window's own, its subsurfaces, and popups (menus)
    // with theirs. Any of them can commit alone, so each gets a listener; refreshed on each commit of the window.
    static void listen(const PHLWINDOW& w, SWindow& state) {
        std::unordered_map<CWLSurfaceResource*, CHyprSignalListener> next;
        const auto add = [&](SP<CWLSurfaceResource> s, const Vector2D&, void*) {
            const auto it = state.listeners.find(s.get());
            next[s.get()] = it != state.listeners.end() ? std::move(it->second) : s->m_events.commit.listen([id = w->m_stableID] { onCommit(id); });
        };
        if (w->wlSurface() && w->wlSurface()->resource())
            w->wlSurface()->resource()->breadthfirst(add, nullptr);
        if (w->m_popupHead)
            w->m_popupHead->breadthfirst(
                [&](SP<Desktop::View::CPopup> popup, void*) {
                    if (popup->wlSurface() && popup->wlSurface()->resource())
                        popup->wlSurface()->resource()->breadthfirst(add, nullptr);
                },
                nullptr);
        state.listeners = std::move(next);
    }

    // The window's frame zr-host has handed over and is waiting for, if any.
    static Screenshare::CScreenshareFrame* pendingFrame(uint64_t id) {
        for (const auto& weak : Screenshare::mgr().get()->*get(SPendingFrames{})) {
            if (!weak || weak.expired())
                continue;
            const auto frame = weak.get();
            if (frame->*get(SFrameShared{}) && !frame->done() && windowOf(frame) && windowOf(frame)->m_stableID == id)
                return frame;
        }
        return nullptr;
    }

    static void onCommit(uint64_t id) {
        const auto w  = windowByStableID(id);
        auto       it = windows.find(id);
        if (it == windows.end())
            return;
        if (!w || !onZr0(w)) {
            windows.erase(it); // Hyprland's own copies again, wherever the window went
            return;
        }
        auto& state = it->second;
        state.dirty = true;
        counts.commits++;
        listen(w, state);
        if (const auto frame = pendingFrame(id)) {
            counts.copiedAtCommit++;
            copyNow(frame, state);
        }
    }

    // Hyprland's copy, from its monitor commit (and the plugin's, through copyNow).
    static void onCopy(Screenshare::CScreenshareFrame* frame) {
        const auto original = (FCopy)copyHook->m_original;
        const auto w        = windowOf(frame);
        if (ours || !w)
            return original(frame);
        const auto it = windows.find(w->m_stableID);
        if (it == windows.end())
            return original(frame);
        auto& state = it->second;
        if (!state.dirty && Time::steadyNow() - state.lastCopy < STALE_AFTER) {
            counts.heldBack++;
            return; // nothing new: the frame stays pending for the window's next commit
        }
        counts.hyprlandCopies++;
        copyNow(frame, state);
    }

    // zr-host handing over a buffer for the window's next frame. A commit that came while it had none is copied now.
    static Screenshare::eScreenshareError onShare(Screenshare::CScreenshareFrame* frame, SP<IHLBuffer> buffer, const CRegion& damage, Screenshare::FScreenshareCallback callback) {
        const auto result = ((FShare)shareHook->m_original)(frame, buffer, damage, callback);
        const auto w      = windowOf(frame);
        if (result != Screenshare::ERROR_NONE || !w || !onZr0(w))
            return result;
        auto [it, added] = windows.try_emplace(w->m_stableID);
        if (added)
            listen(w, it->second);
        counts.shares++;
        if (it->second.dirty) {
            counts.copiedAtShare++;
            copyNow(frame, it->second);
        }
        return result;
    }

    static CFunctionHook* hook(const std::string& name, const std::string& demangled, void* to) {
        for (const auto& f : HyprlandAPI::findFunctionsByName(PHANDLE, name)) {
            if (!f.demangled.starts_with(demangled))
                continue;
            const auto h = HyprlandAPI::createFunctionHook(PHANDLE, f.address, to);
            return h && h->hook() ? h : nullptr;
        }
        return nullptr;
    }

    // `zr commit-copy`: the counts since the last request.
    std::string request() {
        const auto c = counts;
        counts       = {};
        return std::format(R"({{"hooked": {}, "windows": {}, "commits": {}, "copied_at_commit": {}, "shares": {}, "copied_at_share": {}, "hyprland_copies": {}, "held_back": {}}})",
                           shareHook != nullptr, windows.size(), c.commits, c.copiedAtCommit, c.shares, c.copiedAtShare, c.hyprlandCopies, c.heldBack);
    }

    // Fails soft: without both hooks Hyprland copies as before.
    bool init() {
        copyHook  = hook("copy", "Screenshare::CScreenshareFrame::copy()", (void*)&onCopy);
        shareHook = copyHook ? hook("share", "Screenshare::CScreenshareFrame::share(", (void*)&onShare) : nullptr;
        if (!shareHook && copyHook) {
            copyHook->unhook();
            copyHook = nullptr;
        }
        return shareHook;
    }
}

APICALL EXPORT std::string PLUGIN_API_VERSION() {
    return HYPRLAND_API_VERSION;
}

APICALL EXPORT PLUGIN_DESCRIPTION_INFO PLUGIN_INIT(HANDLE handle) {
    PHANDLE = handle;

    // Headers from a different Hyprland build mean struct layouts may differ; loading would corrupt the compositor.
    if (std::string{__hyprland_api_get_hash()} != __hyprland_api_get_client_hash()) {
        HyprlandAPI::addNotification(PHANDLE, "[zr] built against different Hyprland headers, refusing to load", CHyprColor{1.0, 0.2, 0.2, 1.0}, 5000);
        throw std::runtime_error("[zr] version mismatch");
    }

    // On Hyprland's own IPC socket (`hyprctl zr version`), which zr-host already talks to.
    HyprlandAPI::registerHyprCtlCommand(PHANDLE,
                                        SHyprCtlCommand{
                                            .name  = "zr",
                                            .exact = false,
                                            .fn    = [](eHyprCtlOutputFormat, std::string request) -> std::string {
                                                std::istringstream args{request};
                                                std::string        zr, verb;
                                                args >> zr >> verb;
                                                if (verb == "version")
                                                    return std::format(R"({{"plugin": "zr-hypr", "protocol": {}}})", PROTOCOL);
                                                if (verb == "pointer")
                                                    return pointer(args);
                                                if (verb == "scroll")
                                                    return scroll(args);
                                                if (verb == "layers")
                                                    return layers(args);
                                                if (verb == "pointer-at")
                                                    return pointerAt(args);
                                                if (verb == "copy-times")
                                                    return copyTimes::request();
                                                if (verb == "commit-copy")
                                                    return commitCopy::request();
                                                if (verb == "timeline")
                                                    return copyTimes::timeline(args);
                                                return "zr: unknown request (try: zr version)";
                                            },
                                        });

    if (!commitCopy::init())
        HyprlandAPI::addNotification(PHANDLE, "[zr] can't hook Hyprland's capture copy: windows on zr-0 wait for its frames", CHyprColor{1.0, 0.6, 0.2, 1.0}, 5000);
    HyprlandAPI::addNotification(PHANDLE, "[zr] loaded", CHyprColor{0.2, 1.0, 0.2, 1.0}, 3000);
    return {"zr", "XR desktop bridge", "zr", "0.1.0"};
}

APICALL EXPORT void PLUGIN_EXIT() {}
