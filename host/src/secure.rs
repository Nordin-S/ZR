//! Pairing and encryption for every connection (proto/wire.md, Security): once zr-host listens beyond USB, window
//! contents and input injection must not be open to whatever else is on the network.
//!
//! The headset and the host share a 32-byte key, made once by the host and pushed to the headset over USB (adb).
//! Each connection starts with a nonce from each side; per-direction keys are derived from the shared key and both
//! nonces (HKDF-SHA256), so no two connections share keys and nothing recorded can be replayed. After that every
//! write is one record: `u32 length`, then AES-256-GCM ciphertext and tag, its nonce a per-direction counter. A peer
//! without the key fails on its first record, before the host acts on anything.

use std::io::{self, Read, Write};
use std::net::{Shutdown, TcpStream};
use std::path::PathBuf;
use std::sync::{Arc, Mutex};
use std::time::Duration;

use aes_gcm::aead::{Aead, KeyInit};
use aes_gcm::{Aes256Gcm, Nonce};
use anyhow::Context;
use hkdf::Hkdf;
use sha2::Sha256;

pub type Key = [u8; 32];
const NONCE: usize = 16;
const TAG: usize = 16;
/// Largest record the host takes from the headset: everything it sends is short (wire.rs, MAX_INCOMING).
const MAX_FROM_HEADSET: usize = 64 * 1024;
/// Largest record a client takes from the host: one encoded frame.
#[cfg(test)]
const MAX_FROM_HOST: usize = 64 * 1024 * 1024;
/// How long a peer gets to send its nonce: one that connects and says nothing mustn't hold a thread.
const HANDSHAKE_TIMEOUT: Duration = Duration::from_secs(5);

/// The pairing key, made on first use: `~/.local/state/zr/pair.key`, 64 hex digits, readable by the user only.
pub fn key() -> anyhow::Result<Key> {
    let path = key_path()?;
    if let Ok(text) = std::fs::read_to_string(&path) {
        return parse_key(text.trim())
            .with_context(|| format!("{}: not a pairing key", path.display()));
    }
    let mut key = [0u8; 32];
    getrandom::fill(&mut key).map_err(|e| anyhow::anyhow!("no randomness: {e}"))?;
    std::fs::create_dir_all(path.parent().unwrap())?;
    use std::os::unix::fs::OpenOptionsExt;
    let mut file = std::fs::OpenOptions::new()
        .write(true)
        .create_new(true)
        .mode(0o600)
        .open(&path)
        .with_context(|| format!("creating {}", path.display()))?;
    writeln!(file, "{}", hex(&key))?;
    println!(
        "made a new pairing key: {} (push it to the headset: ./dev.sh pair)",
        path.display()
    );
    Ok(key)
}

pub fn key_path() -> anyhow::Result<PathBuf> {
    let state = match std::env::var_os("XDG_STATE_HOME") {
        Some(dir) if !dir.is_empty() => PathBuf::from(dir),
        _ => {
            PathBuf::from(std::env::var_os("HOME").context("HOME is not set")?).join(".local/state")
        }
    };
    Ok(state.join("zr/pair.key"))
}

fn parse_key(text: &str) -> Option<Key> {
    if text.len() != 64 {
        return None;
    }
    let mut key = [0u8; 32];
    for (i, b) in key.iter_mut().enumerate() {
        *b = u8::from_str_radix(text.get(2 * i..2 * i + 2)?, 16).ok()?;
    }
    Some(key)
}

fn hex(bytes: &[u8]) -> String {
    bytes.iter().map(|b| format!("{b:02x}")).collect()
}

/// An encrypted connection. Clones share the socket and each direction's state, like `TcpStream::try_clone`, so
/// one thread can read while others write; writes are serialized, so records go out whole and in counter order.
pub struct Stream {
    sock: TcpStream,
    recv: Arc<Mutex<Recv>>,
    send: Arc<Mutex<Send>>,
    max_in: usize,
}

struct Recv {
    cipher: Aes256Gcm,
    counter: u64,
    plain: Vec<u8>,
    at: usize,
}

struct Send {
    cipher: Aes256Gcm,
    counter: u64,
}

/// The host's side of a new connection.
pub fn accept(sock: TcpStream, key: &Key) -> anyhow::Result<Stream> {
    handshake(sock, key, false, MAX_FROM_HEADSET)
}

/// The headset's side, for tests that play it.
#[cfg(test)]
pub fn connect(sock: TcpStream, key: &Key) -> anyhow::Result<Stream> {
    handshake(sock, key, true, MAX_FROM_HOST)
}

