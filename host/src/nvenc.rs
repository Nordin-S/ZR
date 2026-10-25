//! Minimal NVENC wrapper: HEVC, ultra-low-latency, OpenGL texture input.
//!
//! The encoder reads the GL texture directly, so captured pixels never leave the GPU.

#![allow(
    non_camel_case_types,
    non_snake_case,
    non_upper_case_globals,
    dead_code,
    clippy::all
)]

#[allow(unused_imports)]
mod sys {
    include!(concat!(env!("OUT_DIR"), "/nvenc.rs"));
}

use std::ffi::c_void;
use std::ptr;

use anyhow::{Context, bail};
use sys::*;

// The header's struct-version and GUID definitions are macros/static consts, which bindgen can't translate.
const API_VERSION: u32 = NVENCAPI_MAJOR_VERSION | (NVENCAPI_MINOR_VERSION << 24);
const fn struct_version(v: u32) -> u32 {
    API_VERSION | (v << 16) | (0x7 << 28)
}
const FUNCTION_LIST_VER: u32 = struct_version(2);
const OPEN_SESSION_VER: u32 = struct_version(1);
const INITIALIZE_PARAMS_VER: u32 = struct_version(7) | (1 << 31);
const CONFIG_VER: u32 = struct_version(9) | (1 << 31);
const PRESET_CONFIG_VER: u32 = struct_version(5) | (1 << 31);
const REGISTER_RESOURCE_VER: u32 = struct_version(5);
const MAP_INPUT_RESOURCE_VER: u32 = struct_version(4);
const CREATE_BITSTREAM_BUFFER_VER: u32 = struct_version(1);
const PIC_PARAMS_VER: u32 = struct_version(7) | (1 << 31);
const LOCK_BITSTREAM_VER: u32 = struct_version(2) | (1 << 31);

const CODEC_HEVC: GUID = GUID {
    Data1: 0x790cdc88,
    Data2: 0x4522,
    Data3: 0x4d7b,
    Data4: [0x94, 0x25, 0xbd, 0xa9, 0x97, 0x5f, 0x76, 0x03],
};
/// P1 is the fastest preset; ultra-low-latency tuning disables lookahead and B-frames.
const PRESET_P1: GUID = GUID {
    Data1: 0xfc0a8d3e,
    Data2: 0x45f8,
    Data3: 0x4cf8,
    Data4: [0x80, 0xc7, 0x29, 0x88, 0x71, 0x59, 0x0e, 0xbf],
};

const GL_TEXTURE_2D: u32 = 0x0DE1;

macro_rules! call {
    ($api:expr, $f:ident ( $($arg:expr),* )) => {{
        let f = $api.$f.context(concat!("NVENC function ", stringify!($f), " missing"))?;
        // SAFETY: the function comes from the driver's function table and the arguments follow the NVENC API.
        let status = unsafe { f($($arg),*) };
        if status != NV_ENC_SUCCESS {
            bail!("{} failed with NVENCSTATUS {}", stringify!($f), status);
        }
    }};
}

pub struct Settings {
    pub width: u32,
    pub height: u32,
    pub fps: u32,
    pub bitrate: u32,
}

pub struct Encoder {
    _lib: libloading::Library,
    api: NV_ENCODE_API_FUNCTION_LIST,
    session: *mut c_void,
    registered: NV_ENC_REGISTERED_PTR,
    bitstream: NV_ENC_OUTPUT_PTR,
    settings: Settings,
    frame_idx: u32,
}

