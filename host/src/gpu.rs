//! EGL/GL on the capture GPU: import a captured dmabuf as a GL texture the encoder can read.

use std::ffi::c_void;
use std::os::fd::{AsRawFd, BorrowedFd};

use anyhow::{Context, bail};
use gbm::AsRaw;
use khronos_egl as egl;

const PLATFORM_GBM_KHR: egl::Enum = 0x31D7;
const LINUX_DMA_BUF_EXT: egl::Enum = 0x3270;
const LINUX_DRM_FOURCC_EXT: egl::Attrib = 0x3271;
const DMA_BUF_PLANE0_FD_EXT: egl::Attrib = 0x3272;
const DMA_BUF_PLANE0_OFFSET_EXT: egl::Attrib = 0x3273;
const DMA_BUF_PLANE0_PITCH_EXT: egl::Attrib = 0x3274;
const DMA_BUF_PLANE0_MODIFIER_LO_EXT: egl::Attrib = 0x3443;
const DMA_BUF_PLANE0_MODIFIER_HI_EXT: egl::Attrib = 0x3444;

const GL_TEXTURE_2D: u32 = 0x0DE1;
const GL_RGBA8: u32 = 0x8058;
const GL_READ_FRAMEBUFFER: u32 = 0x8CA8;
const GL_DRAW_FRAMEBUFFER: u32 = 0x8CA9;
const GL_COLOR_ATTACHMENT0: u32 = 0x8CE0;
const GL_COLOR_BUFFER_BIT: u32 = 0x4000;
const GL_NEAREST: u32 = 0x2600;

/// The few GL entry points we use, resolved once after the context is current.
struct Gl {
    gen_textures: extern "system" fn(n: i32, textures: *mut u32),
    bind_texture: extern "system" fn(target: u32, texture: u32),
    tex_storage_2d:
        extern "system" fn(target: u32, levels: i32, internal_format: u32, width: i32, height: i32),
    egl_image_target_texture_2d: extern "system" fn(target: u32, image: *mut c_void),
    gen_framebuffers: extern "system" fn(n: i32, framebuffers: *mut u32),
    bind_framebuffer: extern "system" fn(target: u32, framebuffer: u32),
    framebuffer_texture_2d:
        extern "system" fn(target: u32, attachment: u32, textarget: u32, texture: u32, level: i32),
    #[allow(clippy::type_complexity)]
    blit_framebuffer: extern "system" fn(i32, i32, i32, i32, i32, i32, i32, i32, u32, u32),
    clear: extern "system" fn(mask: u32),
    get_error: extern "system" fn() -> u32,
}

/// One plane of a dmabuf, as allocated by GBM.
pub struct DmabufPlane<'a> {
    pub fd: BorrowedFd<'a>,
    pub offset: u32,
    pub stride: u32,
}

pub struct Gpu {
    gl: Gl,
    egl: egl::Instance<egl::Static>,
    display: egl::Display,
    context: egl::Context,
    images: Vec<egl::Image>,
}

impl Gpu {
    /// Create a surfaceless desktop-GL context on the given GBM device and make it current on this thread.
    pub fn new<T: std::os::fd::AsFd>(gbm: &gbm::Device<T>) -> anyhow::Result<Self> {
        let egl = egl::Instance::new(egl::Static);
        // SAFETY: the GBM device pointer is valid for the lifetime of `gbm`, which outlives this Gpu in our usage.
        let display = unsafe {
            egl.get_platform_display(
                PLATFORM_GBM_KHR,
                gbm.as_raw() as *mut c_void,
                &[egl::ATTRIB_NONE],
            )
        }
        .context("eglGetPlatformDisplay(GBM)")?;
        egl.initialize(display).context("eglInitialize")?;
        egl.bind_api(egl::OPENGL_API)
            .context("eglBindAPI(OpenGL)")?;
        let config = egl
            .choose_first_config(display, &[egl::RENDERABLE_TYPE, egl::OPENGL_BIT, egl::NONE])?
            .context("no EGL config with desktop OpenGL")?;
        let context = egl
            .create_context(display, config, None, &[egl::NONE])
            .context("eglCreateContext")?;
        egl.make_current(display, None, None, Some(context))
            .context("eglMakeCurrent (surfaceless)")?;

        fn load<F: Copy>(egl: &egl::Instance<egl::Static>, name: &str) -> anyhow::Result<F> {
            let f = egl
                .get_proc_address(name)
                .with_context(|| format!("{name} unavailable"))?;
            // SAFETY: F is the documented signature of `name`; both are plain function pointers.
            Ok(unsafe { std::mem::transmute_copy(&f) })
        }
        let gl = Gl {
            gen_textures: load(&egl, "glGenTextures")?,
            bind_texture: load(&egl, "glBindTexture")?,
            tex_storage_2d: load(&egl, "glTexStorage2D")?,
            egl_image_target_texture_2d: load(&egl, "glEGLImageTargetTexture2DOES")?,
            gen_framebuffers: load(&egl, "glGenFramebuffers")?,
            bind_framebuffer: load(&egl, "glBindFramebuffer")?,
            framebuffer_texture_2d: load(&egl, "glFramebufferTexture2D")?,
            blit_framebuffer: load(&egl, "glBlitFramebuffer")?,
            clear: load(&egl, "glClear")?,
            get_error: load(&egl, "glGetError")?,
        };
        Ok(Self {
            gl,
            egl,
            display,
            context,
            images: Vec::new(),
        })
    }

