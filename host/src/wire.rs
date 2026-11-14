//! Wire protocol (spec: `proto/wire.md`).

use std::io::{Read, Write};

use anyhow::bail;

/// Sent in HELLO, LIST and OPEN; each side refuses versions it doesn't know.
pub const VERSION: u16 = 16;

pub const HELLO: u8 = 1;
pub const VIDEO: u8 = 2;
pub const PING: u8 = 3;
pub const PONG: u8 = 4;
pub const READY: u8 = 5;
pub const REPORT: u8 = 6;
pub const POINTER: u8 = 7;
pub const SCROLL: u8 = 8;
pub const LIST: u8 = 9;
pub const OPEN: u8 = 10;
pub const WINDOW: u8 = 11;
pub const RESIZE: u8 = 12;
pub const PLACE: u8 = 13;
pub const PLACED: u8 = 14;
pub const SHOW: u8 = 15;
pub const APPS: u8 = 16;
pub const LAUNCH: u8 = 17;
pub const STATUS: u8 = 18;
pub const ACTION: u8 = 19;
pub const AI: u8 = 20;
pub const VIEW: u8 = 21;
pub const TEXT: u8 = 22;
pub const KEY: u8 = 23;
pub const COMPANION: u8 = 24;
pub const COMPANION_EVENT: u8 = 25;
pub const VOICE: u8 = 26;
pub const HEAR: u8 = 27;

/// WINDOW states.
pub const CLOSED: u8 = 0;
pub const LISTED: u8 = 1;
pub const SHOWN: u8 = 2;

/// Largest message we accept from the headset; everything it sends is short (the longest a VIEW, 40 bytes per
/// panel, which this fits for ~100 panels), so anything bigger is a broken stream.
const MAX_INCOMING: usize = 4096;
/// Longest string sent; window titles beyond this are of no use on a panel.
const MAX_STR: usize = 512;

/// Build a message in one buffer so it goes out in a single write.
pub struct Message(Vec<u8>);

impl Message {
    pub fn new(kind: u8) -> Self {
        Self(vec![0, 0, 0, 0, kind])
    }

    pub fn u8(mut self, v: u8) -> Self {
        self.0.push(v);
        self
    }

    /// u16 byte length, then UTF-8. Long titles are cut on a character boundary.
    pub fn str(self, v: &str) -> Self {
        self.cut(v, MAX_STR)
    }

    /// A `str` cut only where the u16 length must: a status module's whole state.
    pub fn text(self, v: &str) -> Self {
        self.cut(v, u16::MAX as usize)
    }

    fn cut(mut self, v: &str, max: usize) -> Self {
        let mut end = v.len().min(max);
        while !v.is_char_boundary(end) {
            end -= 1;
        }
        self = self.u16(end as u16);
        self.0.extend_from_slice(&v.as_bytes()[..end]);
        self
    }

    pub fn u16(mut self, v: u16) -> Self {
        self.0.extend_from_slice(&v.to_le_bytes());
        self
    }

    pub fn u32(mut self, v: u32) -> Self {
        self.0.extend_from_slice(&v.to_le_bytes());
        self
    }

    pub fn f32(mut self, v: f32) -> Self {
        self.0.extend_from_slice(&v.to_le_bytes());
        self
    }

    pub fn u64(mut self, v: u64) -> Self {
        self.0.extend_from_slice(&v.to_le_bytes());
        self
    }

    pub fn bytes(mut self, v: &[u8]) -> Self {
        self.0.extend_from_slice(v);
        self
    }

    pub fn send(mut self, out: &mut impl Write) -> std::io::Result<()> {
        let len = (self.0.len() - 4) as u32;
        self.0[..4].copy_from_slice(&len.to_le_bytes());
        out.write_all(&self.0)
    }
}

/// Read one message: (type, payload).
pub fn read(input: &mut impl Read) -> anyhow::Result<(u8, Vec<u8>)> {
    let mut len = [0u8; 4];
    input.read_exact(&mut len)?;
    let len = u32::from_le_bytes(len) as usize;
    if len == 0 || len > MAX_INCOMING {
        bail!("bad message length {len}");
    }
    let mut buf = vec![0u8; len];
    input.read_exact(&mut buf)?;
    let kind = buf.remove(0);
    Ok((kind, buf))
}

/// Cursor over a payload; reading past the end is a protocol error.
pub struct Fields<'a>(&'a [u8]);

impl<'a> Fields<'a> {
    pub fn new(payload: &'a [u8]) -> Self {
        Self(payload)
    }

    fn take<const N: usize>(&mut self) -> anyhow::Result<[u8; N]> {
        if self.0.len() < N {
            bail!("message too short");
        }
        let (head, rest) = self.0.split_at(N);
        self.0 = rest;
        Ok(head.try_into().unwrap())
    }

    pub fn u8(&mut self) -> anyhow::Result<u8> {
        Ok(u8::from_le_bytes(self.take()?))
    }

    pub fn u16(&mut self) -> anyhow::Result<u16> {
        Ok(u16::from_le_bytes(self.take()?))
    }

    pub fn i16(&mut self) -> anyhow::Result<i16> {
        Ok(i16::from_le_bytes(self.take()?))
    }

    pub fn f32(&mut self) -> anyhow::Result<f32> {
        Ok(f32::from_le_bytes(self.take()?))
    }

    pub fn u32(&mut self) -> anyhow::Result<u32> {
        Ok(u32::from_le_bytes(self.take()?))
    }

    pub fn u64(&mut self) -> anyhow::Result<u64> {
        Ok(u64::from_le_bytes(self.take()?))
    }

    pub fn str(&mut self) -> anyhow::Result<String> {
        let n = self.u16()? as usize;
        if self.0.len() < n {
            bail!("message too short");
        }
        let (head, rest) = self.0.split_at(n);
        self.0 = rest;
        Ok(std::str::from_utf8(head)?.to_string())
    }
}
