//! Shared Wayland client state: registry, window list, capture session and frame events.

use anyhow::Context;
use wayland_client::protocol::{wl_buffer::WlBuffer, wl_registry};
use wayland_client::{
    Connection, Dispatch, EventQueue, Proxy, QueueHandle, delegate_noop, event_created_child,
};
use wayland_protocols::ext::foreign_toplevel_list::v1::client::{
    ext_foreign_toplevel_handle_v1::{self, ExtForeignToplevelHandleV1},
    ext_foreign_toplevel_list_v1::{self, ExtForeignToplevelListV1},
};
use wayland_protocols::ext::image_capture_source::v1::client::{
    ext_foreign_toplevel_image_capture_source_manager_v1::ExtForeignToplevelImageCaptureSourceManagerV1,
    ext_image_capture_source_v1::ExtImageCaptureSourceV1,
};
use wayland_protocols::ext::image_copy_capture::v1::client::{
    ext_image_copy_capture_frame_v1::{self, ExtImageCopyCaptureFrameV1},
    ext_image_copy_capture_manager_v1::ExtImageCopyCaptureManagerV1,
    ext_image_copy_capture_session_v1::{self, ExtImageCopyCaptureSessionV1},
};
use wayland_protocols::wp::linux_dmabuf::zv1::client::{
    zwp_linux_buffer_params_v1::ZwpLinuxBufferParamsV1, zwp_linux_dmabuf_v1::ZwpLinuxDmabufV1,
};

pub struct Toplevel {
    pub handle: ExtForeignToplevelHandleV1,
    pub title: String,
    pub app_id: String,
    pub identifier: String,
}

/// Buffer requirements announced by a capture session (everything before `done`).
#[derive(Default, Debug)]
pub struct Constraints {
    pub size: Option<(u32, u32)>,
    pub dmabuf_device: Option<u64>,
    /// (DRM fourcc, modifiers)
    pub dmabuf_formats: Vec<(u32, Vec<u64>)>,
    pub done: bool,
    /// Completed batches; the compositor sends a new one whenever the constraints change (e.g. a resize).
    pub batches: u32,
    pub stopped: bool,
}

#[derive(Default)]
pub struct FrameEvents {
    /// CLOCK_MONOTONIC nanoseconds at which the compositor presented this content.
    pub presented_ns: Option<u64>,
    pub damage: Vec<(i32, i32, i32, i32)>,
    /// `Ok` on ready, `Err(reason)` on failed.
    pub outcome: Option<Result<(), u32>>,
}

#[derive(Default)]
pub struct State {
    /// (interface, registry name, version)
    pub globals: Vec<(String, u32, u32)>,
    pub toplevels: Vec<Toplevel>,
    pub constraints: Constraints,
    pub frame: FrameEvents,
}

pub struct Client {
    pub queue: EventQueue<State>,
    pub qh: QueueHandle<State>,
    pub registry: wl_registry::WlRegistry,
    pub state: State,
}

impl Client {
    pub fn connect() -> anyhow::Result<Self> {
        let conn = Connection::connect_to_env().context("connecting to the Wayland compositor")?;
        let mut queue = conn.new_event_queue();
        let qh = queue.handle();
        let registry = conn.display().get_registry(&qh, ());
        let mut state = State::default();
        queue.roundtrip(&mut state)?;
        Ok(Self {
            queue,
            qh,
            registry,
            state,
        })
    }

    pub fn global_version(&self, interface: &str) -> Option<u32> {
        self.state
            .globals
            .iter()
            .find(|(i, _, _)| i == interface)
            .map(|(_, _, v)| *v)
    }

    pub fn bind<I: Proxy + 'static>(&self, version: u32) -> anyhow::Result<I>
    where
        State: Dispatch<I, ()>,
    {
        let interface = I::interface().name;
        let &(_, name, available) = self
            .state
            .globals
            .iter()
            .find(|(i, _, _)| i == interface)
            .with_context(|| format!("compositor does not offer {interface}"))?;
        anyhow::ensure!(
            available >= version,
            "{interface} v{available} is older than required v{version}"
        );
        Ok(self.registry.bind(name, version, &self.qh, ()))
    }

    /// Bind the toplevel list and wait until the initial windows and their properties have arrived.
    pub fn list_toplevels(&mut self) -> anyhow::Result<ExtForeignToplevelListV1> {
        let list = self.bind::<ExtForeignToplevelListV1>(1)?;
        // First roundtrip delivers the handles, the second their initial properties.
        self.queue.roundtrip(&mut self.state)?;
        self.queue.roundtrip(&mut self.state)?;
        Ok(list)
    }

    pub fn dispatch_until(&mut self, mut done: impl FnMut(&State) -> bool) -> anyhow::Result<()> {
        while !done(&self.state) {
            self.queue.blocking_dispatch(&mut self.state)?;
        }
        Ok(())
    }
}

impl Dispatch<wl_registry::WlRegistry, ()> for State {
    fn event(
        state: &mut Self,
        _: &wl_registry::WlRegistry,
        event: wl_registry::Event,
        _: &(),
        _: &Connection,
        _: &QueueHandle<Self>,
    ) {
        if let wl_registry::Event::Global {
            name,
            interface,
            version,
        } = event
        {
            state.globals.push((interface, name, version));
        }
    }
}