impl Encoder {
    /// Open an encoder bound to the OpenGL context current on this thread, reading from `texture`.
    pub fn new(texture: u32, settings: Settings) -> anyhow::Result<Self> {
        // SAFETY: loading the system NVENC driver library; symbols are checked before use.
        let lib = unsafe { libloading::Library::new("libnvidia-encode.so.1") }
            .context("loading libnvidia-encode.so.1")?;

        let mut max_version = 0u32;
        // SAFETY: symbol signatures match nvEncodeAPI.h.
        unsafe {
            let get_max: libloading::Symbol<unsafe extern "C" fn(*mut u32) -> NVENCSTATUS> =
                lib.get(b"NvEncodeAPIGetMaxSupportedVersion")?;
            get_max(&mut max_version);
        }
        let ours = (NVENCAPI_MAJOR_VERSION << 4) | NVENCAPI_MINOR_VERSION;
        if max_version < ours {
            bail!(
                "driver supports NVENC API {}.{}, we need {}.{}",
                max_version >> 4,
                max_version & 0xf,
                NVENCAPI_MAJOR_VERSION,
                NVENCAPI_MINOR_VERSION
            );
        }

        let mut api = NV_ENCODE_API_FUNCTION_LIST {
            version: FUNCTION_LIST_VER,
            ..Default::default()
        };
        // SAFETY: as above.
        unsafe {
            let create: libloading::Symbol<
                unsafe extern "C" fn(*mut NV_ENCODE_API_FUNCTION_LIST) -> NVENCSTATUS,
            > = lib.get(b"NvEncodeAPICreateInstance")?;
            let status = create(&mut api);
            if status != NV_ENC_SUCCESS {
                bail!("NvEncodeAPICreateInstance failed with {status}");
            }
        }

        let mut session = ptr::null_mut();
        let mut open = NV_ENC_OPEN_ENCODE_SESSION_EX_PARAMS {
            version: OPEN_SESSION_VER,
            deviceType: NV_ENC_DEVICE_TYPE_OPENGL,
            device: ptr::null_mut(), // OpenGL: the context current on this thread
            apiVersion: API_VERSION,
            ..Default::default()
        };
        call!(api, nvEncOpenEncodeSessionEx(&mut open, &mut session));
        // From here on, Drop releases whatever was created if a later step fails; a leaked session
        // makes the driver block at process exit.
        let mut this = Self {
            _lib: lib,
            api,
            session,
            registered: ptr::null_mut(),
            bitstream: ptr::null_mut(),
            settings,
            frame_idx: 0,
        };
        let api = this.api;
        let settings = &this.settings;

        let mut preset = NV_ENC_PRESET_CONFIG {
            version: PRESET_CONFIG_VER,
            presetCfg: NV_ENC_CONFIG {
                version: CONFIG_VER,
                ..Default::default()
            },
            ..Default::default()
        };
        call!(
            api,
            nvEncGetEncodePresetConfigEx(
                session,
                CODEC_HEVC,
                PRESET_P1,
                NV_ENC_TUNING_INFO_ULTRA_LOW_LATENCY,
                &mut preset
            )
        );
        let mut config = preset.presetCfg;
        config.gopLength = NVENC_INFINITE_GOPLENGTH;
        config.frameIntervalP = 1;
        config.rcParams.rateControlMode = NV_ENC_PARAMS_RC_CBR;
        config.rcParams.averageBitRate = settings.bitrate;
        // A one-frame VBV keeps every frame close to the average size, so no frame waits behind a big one.
        config.rcParams.vbvBufferSize = settings.bitrate / settings.fps;
        config.rcParams.vbvInitialDelay = config.rcParams.vbvBufferSize;
        // SAFETY: HEVC is the codec selected above, so hevcConfig is the active union member.
        unsafe {
            let hevc = &mut config.encodeCodecConfig.hevcConfig;
            hevc.idrPeriod = config.gopLength;
            hevc.set_repeatSPSPPS(1); // a decoder can join at any IDR
            // Tag the stream so decoders don't have to guess the colour conversion.
            let vui = &mut hevc.hevcVUIParameters;
            vui.videoSignalTypePresentFlag = 1;
            vui.videoFormat = NV_ENC_VUI_VIDEO_FORMAT_UNSPECIFIED;
            vui.videoFullRangeFlag = 0;
            vui.colourDescriptionPresentFlag = 1;
            vui.colourPrimaries = NV_ENC_VUI_COLOR_PRIMARIES_BT709;
            vui.transferCharacteristics = NV_ENC_VUI_TRANSFER_CHARACTERISTIC_BT709;
            // NVENC also uses this matrix for its own RGB to YUV conversion, so encoder and decoder agree.
            vui.colourMatrix = NV_ENC_VUI_MATRIX_COEFFS_BT709;
        }

        let mut init = NV_ENC_INITIALIZE_PARAMS {
            version: INITIALIZE_PARAMS_VER,
            encodeGUID: CODEC_HEVC,
            presetGUID: PRESET_P1,
            encodeWidth: settings.width,
            encodeHeight: settings.height,
            darWidth: settings.width,
            darHeight: settings.height,
            frameRateNum: settings.fps,
            frameRateDen: 1,
            enablePTD: 1,
            encodeConfig: &mut config,
            tuningInfo: NV_ENC_TUNING_INFO_ULTRA_LOW_LATENCY,
            ..Default::default()
        };
        call!(api, nvEncInitializeEncoder(session, &mut init));

        let mut tex = NV_ENC_INPUT_RESOURCE_OPENGL_TEX {
            texture,
            target: GL_TEXTURE_2D,
        };
        let mut reg = NV_ENC_REGISTER_RESOURCE {
            version: REGISTER_RESOURCE_VER,
            resourceType: NV_ENC_INPUT_RESOURCE_TYPE_OPENGL_TEX,
            width: settings.width,
            height: settings.height,
            pitch: settings.width * 4,
            resourceToRegister: &mut tex as *mut _ as *mut c_void,
            // The staging texture is GL_RGBA8: R,G,B,A in memory, which NVENC calls ABGR.
            bufferFormat: NV_ENC_BUFFER_FORMAT_ABGR,
            bufferUsage: NV_ENC_INPUT_IMAGE,
            ..Default::default()
        };
        call!(api, nvEncRegisterResource(session, &mut reg));
        this.registered = reg.registeredResource;

        let mut bs = NV_ENC_CREATE_BITSTREAM_BUFFER {
            version: CREATE_BITSTREAM_BUFFER_VER,
            ..Default::default()
        };
        call!(api, nvEncCreateBitstreamBuffer(session, &mut bs));
        this.bitstream = bs.bitstreamBuffer;

        Ok(this)
    }

