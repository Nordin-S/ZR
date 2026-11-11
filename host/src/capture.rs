//! Window capture into a GPU buffer, and optional NVENC encoding of it.
//! `zr-host capture <window> [frames] [out.hevc]` measures both.

use std::fs::File;
use std::io::Write;
use std::os::fd::AsFd;
use std::os::unix::fs::MetadataExt;

use anyhow::{Context, bail};
use gbm::{BufferObject, BufferObjectFlags, Format, Modifier};
use wayland_client::protocol::wl_buffer::WlBuffer;
use wayland_protocols::ext::image_capture_source::v1::client::ext_foreign_toplevel_image_capture_source_manager_v1::ExtForeignToplevelImageCaptureSourceManagerV1;
use wayland_protocols::ext::image_copy_capture::v1::client::{
    ext_image_copy_capture_frame_v1::FailureReason,
    ext_image_copy_capture_manager_v1::{ExtImageCopyCaptureManagerV1, Options},
    ext_image_copy_capture_session_v1::ExtImageCopyCaptureSessionV1,
};
use wayland_protocols::wp::linux_dmabuf::zv1::client::{zwp_linux_buffer_params_v1::Flags, zwp_linux_dmabuf_v1::ZwpLinuxDmabufV1};

use crate::gpu::{DmabufPlane, Gpu};
use crate::nvenc::{Encoder, Settings};
use crate::stats::Samples;
use crate::wl::{Client, FrameEvents, monotonic_ns};

/// Formats we can hand to the encoder, in order of preference.
const PREFERRED_FORMATS: &[Format] = &[
    Format::Xrgb8888,
    Format::Argb8888,
    Format::Xbgr8888,
    Format::Abgr8888,
];

/// A capture session for one window, writing every frame into the same dmabuf.
pub struct Capture {
    /// The window's ext-foreign-toplevel identifier.
    pub identifier: String,
    client: Client,
    session: ExtImageCopyCaptureSessionV1,
    dmabuf: ZwpLinuxDmabufV1,
    gbm: gbm::Device<File>,
    buffer: Buffer,
}

/// The dmabuf frames are copied into, matching one batch of session constraints.
struct Buffer {
    wl: WlBuffer,
    bo: BufferObject<()>,
    width: u32,
    height: u32,
    format: Format,
    modifier: u64,
    batch: u32,
}

pub enum Captured {
    Frame(Frame),
    /// The window changed size: call `Capture::resize` before the next frame.
    Resized,
}

pub struct Frame {
    pub ready_ns: u64,
    /// When the compositor presented this content, if it said.
    pub presented_ns: Option<u64>,
    pub damaged_pct: u64,
}

impl Capture {
    pub fn open(target: &str) -> anyhow::Result<Self> {
        let mut client = Client::connect()?;
        let _list = client.list_toplevels()?;
        let toplevel = client
            .state
            .toplevels
            .iter()
            .find(|t| t.identifier == target || t.app_id == target)
            .with_context(|| {
                format!("no window with identifier or app_id '{target}' (see `zr-host probe`)")
            })?;
        // No title: the stream's logs end up where AI reads them, and here it isn't known whether the user let it.
        println!("capturing [{}] {}", toplevel.identifier, toplevel.app_id);
        let identifier = toplevel.identifier.clone();

        let sources = client.bind::<ExtForeignToplevelImageCaptureSourceManagerV1>(1)?;
        let capture = client.bind::<ExtImageCopyCaptureManagerV1>(1)?;
        let dmabuf = client.bind::<ZwpLinuxDmabufV1>(4)?;

        let source = sources.create_source(&toplevel.handle, &client.qh, ());
        // The cursor is the only feedback for where the headset's ray points; it is drawn where uinput put it.
        let session = capture.create_session(&source, Options::PaintCursors, &client.qh, ());
        client.dispatch_until(|s| s.constraints.done || s.constraints.stopped)?;
        let c = &client.state.constraints;
        if c.stopped {
            bail!("compositor stopped the capture session before it started");
        }
        let device = c
            .dmabuf_device
            .context("compositor offers no dmabuf capture for this window")?;
        println!("device {}", render_node_path(device)?.display());
        let gbm = gbm::Device::new(
            File::options()
                .read(true)
                .write(true)
                .open(render_node_path(device)?)?,
        )?;
        let buffer = allocate(&client, &dmabuf, &gbm)?;

        Ok(Self {
            identifier,
            client,
            session,
            dmabuf,
            gbm,
            buffer,
        })
    }

    pub fn size(&self) -> (u32, u32) {
        (self.buffer.width, self.buffer.height)
    }

