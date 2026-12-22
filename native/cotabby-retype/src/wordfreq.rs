//! Fast, compact binary wordfreq table (`models/wordfreq_{en,he}.bin`).
//!
//! Uses ~20 MB RAM total (vs ~250 MB in Python) and loads in ~25ms with O(1) Zipf lookups.

use flate2::read::GzDecoder;
use rustc_hash::FxHashMap;
use std::fs;
use std::io::{self, Read};
use std::path::Path;

use crate::keyboard_align::modern_en_supplement;

const MAGIC: &[u8; 4] = b"RTWF";

pub struct WordFreqTable {
    pub lang: &'static str,
    /// Words in descending frequency order (for O(1) `top_n` slicing).
    pub words: Vec<(String, f32)>,
    /// Exact Zipf frequency lookup table.
    pub map: FxHashMap<String, f32>,
}

impl WordFreqTable {
    pub fn load(path: &Path, lang: &'static str) -> io::Result<Self> {
        let gz_path = path.with_extension("bin.gz");
        let data = if path.extension().and_then(|e| e.to_str()) == Some("gz") {
            let f = fs::File::open(path)?;
            let mut dec = GzDecoder::new(f);
            let mut buf = Vec::new();
            dec.read_to_end(&mut buf)?;
            buf
        } else if path.is_file() {
            fs::read(path)?
        } else if gz_path.is_file() {
            let f = fs::File::open(&gz_path)?;
            let mut dec = GzDecoder::new(f);
            let mut buf = Vec::new();
            dec.read_to_end(&mut buf)?;
            buf
        } else {
            return Err(io::Error::new(
                io::ErrorKind::NotFound,
                format!("wordfreq binary not found: {}", path.display()),
            ));
        };
        if data.len() < 12 || &data[0..4] != MAGIC {
            return Err(io::Error::new(
                io::ErrorKind::InvalidData,
                format!("invalid wordfreq binary: {}", path.display()),
            ));
        }
        let _ver = u32::from_le_bytes([data[4], data[5], data[6], data[7]]);
        let count = u32::from_le_bytes([data[8], data[9], data[10], data[11]]) as usize;

        let mut words = Vec::with_capacity(count);
        let mut map = FxHashMap::with_capacity_and_hasher(count, Default::default());
        let mut off = 12usize;
        for _ in 0..count {
            if off + 4 > data.len() {
                break;
            }
            let z_u16 = u16::from_le_bytes([data[off], data[off + 1]]);
            let wlen = u16::from_le_bytes([data[off + 2], data[off + 3]]) as usize;
            off += 4;
            if off + wlen > data.len() {
                break;
            }
            if let Ok(w) = std::str::from_utf8(&data[off..off + wlen]) {
                let z = (z_u16 as f32) / 1000.0;
                let s = w.to_string();
                map.insert(s.clone(), z);
                words.push((s, z));
            }
            off += wlen;
        }
        Ok(Self { lang, words, map })
    }

    #[inline]
    pub fn zipf(&self, word: &str) -> f32 {
        let lower;
        let key = if word.bytes().any(|b| b.is_ascii_uppercase()) {
            lower = word.to_ascii_lowercase();
            lower.as_str()
        } else {
            word
        };
        let z = self.map.get(key).copied().unwrap_or(0.0);
        if self.lang == "en" {
            let sup = modern_en_supplement(key);
            if sup > z {
                return sup;
            }
        }
        z
    }

    #[inline]
    pub fn raw_zipf(&self, word: &str) -> f32 {
        self.map.get(word).copied().unwrap_or(0.0)
    }
}
