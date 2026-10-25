//! `zr-host capture <window> [frames] [out.hevc]`: capture one window into GPU buffers, optionally encode
//! with NVENC, and report timings.

use std::fs::File;
use std::io::Write;
use std::os::fd::AsFd;
use std::os::unix::fs::MetadataExt;

use anyhow::{Context, bail};
use gbm::{BufferObjectFlags, Format, Modifier};
use wayland_protocols::ext::image_capture_source::v1::client::ext_foreign_toplevel_image_capture_source_manager_v1::ExtForeignToplevelImageCaptureSourceManagerV1;
use wayland_protocols::ext::image_copy_capture::v1::client::{
    ext_image_copy_capture_manager_v1::{ExtImageCopyCaptureManagerV1, Options},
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

pub fn run(target: &str, frames: usize, out: Option<&str>) -> anyhow::Result<()> {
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
    println!(
        "capturing [{}] {} — {}",
        toplevel.identifier, toplevel.app_id, toplevel.title
    );

    let sources = client.bind::<ExtForeignToplevelImageCaptureSourceManagerV1>(1)?;
    let capture = client.bind::<ExtImageCopyCaptureManagerV1>(1)?;
    let dmabuf = client.bind::<ZwpLinuxDmabufV1>(4)?;

    let source = sources.create_source(&toplevel.handle, &client.qh, ());
    let session = capture.create_session(&source, Options::empty(), &client.qh, ());
    client.dispatch_until(|s| s.constraints.done || s.constraints.stopped)?;
    let c = &client.state.constraints;
    if c.stopped {
        bail!("compositor stopped the capture session before it started");
    }
    let (width, height) = c.size.context("compositor sent no buffer size")?;
    let device = c
        .dmabuf_device
        .context("compositor offers no dmabuf capture for this window")?;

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
    println!(
        "buffer {width}x{height}, format {format:?}, {} modifiers offered, device {}",
        modifiers.len(),
        render_node_path(device)?.display()
    );

    let gbm = gbm::Device::new(
        File::options()
            .read(true)
            .write(true)
            .open(render_node_path(device)?)?,
    )?;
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
        "allocated: modifier {modifier:#018x}, {} plane(s)",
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
    let buffer = params.create_immed(
        width as i32,
        height as i32,
        format as u32,
        Flags::empty(),
        &client.qh,
        (),
    );

    // Field order matters: the encoder must be dropped while the GL context still exists.
    struct Encoding {
        encoder: Encoder,
        gpu: Gpu,
        file: File,
    }
    let mut encoding = match out {
        Some(path) => {
            let mut gpu = Gpu::new(&gbm)?;
            let fd = bo.fd_for_plane(0)?;
            let plane = DmabufPlane {
                fd: fd.as_fd(),
                offset: bo.offset(0),
                stride: bo.stride_for_plane(0),
            };
            let captured = gpu.import(width, height, format as u32, modifier, plane)?;
            let staging = gpu.staging_texture(width, height)?;
            gpu.setup_copy(captured, staging)?;
            let encoder = Encoder::new(
                staging,
                Settings {
                    width,
                    height,
                    fps: 90,
                    bitrate: 20_000_000,
                },
            )?;
            println!("encoding HEVC to {path}");
            Some(Encoding {
                encoder,
                gpu,
                file: File::create(path)?,
            })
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
        client.state.frame = FrameEvents::default();
        let requested = monotonic_ns();
        let frame = session.create_frame(&client.qh, ());
        frame.attach_buffer(&buffer);
        frame.damage_buffer(0, 0, width as i32, height as i32);
        frame.capture();
        client.dispatch_until(|s| s.frame.outcome.is_some())?;
        let ready = monotonic_ns();
        frame.destroy();

        if let Some(Err(reason)) = client.state.frame.outcome {
            bail!("frame {i} failed (reason {reason})");
        }
        let presented = client.state.frame.presented_ns;
        if let Some(e) = &mut encoding {
            let start = monotonic_ns();
            let mut size = 0;
            e.gpu.copy(width, height)?;
            e.encoder.encode(ready, |data| {
                size = data.len();
                Ok(e.file.write_all(data)?)
            })?;
            let done = monotonic_ns();
            if i > 0 {
                encode_time.push(done - start);
                frame_kb.push(size as u64 / 1024);
                if let Some(p) = presented {
                    presented_to_encoded.push(done.saturating_sub(p));
                }
            }
        }

        // The first frame is always full damage and not waited for, so it says nothing about steady state.
        if i == 0 {
            continue;
        }
        wait.push(ready - requested);
        if let Some(p) = presented {
            latency.push(ready.saturating_sub(p));
        }
        let area: i64 = client
            .state
            .frame
            .damage
            .iter()
            .map(|&(_, _, w, h)| w as i64 * h as i64)
            .sum();
        damaged_pct.push((area * 100 / (width as i64 * height as i64)) as u64);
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
