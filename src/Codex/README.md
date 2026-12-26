# Codex
Video codecs in Rust, without other libraries: H.264 (AVC), H.265 (HEVC), VP8 and VP9. The editor reads all videos with them, and records the webcam with VP8.

| Crate | Content |
|---|---|
| `common` | `Frame`, and the traits `Decoder` and `Encoder` |
| `h264` | H.264, only the decoder |
| `hevc` | H.265 |
| `vp8` | VP8 |
| `vp9` | VP9 |
| `library` | All decoders, and the encoder of VP8, as a library for other languages |

```
cargo test --release
```

Tests with whole videos are in `tests/Codex`, tests of internal functions are next to them in the source. Visual Studio shows the files with `Codex.csproj`, which does not build anything.

The editor uses `codex.dll`, `codex.so` (Linux) and `codex.dylib` (macOS) in `Skmr.Editor.Engine/Dlls`. After a change all of them have to be created again. The first one on Windows or on Linux with MinGW, the others on any system with [cargo-zigbuild](https://github.com/rust-cross/cargo-zigbuild):

```
cargo build --profile library -p codex-library --target x86_64-pc-windows-gnu
cargo zigbuild --profile library -p codex-library --target x86_64-unknown-linux-gnu.2.17
MACOSX_DEPLOYMENT_TARGET=11.0 cargo zigbuild --profile library -p codex-library --target universal2-apple-darwin
```