    /// Block until the window has new content and it has been copied into the buffer.
    pub fn next_frame(&mut self) -> anyhow::Result<Captured> {
        let (width, height) = self.size();
        self.client.state.frame = FrameEvents::default();
        let frame = self.session.create_frame(&self.client.qh, ());
        frame.attach_buffer(&self.buffer.wl);
        frame.damage_buffer(0, 0, width as i32, height as i32);
        frame.capture();
        self.client.dispatch_until(|s| s.frame.outcome.is_some())?;
        let ready_ns = monotonic_ns();
        frame.destroy();

        let events = &self.client.state.frame;
        if let Some(Err(reason)) = events.outcome {
            // How the compositor tells us the window was resized: our buffer no longer fits.
            if reason == FailureReason::BufferConstraints as u32 {
                return Ok(Captured::Resized);
            }
            bail!("capture failed (reason {reason})");
        }
        let area: i64 = events
            .damage
            .iter()
            .map(|&(_, _, w, h)| w as i64 * h as i64)
            .sum();
        Ok(Captured::Frame(Frame {
            ready_ns,
            presented_ns: events.presented_ns,
            damaged_pct: (area * 100 / (width as i64 * height as i64)) as u64,
        }))
    }

    /// Reallocate the buffer for the session's new constraints. Drop any `Encoding` first: it reads the
    /// old buffer.
    pub fn resize(&mut self) -> anyhow::Result<()> {
        let batch = self.buffer.batch;
        // The new constraints may have arrived before the failed frame or may still be on their way.
        self.client
            .dispatch_until(|s| s.constraints.batches > batch || s.constraints.stopped)?;
        let buffer = allocate(&self.client, &self.dmabuf, &self.gbm)?;
        std::mem::replace(&mut self.buffer, buffer).wl.destroy();
        Ok(())
    }

    /// An HEVC encoder reading this capture's buffer. It must be dropped before the Capture.
    pub fn encoder(&self, fps: u32, bitrate: u32) -> anyhow::Result<Encoding> {
        let b = &self.buffer;
        let mut gpu = Gpu::new(&self.gbm)?;
        let fd = b.bo.fd_for_plane(0)?;
        let plane = DmabufPlane {
            fd: fd.as_fd(),
            offset: b.bo.offset(0),
            stride: b.bo.stride_for_plane(0),
        };
        let captured = gpu.import(b.width, b.height, b.format as u32, b.modifier, plane)?;
        // The picture fills the top-left; the headset shows only that (proto/wire.md, Geometry).
        let (coded_w, coded_h) = (b.width.max(MIN_CODED), b.height.max(MIN_CODED));
        let staging = gpu.staging_texture(coded_w, coded_h)?;
        gpu.setup_copy(captured, staging)?;
        let encoder = Encoder::new(
            staging,
            Settings {
                width: coded_w,
                height: coded_h,
                fps,
                bitrate,
            },
        )?;
        Ok(Encoding {
            encoder,
            gpu,
            width: b.width,
            height: b.height,
        })
    }
}

/// The smallest picture side the Quest 2's HEVC decoder accepts (its media_codecs.xml: 128x128); smaller windows
/// are padded to it.
const MIN_CODED: u32 = 128;

pub struct Encoding {
    // Field order matters: the encoder must be dropped while the GL context still exists.
    encoder: Encoder,
    gpu: Gpu,
    width: u32,
    height: u32,
}

impl Encoding {
    /// Encode the capture buffer's current contents; `sink` receives the Annex-B access unit.
    pub fn encode(
        &mut self,
        timestamp: u64,
        sink: impl FnOnce(&[u8]) -> anyhow::Result<()>,
    ) -> anyhow::Result<()> {
        self.gpu.copy(self.width, self.height)?;
        self.encoder.encode(timestamp, sink)
    }
}