    fn check(&self, what: &str) -> anyhow::Result<()> {
        match (self.gl.get_error)() {
            0 => Ok(()),
            e => bail!("{what} failed (GL error {e:#x})"),
        }
    }

    /// Wrap a single-plane dmabuf in a GL_TEXTURE_2D. The texture aliases the buffer, so later captures into
    /// the same dmabuf show up without re-importing.
    pub fn import(
        &mut self,
        width: u32,
        height: u32,
        fourcc: u32,
        modifier: u64,
        plane: DmabufPlane,
    ) -> anyhow::Result<u32> {
        let attribs = [
            egl::WIDTH as egl::Attrib,
            width as egl::Attrib,
            egl::HEIGHT as egl::Attrib,
            height as egl::Attrib,
            LINUX_DRM_FOURCC_EXT,
            fourcc as egl::Attrib,
            DMA_BUF_PLANE0_FD_EXT,
            plane.fd.as_raw_fd() as egl::Attrib,
            DMA_BUF_PLANE0_OFFSET_EXT,
            plane.offset as egl::Attrib,
            DMA_BUF_PLANE0_PITCH_EXT,
            plane.stride as egl::Attrib,
            DMA_BUF_PLANE0_MODIFIER_LO_EXT,
            (modifier & 0xffff_ffff) as egl::Attrib,
            DMA_BUF_PLANE0_MODIFIER_HI_EXT,
            (modifier >> 32) as egl::Attrib,
            egl::ATTRIB_NONE,
        ];
        // SAFETY: dmabuf imports require EGL_NO_CONTEXT and a null client buffer.
        let image = unsafe {
            self.egl.create_image(
                self.display,
                egl::Context::from_ptr(egl::NO_CONTEXT),
                LINUX_DMA_BUF_EXT,
                egl::ClientBuffer::from_ptr(std::ptr::null_mut()),
                &attribs,
            )
        }
        .context("eglCreateImage(dmabuf)")?;
        self.images.push(image);

        let mut texture = 0;
        (self.gl.gen_textures)(1, &mut texture);
        (self.gl.bind_texture)(GL_TEXTURE_2D, texture);
        (self.gl.egl_image_target_texture_2d)(GL_TEXTURE_2D, image.as_ptr());
        self.check("binding the dmabuf image to a texture")?;
        Ok(texture)
    }

    /// A GL-allocated texture. NVENC refuses to register EGLImage-backed textures, so frames are copied here.
    pub fn staging_texture(&self, width: u32, height: u32) -> anyhow::Result<u32> {
        let mut texture = 0;
        (self.gl.gen_textures)(1, &mut texture);
        (self.gl.bind_texture)(GL_TEXTURE_2D, texture);
        (self.gl.tex_storage_2d)(GL_TEXTURE_2D, 1, GL_RGBA8, width as i32, height as i32);
        self.check("allocating the staging texture")?;
        Ok(texture)
    }

    /// Bind `src` for reading and `dst` for drawing, once; `copy` then only issues the blit.
    pub fn setup_copy(&self, src: u32, dst: u32) -> anyhow::Result<()> {
        let mut fbos = [0u32; 2];
        (self.gl.gen_framebuffers)(2, fbos.as_mut_ptr());
        (self.gl.bind_framebuffer)(GL_READ_FRAMEBUFFER, fbos[0]);
        (self.gl.framebuffer_texture_2d)(
            GL_READ_FRAMEBUFFER,
            GL_COLOR_ATTACHMENT0,
            GL_TEXTURE_2D,
            src,
            0,
        );
        (self.gl.bind_framebuffer)(GL_DRAW_FRAMEBUFFER, fbos[1]);
        (self.gl.framebuffer_texture_2d)(
            GL_DRAW_FRAMEBUFFER,
            GL_COLOR_ATTACHMENT0,
            GL_TEXTURE_2D,
            dst,
            0,
        );
        // Where the staging texture is larger than what `copy` writes (padding), it stays black.
        (self.gl.clear)(GL_COLOR_BUFFER_BIT);
        self.check("setting up the copy framebuffers")
    }

    /// GPU-side blit (converts RGB to RGBA); queued on the context, ordered before the encoder's next read.
    pub fn copy(&self, width: u32, height: u32) -> anyhow::Result<()> {
        let (w, h) = (width as i32, height as i32);
        (self.gl.blit_framebuffer)(0, 0, w, h, 0, 0, w, h, GL_COLOR_BUFFER_BIT, GL_NEAREST);
        self.check("copying the captured frame")
    }
}

impl Drop for Gpu {
    fn drop(&mut self) {
        for image in self.images.drain(..) {
            let _ = self.egl.destroy_image(self.display, image);
        }
        let _ = self.egl.make_current(self.display, None, None, None);
        let _ = self.egl.destroy_context(self.display, self.context);
        let _ = self.egl.terminate(self.display);
    }
}