impl Dispatch<ExtForeignToplevelListV1, ()> for State {
    fn event(
        state: &mut Self,
        _: &ExtForeignToplevelListV1,
        event: ext_foreign_toplevel_list_v1::Event,
        _: &(),
        _: &Connection,
        _: &QueueHandle<Self>,
    ) {
        if let ext_foreign_toplevel_list_v1::Event::Toplevel { toplevel } = event {
            state.toplevels.push(Toplevel {
                handle: toplevel,
                title: String::new(),
                app_id: String::new(),
                identifier: String::new(),
            });
        }
    }

    event_created_child!(State, ExtForeignToplevelListV1, [
        ext_foreign_toplevel_list_v1::EVT_TOPLEVEL_OPCODE => (ExtForeignToplevelHandleV1, ()),
    ]);
}

impl Dispatch<ExtForeignToplevelHandleV1, ()> for State {
    fn event(
        state: &mut Self,
        handle: &ExtForeignToplevelHandleV1,
        event: ext_foreign_toplevel_handle_v1::Event,
        _: &(),
        _: &Connection,
        _: &QueueHandle<Self>,
    ) {
        let Some(t) = state.toplevels.iter_mut().find(|t| &t.handle == handle) else {
            return;
        };
        match event {
            ext_foreign_toplevel_handle_v1::Event::Title { title } => t.title = title,
            ext_foreign_toplevel_handle_v1::Event::AppId { app_id } => t.app_id = app_id,
            ext_foreign_toplevel_handle_v1::Event::Identifier { identifier } => {
                t.identifier = identifier
            }
            ext_foreign_toplevel_handle_v1::Event::Closed => {
                state.toplevels.retain(|t| &t.handle != handle)
            }
            _ => {}
        }
    }
}

impl Dispatch<ExtImageCopyCaptureSessionV1, ()> for State {
    fn event(
        state: &mut Self,
        _: &ExtImageCopyCaptureSessionV1,
        event: ext_image_copy_capture_session_v1::Event,
        _: &(),
        _: &Connection,
        _: &QueueHandle<Self>,
    ) {
        use ext_image_copy_capture_session_v1::Event;
        let c = &mut state.constraints;
        // The first event after a `done` starts a replacement batch, not an addition to the old one.
        if c.done && !matches!(event, Event::Done | Event::Stopped) {
            c.size = None;
            c.dmabuf_device = None;
            c.dmabuf_formats.clear();
            c.done = false;
        }
        match event {
            Event::BufferSize { width, height } => c.size = Some((width, height)),
            Event::DmabufDevice { device } => {
                c.dmabuf_device = device.try_into().ok().map(u64::from_ne_bytes);
            }
            Event::DmabufFormat { format, modifiers } => {
                let mods = modifiers
                    .chunks_exact(8)
                    .map(|b| u64::from_ne_bytes(b.try_into().unwrap()))
                    .collect();
                c.dmabuf_formats.push((format, mods));
            }
            Event::Done => {
                c.done = true;
                c.batches += 1;
            }
            Event::Stopped => c.stopped = true,
            _ => {}
        }
    }
}

impl Dispatch<ExtImageCopyCaptureFrameV1, ()> for State {
    fn event(
        state: &mut Self,
        _: &ExtImageCopyCaptureFrameV1,
        event: ext_image_copy_capture_frame_v1::Event,
        _: &(),
        _: &Connection,
        _: &QueueHandle<Self>,
    ) {
        use ext_image_copy_capture_frame_v1::Event;
        let f = &mut state.frame;
        match event {
            Event::Damage {
                x,
                y,
                width,
                height,
            } => f.damage.push((x, y, width, height)),
            Event::PresentationTime {
                tv_sec_hi,
                tv_sec_lo,
                tv_nsec,
            } => {
                let secs = ((tv_sec_hi as u64) << 32) | tv_sec_lo as u64;
                f.presented_ns = Some(secs * 1_000_000_000 + tv_nsec as u64);
            }
            Event::Ready => f.outcome = Some(Ok(())),
            Event::Failed { reason } => f.outcome = Some(Err(reason.into())),
            _ => {}
        }
    }
}

delegate_noop!(State: ExtForeignToplevelImageCaptureSourceManagerV1);
delegate_noop!(State: ExtImageCaptureSourceV1);
delegate_noop!(State: ExtImageCopyCaptureManagerV1);
delegate_noop!(State: ignore ZwpLinuxDmabufV1);
delegate_noop!(State: ignore ZwpLinuxBufferParamsV1);
delegate_noop!(State: ignore WlBuffer);

/// CLOCK_MONOTONIC in nanoseconds, the clock the compositor uses for presentation timestamps.
pub fn monotonic_ns() -> u64 {
    let mut ts = libc::timespec {
        tv_sec: 0,
        tv_nsec: 0,
    };
    // SAFETY: valid pointer to a timespec; CLOCK_MONOTONIC is always available on Linux.
    unsafe { libc::clock_gettime(libc::CLOCK_MONOTONIC, &mut ts) };
    ts.tv_sec as u64 * 1_000_000_000 + ts.tv_nsec as u64
}