fn handshake(
    mut sock: TcpStream,
    key: &Key,
    client: bool,
    max_in: usize,
) -> anyhow::Result<Stream> {
    let mut mine = [0u8; NONCE];
    getrandom::fill(&mut mine).map_err(|e| anyhow::anyhow!("no randomness: {e}"))?;
    let mut theirs = [0u8; NONCE];
    sock.set_read_timeout(Some(HANDSHAKE_TIMEOUT))?;
    // The client speaks first; the host answers only once it has the client's nonce.
    if client {
        sock.write_all(&mine)?;
        sock.read_exact(&mut theirs)
            .context("no answer to the handshake")?;
    } else {
        sock.read_exact(&mut theirs).context("no handshake")?;
        sock.write_all(&mine)?;
    }
    sock.set_read_timeout(None)?;
    let (client_nonce, host_nonce) = if client {
        (mine, theirs)
    } else {
        (theirs, mine)
    };
    let mut salt = [0u8; 2 * NONCE];
    salt[..NONCE].copy_from_slice(&client_nonce);
    salt[NONCE..].copy_from_slice(&host_nonce);
    let hkdf = Hkdf::<Sha256>::new(Some(&salt), key);
    let derive = |info: &[u8]| -> anyhow::Result<Aes256Gcm> {
        let mut k = [0u8; 32];
        hkdf.expand(info, &mut k)
            .map_err(|_| anyhow::anyhow!("HKDF"))?;
        Ok(Aes256Gcm::new(&k.into()))
    };
    let (to_host, to_client) = (
        derive(b"zr headset to host")?,
        derive(b"zr host to headset")?,
    );
    let (send, recv) = if client {
        (to_host, to_client)
    } else {
        (to_client, to_host)
    };
    Ok(Stream {
        sock,
        recv: Arc::new(Mutex::new(Recv {
            cipher: recv,
            counter: 0,
            plain: Vec::new(),
            at: 0,
        })),
        send: Arc::new(Mutex::new(Send {
            cipher: send,
            counter: 0,
        })),
        max_in,
    })
}

fn nonce(counter: u64) -> Nonce<aes_gcm::aead::consts::U12> {
    let mut n = [0u8; 12];
    n[4..].copy_from_slice(&counter.to_le_bytes());
    n.into()
}

impl Stream {
    pub fn try_clone(&self) -> io::Result<Self> {
        Ok(Self {
            sock: self.sock.try_clone()?,
            recv: self.recv.clone(),
            send: self.send.clone(),
            max_in: self.max_in,
        })
    }

    pub fn shutdown(&self, how: Shutdown) -> io::Result<()> {
        self.sock.shutdown(how)
    }
}

fn invalid(what: &str) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, what.to_string())
}

impl Read for Stream {
    fn read(&mut self, out: &mut [u8]) -> io::Result<usize> {
        let mut r = self.recv.lock().unwrap();
        if r.at == r.plain.len() {
            let mut len = [0u8; 4];
            (&self.sock).read_exact(&mut len)?;
            let len = u32::from_le_bytes(len) as usize;
            if !(TAG..=self.max_in + TAG).contains(&len) {
                return Err(invalid("bad record length"));
            }
            let mut sealed = vec![0u8; len];
            (&self.sock).read_exact(&mut sealed)?;
            let n = nonce(r.counter);
            // A wrong key fails here, on the first record: the peer isn't paired.
            r.plain = r
                .cipher
                .decrypt(&n, sealed.as_slice())
                .map_err(|_| invalid("record doesn't decrypt (not paired with this host?)"))?;
            r.counter += 1;
            r.at = 0;
        }
        let n = out.len().min(r.plain.len() - r.at);
        out[..n].copy_from_slice(&r.plain[r.at..r.at + n]);
        r.at += n;
        Ok(n)
    }
}

impl Write for Stream {
    /// The whole buffer as one record: a `Message` is one write.
    fn write(&mut self, buf: &[u8]) -> io::Result<usize> {
        let mut s = self.send.lock().unwrap();
        let n = nonce(s.counter);
        let sealed = s
            .cipher
            .encrypt(&n, buf)
            .map_err(|_| invalid("encryption failed"))?;
        s.counter += 1;
        let mut record = Vec::with_capacity(4 + sealed.len());
        record.extend_from_slice(&(sealed.len() as u32).to_le_bytes());
        record.extend_from_slice(&sealed);
        // Under the lock, so records from different threads never interleave.
        (&self.sock).write_all(&record)?;
        Ok(buf.len())
    }

    fn flush(&mut self) -> io::Result<()> {
        (&self.sock).flush()
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::net::TcpListener;

    fn pair(host_key: Key, headset_key: Key) -> (Stream, anyhow::Result<Stream>) {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let addr = listener.local_addr().unwrap();
        let client =
            std::thread::spawn(move || connect(TcpStream::connect(addr).unwrap(), &headset_key));
        let (sock, _) = listener.accept().unwrap();
        let host = accept(sock, &host_key).unwrap();
        (host, client.join().unwrap())
    }

    #[test]
    fn messages_cross_both_ways_and_whole() {
        let (mut host, headset) = pair([7; 32], [7; 32]);
        let mut headset = headset.unwrap();
        let mut reader = headset.try_clone().unwrap();
        headset.write_all(b"hello host").unwrap();
        let mut got = [0u8; 10];
        host.read_exact(&mut got).unwrap();
        assert_eq!(&got, b"hello host");
        host.write_all(&[1, 2, 3]).unwrap();
        host.write_all(&[4, 5]).unwrap();
        let mut got = [0u8; 5];
        reader.read_exact(&mut got).unwrap();
        assert_eq!(got, [1, 2, 3, 4, 5], "records read as one byte stream");
    }

    #[test]
    fn a_peer_without_the_key_gets_nowhere() {
        let (mut host, headset) = pair([7; 32], [8; 32]);
        headset.unwrap().write_all(b"LIST").unwrap();
        let mut got = [0u8; 4];
        let err = host.read_exact(&mut got).unwrap_err();
        assert_eq!(err.kind(), io::ErrorKind::InvalidData);
    }

    #[test]
    fn keys_round_trip_as_hex() {
        let key: Key = std::array::from_fn(|i| i as u8 * 7);
        assert_eq!(parse_key(&hex(&key)), Some(key));
        assert_eq!(parse_key("zz"), None);
    }
}
