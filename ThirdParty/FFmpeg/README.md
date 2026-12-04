# FFmpeg (studio intro)

The studio intro (`KotH.Game/Rendering/StudioIntro.cs`) plays `AstroSphere.mp4` through **Stride.Video 4.4.1**, whose
NuGet package brings FFmpeg **7.1.2** as shared libraries (`runtimes/{linux-x64,win-x64}/native`: avcodec 61,
avformat 61, avutil 59, swscale 8, swresample 5, avfilter 10, avdevice 61). The publish copies them next to the
executable. Stride builds them in `.github/workflows/dep-ffmpeg.yml` with only decoders, demuxers and the `file`
protocol (no network, no GPL parts): **LGPL 2.1 or later** (`avutil_license()`). They stay separate, replaceable
libraries; the source is FFmpeg 7.1.2 from ffmpeg.org with that workflow's configure line.

The asset compiler needs an `ffmpeg` program in `PATH` (box `aot`: `sudo dnf install ffmpeg-free`); it only reads
the mp4, which `Tools/intro/build.sh` already encodes as H.264 at its size, so nothing is encoded again.

NuGet checks the package against its SHA-512 (`stride.video.4.4.1.nupkg.sha512`) on restore.
