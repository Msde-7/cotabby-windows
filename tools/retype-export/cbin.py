"""Writer for the compact CBin resource format read by Cotabby.Core.

Layout (all integers little-endian):

    magic          4 bytes  b"CBIN"
    version        uint32   1
    sectionCount   uint32
    section table  sectionCount entries, each:
        nameLen    uint16
        name       nameLen bytes, UTF-8
        dtype      uint8    see DTYPES
        rank       uint8    0..4
        dims       uint32[rank]
        offset     uint64   byte offset of the section data from file start
        byteLength uint64   byte length of the section data
    data           each section padded to an 8-byte boundary

Tensor sections store C-order (row-major) little-endian elements. String-table
sections (dtype 8) store a uint32 string count followed by count entries of
(uint32 byteLength, UTF-8 bytes) and carry dims [count].
"""

from __future__ import annotations

import gzip
import io
import struct
from typing import Iterable, Sequence

import numpy as np

MAGIC = b"CBIN"
VERSION = 1

DTYPE_FLOAT32 = 1
DTYPE_FLOAT64 = 2
DTYPE_INT32 = 3
DTYPE_INT8 = 4
DTYPE_UINT8 = 5
DTYPE_UINT32 = 6
DTYPE_STRING_TABLE = 8


class Section:
    def __init__(self, name: str, dtype: int, dims: Sequence[int], payload: bytes) -> None:
        self.name = name
        self.dtype = dtype
        self.dims = tuple(int(d) for d in dims)
        self.payload = payload


def float32_section(name: str, array: np.ndarray) -> Section:
    a = np.ascontiguousarray(array, dtype="<f4")
    return Section(name, DTYPE_FLOAT32, a.shape, a.tobytes())


def float64_section(name: str, array: np.ndarray) -> Section:
    a = np.ascontiguousarray(array, dtype="<f8")
    return Section(name, DTYPE_FLOAT64, a.shape, a.tobytes())


def int32_section(name: str, array: np.ndarray) -> Section:
    a = np.ascontiguousarray(array, dtype="<i4")
    return Section(name, DTYPE_INT32, a.shape, a.tobytes())


def uint32_section(name: str, array: np.ndarray) -> Section:
    a = np.ascontiguousarray(array, dtype="<u4")
    return Section(name, DTYPE_UINT32, a.shape, a.tobytes())


def int8_section(name: str, array: np.ndarray) -> Section:
    a = np.ascontiguousarray(array, dtype=np.int8)
    return Section(name, DTYPE_INT8, a.shape, a.tobytes())


def string_table_section(name: str, strings: Iterable[str]) -> Section:
    items = list(strings)
    out = io.BytesIO()
    out.write(struct.pack("<I", len(items)))
    for s in items:
        data = s.encode("utf-8")
        out.write(struct.pack("<I", len(data)))
        out.write(data)
    return Section(name, DTYPE_STRING_TABLE, (len(items),), out.getvalue())


def write_cbin(path: str, sections: Sequence[Section], gzip_output: bool = False) -> None:
    names = set()
    for section in sections:
        if section.name in names:
            raise ValueError(f"duplicate section {section.name!r}")
        names.add(section.name)
        if not 0 <= section.dtype <= 8 or section.dtype == 7:
            raise ValueError(f"unsupported dtype {section.dtype}")
        if not 0 <= len(section.dims) <= 4:
            raise ValueError("rank out of range")

    header = bytearray()
    header += MAGIC
    header += struct.pack("<II", VERSION, len(sections))
    # Section table size depends on variable name lengths, so build payload first
    # and compute offsets after the table size is known.
    table_entries = []
    for section in sections:
        name = section.name.encode("utf-8")
        if len(name) > 0xFFFF:
            raise ValueError("section name too long")
        table_entries.append((name, section))
    table_size = sum(2 + len(name) + 1 + 1 + 4 * len(s.dims) + 8 + 8 for name, s in table_entries)
    data_start = 12 + table_size  # 4-byte magic + uint32 version + uint32 sectionCount
    data_start = (data_start + 7) & ~7

    offset = data_start
    entries = bytearray()
    payload = bytearray()
    for name, section in table_entries:
        if offset % 8 != 0:
            pad = 8 - (offset % 8)
            payload += b"\0" * pad
            offset += pad
        entries += struct.pack("<H", len(name))
        entries += name
        entries += struct.pack("<BB", section.dtype, len(section.dims))
        for dim in section.dims:
            entries += struct.pack("<I", dim)
        entries += struct.pack("<QQ", offset, len(section.payload))
        payload += section.payload
        offset += len(section.payload)

    header += entries
    # Pad between header and first payload to data_start.
    if len(header) > data_start:
        raise AssertionError("section table overlapped data")
    header += b"\0" * (data_start - len(header))
    blob = bytes(header) + bytes(payload)

    if gzip_output:
        # mtime=0 keeps the generated resource byte-for-byte reproducible.
        with open(path, "wb") as raw:
            with gzip.GzipFile(filename="", mode="wb", fileobj=raw, compresslevel=9, mtime=0) as gz:
                gz.write(blob)
    else:
        with open(path, "wb") as f:
            f.write(blob)
