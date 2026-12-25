# Codex
Video codecs in Rust, without other libraries: H.264 (AVC), H.265 (HEVC), VP8 and VP9. They are made for the videos of phones, which the editor can not read otherwise.

| Crate | Content |
|---|---|
| `common` | `Frame`, and the traits `Decoder` and `Encoder` |
| `h264` | H.264, only the decoder |
| `hevc` | H.265 |
| `vp8` | VP8 |
| `vp9` | VP9 |
| `library` | All decoders as `codex.dll` for other languages |

```
cargo test --release
```

The editor uses `src/Skmr.Editor.Engine/Dlls/codex.dll`. After a change it has to be created again, on Windows or on Linux with MinGW:

```
cargo build --profile library -p codex-library --target x86_64-pc-windows-gnu
```