pub fn run(target: &str, frames: usize, out: Option<&str>) -> anyhow::Result<()> {
    let mut capture = Capture::open(target)?;
    let mut encoding = match out {
        Some(path) => {
            let encoding = capture.encoder(90, 20_000_000)?;
            println!("encoding HEVC to {path}");
            Some((encoding, File::create(path)?))
        }
        None => None,
    };

    let mut wait = Samples::default();
    let mut latency = Samples::default();
    let mut damaged_pct = Samples::default();
    let mut encode_time = Samples::default();
    let mut presented_to_encoded = Samples::default();
    let mut frame_kb = Samples::default();
    let started = monotonic_ns();
    for i in 0..frames {
        let requested = monotonic_ns();
        let frame = match capture.next_frame().with_context(|| format!("frame {i}"))? {
            Captured::Frame(f) => f,
            // One output file has one size; `zr-host stream` is the path that follows resizes.
            Captured::Resized => bail!("window resized during capture (frame {i})"),
        };
        if let Some((e, file)) = &mut encoding {
            let start = monotonic_ns();
            let mut size = 0;
            e.encode(frame.ready_ns, |data| {
                size = data.len();
                Ok(file.write_all(data)?)
            })?;
            let done = monotonic_ns();
            if i > 0 {
                encode_time.push(done - start);
                frame_kb.push(size as u64 / 1024);
                if let Some(p) = frame.presented_ns {
                    presented_to_encoded.push(done.saturating_sub(p));
                }
            }
        }

        // The first frame is always full damage and not waited for, so it says nothing about steady state.
        if i == 0 {
            continue;
        }
        wait.push(frame.ready_ns - requested);
        if let Some(p) = frame.presented_ns {
            latency.push(frame.ready_ns.saturating_sub(p));
        }
        damaged_pct.push(frame.damaged_pct);
    }
    let elapsed_s = (monotonic_ns() - started) as f64 / 1e9;

    println!(
        "\n{} frames in {elapsed_s:.2}s ({:.1} fps)",
        frames,
        frames as f64 / elapsed_s
    );
    println!("wait for new frame   {}", wait.summary_ms());
    println!("presented -> ready   {}", latency.summary_ms());
    println!("damaged area (%)     {}", damaged_pct.summary_raw());
    if encoding.is_some() {
        println!("encode               {}", encode_time.summary_ms());
        println!("presented -> encoded {}", presented_to_encoded.summary_ms());
        println!("frame size (KiB)     {}", frame_kb.summary_raw());
    }
    Ok(())
}

/// Allocate a capture buffer for the session's latest constraints.
fn allocate(
    client: &Client,
    dmabuf: &ZwpLinuxDmabufV1,
    gbm: &gbm::Device<File>,
) -> anyhow::Result<Buffer> {
    let c = &client.state.constraints;
    if c.stopped {
        bail!("compositor stopped the capture session");
    }
    let (width, height) = c.size.context("compositor sent no buffer size")?;
    let (format, modifiers) = PREFERRED_FORMATS
        .iter()
        .find_map(|f| {
            c.dmabuf_formats
                .iter()
                .find(|(code, _)| *code == *f as u32)
                .map(|(_, m)| (*f, m.clone()))
        })
        .with_context(|| {
            format!(
                "no usable dmabuf format among {:?}",
                c.dmabuf_formats
                    .iter()
                    .map(|(f, _)| fourcc(*f))
                    .collect::<Vec<_>>()
            )
        })?;

    let bo = gbm
        .create_buffer_object_with_modifiers2::<()>(
            width,
            height,
            format,
            modifiers.iter().map(|&m| Modifier::from(m)),
            BufferObjectFlags::RENDERING,
        )
        .context("GBM could not allocate a capture buffer")?;
    let modifier: u64 = bo.modifier().into();
    println!(
        "buffer {width}x{height}, format {format:?}, modifier {modifier:#018x} ({} offered), {} plane(s)",
        modifiers.len(),
        bo.plane_count()
    );

    let params = dmabuf.create_params(&client.qh, ());
    for plane in 0..bo.plane_count() as i32 {
        let fd = bo.fd_for_plane(plane)?;
        params.add(
            fd.as_fd(),
            plane as u32,
            bo.offset(plane),
            bo.stride_for_plane(plane),
            (modifier >> 32) as u32,
            modifier as u32,
        );
    }
    let wl = params.create_immed(
        width as i32,
        height as i32,
        format as u32,
        Flags::empty(),
        &client.qh,
        (),
    );
    Ok(Buffer {
        wl,
        bo,
        width,
        height,
        format,
        modifier,
        batch: c.batches,
    })
}

/// Find the render node whose device number matches the dev_t the compositor announced.
fn render_node_path(dev: u64) -> anyhow::Result<std::path::PathBuf> {
    for entry in std::fs::read_dir("/dev/dri")? {
        let path = entry?.path();
        if path
            .file_name()
            .is_some_and(|n| n.to_string_lossy().starts_with("renderD"))
            && std::fs::metadata(&path)?.rdev() == dev
        {
            return Ok(path);
        }
    }
    // Compositors may announce the primary node; its render node is the same GPU.
    for entry in std::fs::read_dir("/dev/dri")? {
        let path = entry?.path();
        if std::fs::metadata(&path)?.rdev() == dev {
            bail!(
                "compositor announced {} (not a render node); not handled yet",
                path.display()
            );
        }
    }
    bail!("no DRM device with dev_t {dev:#x}")
}

fn fourcc(code: u32) -> String {
    code.to_le_bytes().iter().map(|&b| b as char).collect()
}
