//! Minimal, zero-bloat NumPy `.npz` / `.npy` loader supporting `f32`, `i8`, and `<U*` string arrays.

use std::collections::HashMap;
use std::fs::File;
use std::io::{self, Read};
use std::path::Path;
use zip::ZipArchive;

#[derive(Debug, Clone)]
pub enum NpyData {
    F32(Vec<f32>),
    I8(Vec<i8>),
    Str(Vec<String>),
}

#[derive(Debug, Clone)]
pub struct NpyArray {
    pub shape: Vec<usize>,
    pub data: NpyData,
}

impl NpyArray {
    pub fn as_f32(&self) -> io::Result<&[f32]> {
        match &self.data {
            NpyData::F32(v) => Ok(v),
            _ => Err(io::Error::new(io::ErrorKind::InvalidData, "expected f32 array")),
        }
    }

    pub fn as_i8(&self) -> io::Result<&[i8]> {
        match &self.data {
            NpyData::I8(v) => Ok(v),
            _ => Err(io::Error::new(io::ErrorKind::InvalidData, "expected i8 array")),
        }
    }

    pub fn as_str(&self) -> io::Result<&[String]> {
        match &self.data {
            NpyData::Str(v) => Ok(v),
            _ => Err(io::Error::new(io::ErrorKind::InvalidData, "expected string array")),
        }
    }
}

pub fn load_npz(path: &Path) -> io::Result<HashMap<String, NpyArray>> {
    let file = File::open(path)?;
    let mut archive = ZipArchive::new(file)
        .map_err(|e| io::Error::new(io::ErrorKind::InvalidData, e.to_string()))?;
    let mut out = HashMap::new();
    for i in 0..archive.len() {
        let mut entry = archive
            .by_index(i)
            .map_err(|e| io::Error::new(io::ErrorKind::InvalidData, e.to_string()))?;
        let name = entry.name().to_string();
        if !name.ends_with(".npy") {
            continue;
        }
        let key = name.trim_end_matches(".npy").to_string();
        let mut buf = Vec::with_capacity(entry.size() as usize);
        entry.read_to_end(&mut buf)?;
        let arr = parse_npy(&buf)?;
        out.insert(key, arr);
    }
    Ok(out)
}

