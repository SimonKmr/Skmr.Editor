# Codex
Video codecs in Rust, without other libraries: H.264 (AVC), H.265 (HEVC), VP8 and VP9. The editor reads all videos with them, and records the webcam with VP8.

| Crate | Content |
|---|---|
| `common` | `Frame`, and the traits `Decoder` and `Encoder` |
| `h264` | H.264, only the decoder |
| `hevc` | H.265 |
| `vp8` | VP8 |
| `vp9` | VP9 |
| `library` | All decoders, and the encoder of VP8, as `codex.dll` for other languages |

```
cargo test --release
```

Tests with whole videos are in `tests/Codex`, tests of internal functions are next to them in the source. Visual Studio shows the files with `Codex.csproj`, which does not build anything.

The editor uses `Skmr.Editor.Engine/Dlls/codex.dll`. After a change it has to be created again, on Windows or on Linux with MinGW:

```
cargo build --profile library -p codex-library --target x86_64-pc-windows-gnu
```