    /// Encode the texture's current contents; `sink` receives the Annex-B bitstream for this frame.
    pub fn encode(
        &mut self,
        timestamp: u64,
        sink: impl FnOnce(&[u8]) -> anyhow::Result<()>,
    ) -> anyhow::Result<()> {
        let mut map = NV_ENC_MAP_INPUT_RESOURCE {
            version: MAP_INPUT_RESOURCE_VER,
            registeredResource: self.registered,
            ..Default::default()
        };
        call!(self.api, nvEncMapInputResource(self.session, &mut map));

        let mut pic = NV_ENC_PIC_PARAMS {
            version: PIC_PARAMS_VER,
            inputWidth: self.settings.width,
            inputHeight: self.settings.height,
            inputPitch: self.settings.width * 4,
            frameIdx: self.frame_idx,
            inputTimeStamp: timestamp,
            inputBuffer: map.mappedResource,
            outputBitstream: self.bitstream,
            bufferFmt: map.mappedBufferFmt,
            pictureStruct: NV_ENC_PIC_STRUCT_FRAME,
            ..Default::default()
        };
        let encoded = (|| {
            call!(self.api, nvEncEncodePicture(self.session, &mut pic));
            let mut lock = NV_ENC_LOCK_BITSTREAM {
                version: LOCK_BITSTREAM_VER,
                outputBitstream: self.bitstream,
                ..Default::default()
            };
            call!(self.api, nvEncLockBitstream(self.session, &mut lock));
            // SAFETY: NVENC guarantees the locked pointer is valid for bitstreamSizeInBytes until unlock.
            let data = unsafe {
                std::slice::from_raw_parts(
                    lock.bitstreamBufferPtr as *const u8,
                    lock.bitstreamSizeInBytes as usize,
                )
            };
            let result = sink(data);
            call!(self.api, nvEncUnlockBitstream(self.session, self.bitstream));
            result
        })();
        call!(
            self.api,
            nvEncUnmapInputResource(self.session, map.mappedResource)
        );
        self.frame_idx += 1;
        encoded
    }
}

impl Drop for Encoder {
    fn drop(&mut self) {
        // SAFETY: handles were created by this session and are released exactly once, in reverse order.
        unsafe {
            if let (Some(f), false) = (
                self.api.nvEncDestroyBitstreamBuffer,
                self.bitstream.is_null(),
            ) {
                f(self.session, self.bitstream);
            }
            if let (Some(f), false) = (self.api.nvEncUnregisterResource, self.registered.is_null())
            {
                f(self.session, self.registered);
            }
            if let Some(f) = self.api.nvEncDestroyEncoder {
                f(self.session);
            }
        }
    }
}