fn parse_npy(buf: &[u8]) -> io::Result<NpyArray> {
    if buf.len() < 10 || &buf[0..6] != b"\x93NUMPY" {
        return Err(io::Error::new(io::ErrorKind::InvalidData, "invalid npy magic"));
    }
    let major = buf[6];
    let (header_len, header_start) = if major == 1 {
        let len = u16::from_le_bytes([buf[8], buf[9]]) as usize;
        (len, 10)
    } else {
        if buf.len() < 12 {
            return Err(io::Error::new(io::ErrorKind::InvalidData, "truncated npy header"));
        }
        let len = u32::from_le_bytes([buf[8], buf[9], buf[10], buf[11]]) as usize;
        (len, 12)
    };
    let data_start = header_start + header_len;
    if buf.len() < data_start {
        return Err(io::Error::new(io::ErrorKind::InvalidData, "truncated npy body"));
    }
    let header = std::str::from_utf8(&buf[header_start..data_start])
        .map_err(|e| io::Error::new(io::ErrorKind::InvalidData, e.to_string()))?;

    let descr = extract_descr(header)?;
    let shape = extract_shape(header)?;
    let numel: usize = shape.iter().product::<usize>().max(1);
    let raw = &buf[data_start..];

    let data = if descr == "<f4" || descr == "f4" {
        if raw.len() < numel * 4 {
            return Err(io::Error::new(io::ErrorKind::InvalidData, "truncated f32 data"));
        }
        let mut v = Vec::with_capacity(numel);
        for chunk in raw[..numel * 4].chunks_exact(4) {
            v.push(f32::from_le_bytes([chunk[0], chunk[1], chunk[2], chunk[3]]));
        }
        NpyData::F32(v)
    } else if descr == "<f8" || descr == "f8" {
        if raw.len() < numel * 8 {
            return Err(io::Error::new(io::ErrorKind::InvalidData, "truncated f64 data"));
        }
        let mut v = Vec::with_capacity(numel);
        for chunk in raw[..numel * 8].chunks_exact(8) {
            v.push(f64::from_le_bytes([
                chunk[0], chunk[1], chunk[2], chunk[3], chunk[4], chunk[5], chunk[6], chunk[7],
            ]) as f32);
        }
        NpyData::F32(v)
    } else if descr == "|i1" || descr == "i1" {
        if raw.len() < numel {
            return Err(io::Error::new(io::ErrorKind::InvalidData, "truncated i8 data"));
        }
        let v = raw[..numel].iter().map(|&b| b as i8).collect();
        NpyData::I8(v)
    } else if let Some(rest) = descr.strip_prefix("<U").or_else(|| descr.strip_prefix("U")) {
        let width: usize = rest
            .parse()
            .map_err(|_| io::Error::new(io::ErrorKind::InvalidData, format!("bad U dtype: {descr}")))?;
        let stride = width * 4;
        if raw.len() < numel * stride {
            return Err(io::Error::new(io::ErrorKind::InvalidData, "truncated unicode data"));
        }
        let mut v = Vec::with_capacity(numel);
        for elem in raw[..numel * stride].chunks_exact(stride) {
            let mut s = String::with_capacity(width);
            for cp_bytes in elem.chunks_exact(4) {
                let cp = u32::from_le_bytes([cp_bytes[0], cp_bytes[1], cp_bytes[2], cp_bytes[3]]);
                if cp == 0 {
                    break;
                }
                if let Some(ch) = char::from_u32(cp) {
                    s.push(ch);
                }
            }
            v.push(s);
        }
        NpyData::Str(v)
    } else {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            format!("unsupported npy dtype: {descr}"),
        ));
    };

    Ok(NpyArray { shape, data })
}

fn extract_descr(header: &str) -> io::Result<String> {
    let key_pos = header
        .find("'descr'")
        .or_else(|| header.find("\"descr\""))
        .ok_or_else(|| io::Error::new(io::ErrorKind::InvalidData, "missing descr"))?;
    let after_colon = &header[key_pos + 7..];
    let colon = after_colon
        .find(':')
        .ok_or_else(|| io::Error::new(io::ErrorKind::InvalidData, "missing descr colon"))?;
    let rest = after_colon[colon + 1..].trim_start();
    let quote = rest.chars().next().unwrap_or('\'');
    let inner = &rest[1..];
    let end = inner
        .find(quote)
        .ok_or_else(|| io::Error::new(io::ErrorKind::InvalidData, "unterminated descr"))?;
    Ok(inner[..end].to_string())
}

fn extract_shape(header: &str) -> io::Result<Vec<usize>> {
    let key_pos = header
        .find("'shape'")
        .or_else(|| header.find("\"shape\""))
        .ok_or_else(|| io::Error::new(io::ErrorKind::InvalidData, "missing shape"))?;
    let rest = &header[key_pos + 7..];
    let lparen = rest
        .find('(')
        .ok_or_else(|| io::Error::new(io::ErrorKind::InvalidData, "missing shape ("))?;
    let rparen = rest[lparen + 1..]
        .find(')')
        .ok_or_else(|| io::Error::new(io::ErrorKind::InvalidData, "missing shape )"))?;
    let inside = &rest[lparen + 1..lparen + 1 + rparen];
    let mut dims = Vec::new();
    for part in inside.split(',') {
        let p = part.trim();
        if p.is_empty() {
            continue;
        }
        dims.push(
            p.parse::<usize>()
                .map_err(|_| io::Error::new(io::ErrorKind::InvalidData, format!("bad dim: {p}")))?,
        );
    }
    Ok(dims)
}
